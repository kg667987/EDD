using EDD.Hid;
using EDD.Model;

namespace EDD.Providers;

/// <summary>
/// 系统 PnP 电池属性协议：适合蓝牙耳机/音箱、以及任何
/// Windows 已经把电量上报到设备树的设备。
///
/// 匹配规则：先按 ProductMatch 命中设备描述或实例 ID，
/// 命中多个时取电量最可信的一条（蓝牙 HFP 端点优先）。
/// </summary>
public sealed class BluetoothBatteryProvider : IBatteryProvider
{
    public string Id => "bluetooth-pnp";
    public string DisplayName => "Windows 设备电池属性（蓝牙/PnP）";

    public BatteryReading Read(DeviceConfig device)
    {
        var all = DeviceProperties.ReadAllBatteryLevels();
        if (all.Count == 0)
            return BatteryReading.Fail("系统没有上报任何设备电量（蓝牙设备未连接或未暴露 BatteryLevel）");

        var keyword = device.ProductMatch;
        var candidates = all
            .Where(d => !string.IsNullOrWhiteSpace(keyword)
                        && (Contains(d.Description, keyword) || Contains(d.InstanceId, keyword)))
            .ToList();

        if (candidates.Count == 0)
        {
            // 退回：图标类别对应的常见设备描述关键词
            candidates = all.Where(d => FallbackMatch(device, d)).ToList();
        }

        if (candidates.Count == 0)
        {
            var known = string.Join("、", all.Select(d => d.Description ?? d.InstanceId).Distinct().Take(5));
            return BatteryReading.Fail($"未在系统电池属性里找到「{keyword}」（现有：{known}）");
        }

        var best = candidates.OrderByDescending(Score).First();
        return BatteryReading.Ok(best.Percent, null, $"{best.Description ?? best.InstanceId} · PnP 电池属性");
    }

    private static int Score(DeviceProperties.DeviceBattery device)
    {
        // HFP/HFPAG（免提）端点最常携带电量；A2DP 通常没有
        if (device.InstanceId.Contains("111E", StringComparison.OrdinalIgnoreCase)) return 100;
        if (device.InstanceId.Contains("BTHHFENUM", StringComparison.OrdinalIgnoreCase)) return 90;
        if (device.InstanceId.Contains("BTHLE", StringComparison.OrdinalIgnoreCase)) return 80;
        if (device.InstanceId.Contains("BTHENUM", StringComparison.OrdinalIgnoreCase)) return 70;
        return 10;
    }

    private static bool FallbackMatch(DeviceConfig device, DeviceProperties.DeviceBattery candidate)
    {
        var text = (candidate.Description ?? "") + " " + candidate.InstanceId;
        return device.Kind switch
        {
            "headset" => text.Contains("耳机", StringComparison.OrdinalIgnoreCase)
                         || text.Contains("Headset", StringComparison.OrdinalIgnoreCase)
                         || text.Contains("Hands-Free", StringComparison.OrdinalIgnoreCase),
            "mouse" => text.Contains("鼠标", StringComparison.OrdinalIgnoreCase)
                       || text.Contains("Mouse", StringComparison.OrdinalIgnoreCase),
            "keyboard" => text.Contains("键盘", StringComparison.OrdinalIgnoreCase)
                          || text.Contains("Keyboard", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    private static bool Contains(string? haystack, string needle) =>
        !string.IsNullOrEmpty(haystack)
        && haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);
}
