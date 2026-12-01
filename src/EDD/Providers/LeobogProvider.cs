using System.Diagnostics;
using EDD.Hid;
using EDD.Model;

namespace EDD.Providers;

/// <summary>K98 在 Compx 会话建立后推送电量。共享接收器的 VID/PID 无法唯一识别键盘。</summary>
public sealed class LeobogProvider : IBatteryProvider
{
    public string Id => "leobog-hid";
    public string DisplayName => "凌豹 K98 · Compx 会话电量推送";
    private const int ReportLength = 20;

    public BatteryReading Read(DeviceConfig device) => Read(device, HidEnumerator.Enumerate());

    public BatteryReading Read(DeviceConfig device, IReadOnlyList<HidInterface> hidInterfaces)
    {
        var targets = hidInterfaces.Where(i => i.VendorId == 0x3554 && i.ProductId == 0xfa09
            && i.VendorId == device.VendorId && i.ProductId == device.ProductId
            && i.UsagePage == 0xff02 && i.Usage == 2
            && i.InputReportLength == ReportLength && i.OutputReportLength == ReportLength).ToList();
        if (targets.Count == 0) return BatteryReading.Fail("未找到 K98 接收器电量接口");

        var result = BatteryReading.Fail("无法打开接收器电量接口");
        foreach (var target in targets)
        {
            using var channel = HidChannel.Open(target);
            if (channel == null) continue;
            result = Query(channel);
            if (result.Valid) break;
        }
        return result;
    }

    private static BatteryReading Query(HidChannel channel)
    {
        var request = new byte[ReportLength];
        request[0] = 0x13;
        request[1] = 0x05;
        request[2] = 0x01;
        request[^1] = 0x19;
        if (channel.Write(request) != ReportLength) return BatteryReading.Fail("会话查询发送失败");

        var clock = Stopwatch.StartNew();
        var identified = false;
        BatteryReading? battery = null;
        while (clock.ElapsedMilliseconds < 4000)
        {
            var frame = channel.Read(ReportLength, Math.Max(1, 4000 - (int)clock.ElapsedMilliseconds));
            if (frame == null) break;
            if (frame.Length != ReportLength || frame[0] != 0x13 || frame[2] != 1 || frame[3] != 0
                || frame[^1] != (byte)frame.Take(19).Sum(b => (int)b)) continue;

            if (frame[1] == 5 && frame[4] == 10 && frame[5] == 3)
            {
                if (frame[9] != 2 || frame[10] != 0x12)
                    return BatteryReading.Unsupported("接收器连接的是其他型号");
                identified = true;
            }
            else if (frame[1] == 10 && frame[4] == 4 && frame[5] == 5 && frame[6] <= 100)
            {
                battery = frame[6] == 100
                    ? BatteryReading.Unsupported("接收器上报 100%，满电未经确认 · 请按 Fn+B 查看灯条")
                    : BatteryReading.Ok(frame[6], null, "K98 电量推送 " + Convert.ToHexString(frame));
            }
            if (identified && battery != null) return battery;
        }
        return BatteryReading.Fail(identified ? "已识别 K98，未收到电量推送" : "未收到 K98 型号确认，请唤醒键盘");
    }
}
