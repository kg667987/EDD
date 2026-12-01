using System.Collections.Concurrent;
using System.Text.Json;
using EDD.Hid;
using EDD.Model;
using EDD.Providers;

namespace EDD.Services;

/// <summary>单个设备的一次不可变读数快照（供后台写入与 UI 绘制无锁交换）。</summary>
public sealed record DeviceSnapshot(BatteryReading Reading, DateTime LastSuccess, DateTime LastAttempt, bool Stale)
{
    public string SuccessTimeText => LastSuccess == DateTime.MinValue ? "时间未知" :
        LastSuccess.ToString(LastSuccess.Date == DateTime.Today ? "HH:mm" : "MM-dd HH:mm");
    public bool Online => Reading.Valid;
    public int Percent => Reading.Valid ? Reading.Percent : -1;
}

/// <summary>单个设备的当前状态快照容器。</summary>
public sealed class DeviceState
{
    private DeviceSnapshot _snapshot = new(BatteryReading.Fail("尚未读取"), DateTime.MinValue, DateTime.MinValue, false);

    public required DeviceConfig Config { get; init; }

    public DeviceSnapshot Current => Volatile.Read(ref _snapshot);
    public BatteryReading Reading => Current.Reading;

    public bool Stale => Current.Stale;
    public bool Online => Current.Online;
    public int Percent => Current.Percent;

    internal void Set(BatteryReading reading, DateTime lastSuccess, DateTime lastAttempt, bool stale) =>
        Volatile.Write(ref _snapshot, new DeviceSnapshot(reading, lastSuccess, lastAttempt, stale));
}

/// <summary>
/// 电量采集服务：后台线程按间隔并行轮询所有启用设备，读完后通知界面刷新。
///
/// 关键行为：
///   1) 每轮只枚举一次 HID 设备树，不同 VID/PID 的设备并行读取；
///   2) 设备休眠读不到时**不清空**，保留上一次成功读数并标记为 stale；
///   3) 读数原子交换落盘，重启程序后仍能立刻显示上次的值。
/// </summary>
public sealed class BatteryService : IDisposable
{
    private readonly ConcurrentDictionary<string, bool> _notifiedLow = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, int> _lowConfirmCounts = new(StringComparer.Ordinal);
    private AppConfig _config;
    private IReadOnlyList<DeviceState> _devices;
    private System.Threading.Timer? _timer;
    private long _lastRefreshBinary = DateTime.MinValue.ToBinary();
    private int _busy;

    public AppConfig Config => Volatile.Read(ref _config);
    public int RefreshSeconds => Config.RefreshSeconds;
    public IReadOnlyList<DeviceState> Devices => Volatile.Read(ref _devices);
    public DateTime LastRefresh => DateTime.FromBinary(Interlocked.Read(ref _lastRefreshBinary));

    public event Action? Updated;
    public event Action<DeviceConfig, int>? LowBatteryAlert;

    private static string CachePath =>
        Path.Combine(AppConfig.ConfigDirectory, "last-readings.json");

    public BatteryService(AppConfig config)
    {
        _config = config;
        _devices = BuildStates(config);
        RestoreCachedReadings(_devices);
    }

    public void Start()
    {
        var period = GetPollPeriod(Config);
        _timer = new System.Threading.Timer(_ => Refresh(), null, TimeSpan.Zero, period);
    }

    public void RefreshNow(bool blocking = false)
    {
        if (blocking) Refresh();
        else ThreadPool.QueueUserWorkItem(_ => Refresh());
    }

    /// <summary>热重载配置：重建设备列表并保留同名设备的已有读数。</summary>
    public void ReloadConfig(AppConfig newConfig)
    {
        var previous = Devices.ToDictionary(d => d.Config.Name, d => d.Current, StringComparer.Ordinal);
        var next = BuildStates(newConfig);

        foreach (var state in next)
        {
            if (previous.TryGetValue(state.Config.Name, out var snap))
                state.Set(snap.Reading, snap.LastSuccess, snap.LastAttempt, snap.Stale);
        }

        RestoreCachedReadings(next, onlyWhenUnread: true);

        Volatile.Write(ref _config, newConfig);
        Volatile.Write(ref _devices, next);
        _notifiedLow.Clear();
        _lowConfirmCounts.Clear();

        var period = GetPollPeriod(newConfig);
        _timer?.Change(TimeSpan.Zero, period);

        Updated?.Invoke();
        RefreshNow();
    }

    private static TimeSpan GetPollPeriod(AppConfig config) =>
        TimeSpan.FromSeconds(Math.Clamp(config.RefreshSeconds, 5, 3600));

    private static IReadOnlyList<DeviceState> BuildStates(AppConfig config) =>
        config.Devices
            .Where(d => d.Enabled)
            .Select(d => new DeviceState { Config = d })
            .ToList();

    private void Refresh()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            var devices = Devices;
            var config = Config;

            var needsHid = devices.Any(d =>
                !string.Equals(d.Config.Protocol, "bluetooth-pnp", StringComparison.OrdinalIgnoreCase));
            IReadOnlyList<HidInterface> hidInterfaces = needsHid
                ? HidEnumerator.Enumerate()
                : Array.Empty<HidInterface>();

            var dongleGates = new ConcurrentDictionary<(int, int), object>();

