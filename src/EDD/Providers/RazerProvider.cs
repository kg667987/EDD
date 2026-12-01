using EDD.Hid;
using EDD.Model;

namespace EDD.Providers;

/// <summary>
/// 雷蛇鼠标电量：通过 91 字节的特性报告（feature report）与鼠标通信。
/// 报文布局：status(1) tid(2) data_size(6) command_class(7) command_id(8) ... payload(9..) crc(89)
/// 读电量 = command_class 0x07（power）+ command_id 0x80。
/// 响应 status 字节为 0x02 表示成功，电量原始值 0..255 在第 10 字节。
/// 注意：必须用 desired_access=0 打开设备，否则会被 mouclass 独占。
/// </summary>
public sealed class RazerProvider : IBatteryProvider
{
    public string Id => "razer-hid";
    public string DisplayName => "雷蛇 91 字节特性报告 (07/80)";

    private const int ReportLength = 91;
    private const byte TransactionId = 0x1F;

    public BatteryReading Read(DeviceConfig device) => Read(device, HidEnumerator.Enumerate());

    public BatteryReading Read(DeviceConfig device, IReadOnlyList<HidInterface> hidInterfaces)
    {
        var interfaces = hidInterfaces
            .Where(i => i.VendorId == device.VendorId && i.ProductId == device.ProductId)
            .Where(i => i.FeatureReportLength >= ReportLength)
            .ToList();

        if (interfaces.Count == 0)
            return BatteryReading.Fail("未找到雷蛇特性报告接口（设备可能已关机）");

        foreach (var target in interfaces)
        {
            using var channel = HidChannel.Open(target, readWrite: false);
            if (channel == null) continue;

            // 休眠的鼠标第一轮常常「忙」，再给两次机会
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var reading = Query(channel);
                if (reading != null) return reading;
                Thread.Sleep(120);
            }
        }

        return BatteryReading.Fail("鼠标未应答（休眠中，移动鼠标即可唤醒）");
    }

    private static BatteryReading? Query(HidChannel channel)
    {
        var request = new byte[ReportLength];
        request[0] = 0x00;            // report id
        request[2] = TransactionId;   // transaction id
        request[6] = 0x02;            // data size
        request[7] = 0x07;            // command class: power
        request[8] = 0x80;            // command id: get battery level
        request[89] = Crc(request);

        if (!channel.SetFeature(request))
            if (channel.Write(request) < 0) return null;

        // 响应可能滞后，递增等待重试；0x01 = 设备忙，可以再等
        foreach (var wait in new[] { 60, 120, 200 })
        {
            Thread.Sleep(wait);
            var response = channel.GetFeature(0x00, ReportLength);
            if (response == null) continue;

            if (response[1] == 0x02
                && response[2] == TransactionId
                && response[7] == 0x07
                && response[8] == 0x80)
            {
                var raw = response[10];
                // 0（睡眠）与 1（刚唤醒尚未同步，1/255 四舍五入为 0%）均视为无效采样，继续等待重试
                if (raw <= 1) continue;
                var percent = (raw * 100 + 127) / 255;
                return BatteryReading.Ok(percent, null, $"雷蛇原生值 {raw}/255");
            }

            if (response[1] != 0x01) break;             // 非「忙」就没有重试价值
        }

        return null;
    }

    private static byte Crc(byte[] report)
    {
        byte crc = 0;
        for (var i = 3; i <= 88; i++) crc ^= report[i];
        return crc;
    }
}
