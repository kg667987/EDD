using EDD.Hid;
using EDD.Model;

namespace EDD.Services;

/// <summary>
/// 设备活动探测器。
///
/// 背景：2.4G 外设在静置后进入休眠，此时电量查询会失败；
/// 但只要用户动一下鼠标/敲一下键盘，设备立刻恢复应答。
/// 这里只监听「配置中已启用设备」的输入型 HID 接口（按 VID/PID 过滤），
/// 避免打开与 EDD 无关的外设句柄，并在无可用通道时节流重枚举频率。
/// </summary>
public sealed class DeviceActivityWatcher : IDisposable
{
    private const long RediscoverCooldownMs = 10_000;
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(3);

    private readonly Action _onActivity;
    private readonly Func<IReadOnlyList<DeviceState>> _devicesProvider;
    private readonly List<HidChannel> _channels = new();
    private readonly System.Threading.Timer _pollTimer;
    private readonly object _gate = new();
    private long _lastActivityTicks;
    private long _lastDiscoverTicks;
    private volatile bool _needsRediscover = true;
    private volatile bool _disposed;

    public DeviceActivityWatcher(Func<IReadOnlyList<DeviceState>> devicesProvider, Action onActivity)
    {
        _devicesProvider = devicesProvider;
        _onActivity = onActivity;
        _lastActivityTicks = Environment.TickCount64;

        _pollTimer = new System.Threading.Timer(_ => Poll(), null, 500, 250);
    }

    /// <summary>配置重载或设备热插拔时调用，触发下一次轮询重新匹配接口。</summary>
    public void InvalidateDiscovery() => _needsRediscover = true;

    private void Poll()
    {
        if (_disposed) return;

        try
        {
            var now = Environment.TickCount64;
            if (_needsRediscover || (_channels.Count == 0 && now - Interlocked.Read(ref _lastDiscoverTicks) >= RediscoverCooldownMs))
            {
                _needsRediscover = false;
                Interlocked.Exchange(ref _lastDiscoverTicks, now);
                Discover();
            }

            var sawInput = false;
            lock (_gate)
            {
                foreach (var channel in _channels)
                {
                    var len = channel.Interface.InputReportLength <= 0
                        ? 16
                        : channel.Interface.InputReportLength;
                    var frame = channel.Read(len, 20);
                    if (frame == null) continue;
                    if (!frame.Any(b => b != 0)) continue;
                    sawInput = true;
                    break;
                }
            }

            if (!sawInput) return;

            now = Environment.TickCount64;
            if (now - Interlocked.Read(ref _lastActivityTicks) < (long)Debounce.TotalMilliseconds) return;
            Interlocked.Exchange(ref _lastActivityTicks, now);
            // 稍等 400ms 再触发刷新，让刚唤醒的 2.4G 外设先完成电量采样同步
            _ = Task.Delay(400).ContinueWith(_ =>
            {
                if (!_disposed) _onActivity();
            }, TaskScheduler.Default);
        }
        catch
        {
            // 活动探测是尽力而为，失败不影响主流程
        }
    }

    /// <summary>只打开配置中已启用设备的输入型接口用于活动探测。</summary>
    private void Discover()
    {
        var watchedIds = _devicesProvider()
            .Where(s => s.Config.VendorId != 0 && s.Config.ProductId != 0)
            .Select(s => (s.Config.VendorId, s.Config.ProductId))
            .ToHashSet();

        lock (_gate)
        {
            foreach (var channel in _channels) channel.Dispose();
            _channels.Clear();

            if (watchedIds.Count == 0) return;

            foreach (var iface in HidEnumerator.Enumerate())
            {
                if (!watchedIds.Contains((iface.VendorId, iface.ProductId))) continue;
                if (iface.InputReportLength <= 0) continue;
                if (iface.UsagePage is 0x000B or 0x000C) continue;

                var channel = HidChannel.Open(iface);
                if (channel != null) _channels.Add(channel);
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _pollTimer.Dispose();
        lock (_gate)
        {
            foreach (var channel in _channels) channel.Dispose();
            _channels.Clear();
        }
    }
}