            Parallel.ForEach(devices, state =>
            {
                var provider = ProviderRegistry.Find(state.Config.Protocol);
                var prev = state.Current;
                BatteryReading reading;

                try
                {
                    if (provider == null)
                    {
                        reading = BatteryReading.Fail($"未知协议 {state.Config.Protocol}");
                    }
                    else if (state.Config.VendorId != 0 && state.Config.ProductId != 0)
                    {
                        // 同一个 VID/PID 接收器串行访问，不同设备完全并行
                        var gate = dongleGates.GetOrAdd((state.Config.VendorId, state.Config.ProductId), _ => new object());
                        lock (gate)
                        {
                            reading = ReadConfirmed(provider, state.Config, hidInterfaces, prev);
                        }
                    }
                    else
                    {
                        reading = ReadConfirmed(provider, state.Config, hidInterfaces, prev);
                    }
                }
                catch (Exception ex)
                {
                    reading = BatteryReading.Fail(ex.Message);
                }

                var now = DateTime.Now;
                if (reading.Valid)
                {
                    state.Set(reading, now, now, stale: false);
                }
                else if (!reading.ClearCache && prev.Reading.Valid)
                {
                    // 保留上次成功读数，只标 stale —— 数字不乱跳
                    state.Set(prev.Reading, prev.LastSuccess, now, stale: true);
                }
                else
                {
                    state.Set(reading, prev.LastSuccess, now, stale: false);
                }
                CheckLowBattery(state.Config, reading, config.LowBatteryThreshold);
            });

            Interlocked.Exchange(ref _lastRefreshBinary, DateTime.Now.ToBinary());
            SaveCachedReadings(devices);

            Updated?.Invoke();
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    internal static BatteryReading ReadConfirmed(IBatteryProvider provider, DeviceConfig device,
        IReadOnlyList<HidInterface> interfaces, DeviceSnapshot previous)
    {
        var first = provider.Read(device, interfaces);
        if (!first.Valid || first.Percent != 0 || previous.Percent <= 15) return first;

        // 只在异常突降时短暂等待，给刚唤醒的设备一次稳定读数的机会。
        Thread.Sleep(200);
        return provider.Read(device, interfaces);
    }

    private void CheckLowBattery(DeviceConfig device, BatteryReading reading, int threshold)
    {
        if (threshold <= 0) return;
        if (!reading.Valid || reading.Percent > threshold || reading.Charging == true)
            _lowConfirmCounts.TryRemove(device.Name, out _);
        if (!reading.Valid) return;

        if (reading.Charging == true || reading.Percent > threshold + 5)
        {
            _notifiedLow.TryRemove(device.Name, out _);
            return;
        }

        if (reading.Percent <= threshold)
        {
            // 需连续两次实时读数都低于阈值才弹窗，防止唤醒瞬间的异常采样误报
            var hits = _lowConfirmCounts.AddOrUpdate(device.Name, 1, (_, c) => Math.Min(c + 1, 100));
            if (hits >= 2 && _notifiedLow.TryAdd(device.Name, true))
            {
                LowBatteryAlert?.Invoke(device, reading.Percent);
            }
        }
    }

    // ── 读数落盘：重启后仍能显示上次的值 ──────────────────

    private sealed class CacheEntry
    {
        public int Version { get; set; } = 1;
        public int Percent { get; set; }
        public bool? Charging { get; set; }
        public DateTime At { get; set; }
    }

    private static void RestoreCachedReadings(IReadOnlyList<DeviceState> devices, bool onlyWhenUnread = false)
    {
        try
        {
            if (!File.Exists(CachePath)) return;
            var map = JsonSerializer.Deserialize<Dictionary<string, CacheEntry>>(File.ReadAllText(CachePath));
            if (map == null) return;

            foreach (var state in devices)
            {
                if (onlyWhenUnread && state.Current.Reading.Valid) continue;
                if (!map.TryGetValue(state.Config.Name, out var entry)) continue;
                if (entry.Percent is < 0 or > 100) continue;

                // 旧版本缓存曾把 X9/K98 误判为 Charging=true、把 K98 占位帧缓存为 100%
                if ((entry.Version < 2 || entry.Percent == 100) &&
                    string.Equals(state.Config.Protocol, "leobog-hid", StringComparison.OrdinalIgnoreCase))
                    continue;
                var charging = entry.Version >= 2 ? entry.Charging : null;

                state.Set(BatteryReading.Ok(entry.Percent, charging, "上次读数（缓存）"), entry.Version >= 3 ? entry.At : DateTime.MinValue, DateTime.MinValue, stale: true);
            }
        }
        catch
        {
            // 缓存坏了无关紧要
        }
    }

    private static void SaveCachedReadings(IReadOnlyList<DeviceState> devices)
    {
        try
        {
            var map = new Dictionary<string, CacheEntry>();
            foreach (var state in devices)
            {
                var snap = state.Current;
                if (!snap.Reading.Valid) continue;
                map[state.Config.Name] = new CacheEntry
                {
                    Version = 3,
                    Percent = snap.Percent,
                    Charging = snap.Reading.Charging,
                    At = snap.LastSuccess,
                };
            }

            Directory.CreateDirectory(AppConfig.ConfigDirectory);
            var tmp = CachePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(map,
                new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, CachePath, overwrite: true);
        }
        catch
        {
            // 写缓存失败不影响功能
        }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
    }
}
