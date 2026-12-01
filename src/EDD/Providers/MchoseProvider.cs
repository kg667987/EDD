using EDD.Hid;
using EDD.Model;

namespace EDD.Providers;

/// <summary>
/// 迈从 MCHOSE X9（2.4G 接收器 VID 3837 / PID 6045，C-Media 方案）耳机电量。
///
/// 协议：接收器会额外挂一个 Usage Page 0xFF90 / Usage 0x0001、
/// IN/OUT 各 64 字节的厂商集合。写入
///     55 65 01 + 61 个 0x00
/// 接收器立刻在同一通道回
///     55 65 <电量 0..100> <状态> ...
///
/// 注意：必须先让耳机开机并连上接收器，否则接收器不回应（写成功但读超时）。
/// </summary>
public sealed class MchoseProvider : IBatteryProvider
{
    public string Id => "mchose-hid";
    public string DisplayName => "迈从/C-Media 0xFF90 厂商通道 (55 65 01)";

    private const int ReportLength = 64;

    public BatteryReading Read(DeviceConfig device) => Read(device, HidEnumerator.Enumerate());

    public BatteryReading Read(DeviceConfig device, IReadOnlyList<HidInterface> hidInterfaces)
    {
        var targets = hidInterfaces
            .Where(i => i.VendorId == device.VendorId && i.ProductId == device.ProductId)
            .Where(i => i.UsagePage == (device.UsagePage == 0 ? 0xFF90 : device.UsagePage))
            .Where(i => i.OutputReportLength >= 8 && i.InputReportLength >= 4)
            .ToList();

        if (targets.Count == 0)
            return BatteryReading.Fail("未找到耳机接收器的 0xFF90 厂商通道（接收器可能没插好）");

        foreach (var target in targets)
        {
            using var channel = HidChannel.Open(target);
            if (channel == null) continue;

            var reading = Query(channel);
            if (reading != null) return reading;
        }

        return BatteryReading.Fail("接收器在线，但耳机没有回应（请确认耳机已开机并连上 2.4G）");
    }

    private static BatteryReading? Query(HidChannel channel)
    {
        var request = new byte[ReportLength];
        request[0] = 0x55;
        request[1] = 0x65;
        request[2] = 0x01;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (channel.Write(request) < 0) return null;

            for (var spin = 0; spin < 6; spin++)
            {
                var response = channel.Read(ReportLength);
                if (response == null) continue;
                if (response.Length < 4) continue;
                if (response[0] != 0x55 || response[1] != 0x65) continue;

                var percent = response[2];
                if (percent > 100) continue;

                var status = response[3];
                // 未识别的状态码保留为未知。
                bool? charging = status switch
                {
                    0x00 => true,
                    0x02 => false,
                    _ => null,
                };
                return BatteryReading.Ok(percent, charging,
                    $"原始帧 {Convert.ToHexString(response, 0, Math.Min(response.Length, 6))} · 状态 0x{status:X2}");
            }

            Thread.Sleep(150);
        }

        return null;
    }
}
