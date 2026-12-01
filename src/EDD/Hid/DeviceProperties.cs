using System.Runtime.InteropServices;
using EDD.Interop;

namespace EDD.Hid;

/// <summary>
/// 通过 SetupAPI 读取 PnP 设备属性。
/// Windows 会把蓝牙设备（含 HFP / A2DP 音箱耳机）的电量写到
/// DEVPKEY BatteryLevel ({104EA319-6EE2-4701-BD47-8DDBF425BBE5}, PID 2) 上，
/// 这是系统级、零权限、不依赖厂商协议的唯一通用来源。
/// </summary>
public static class DeviceProperties
{
    private static readonly Guid BatteryLevelKey = new("104EA319-6EE2-4701-BD47-8DDBF425BBE5");
    private static readonly Guid DeviceDescKey = new("a45c254e-df1c-4efd-8020-67d146a850e0");

    public sealed record DeviceBattery(string InstanceId, string? Description, int Percent);

    /// <summary>枚举所有带 BatteryLevel 属性的设备。</summary>
    public static List<DeviceBattery> ReadAllBatteryLevels()
    {
        var result = new List<DeviceBattery>();
        var set = Native.SetupDiGetClassDevs(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
            Native.DIGCF_ALLCLASSES | Native.DIGCF_PRESENT);
        if (Native.IsInvalid(set)) return result;

        try
        {
            for (var index = 0; ; index++)
            {
                var did = new Native.SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<Native.SP_DEVINFO_DATA>() };
                if (!Native.SetupDiEnumDeviceInfo(set, index, ref did)) break;

                var instanceId = GetInstanceId(set, ref did);
                if (string.IsNullOrEmpty(instanceId)) continue;

                if (!TryGetProperty(set, ref did, BatteryLevelKey, 2, out var raw) || raw.Length == 0) continue;

                var percent = raw.Length >= 4
                    ? BitConverter.ToInt32(raw, 0)
                    : raw[0];
                if (percent is < 0 or > 100) continue;

                var desc = TryGetProperty(set, ref did, DeviceDescKey, 2, out var nameRaw)
                    ? System.Text.Encoding.Unicode.GetString(nameRaw).TrimEnd('\0')
                    : null;

                result.Add(new DeviceBattery(instanceId, desc, percent));
            }
        }
        finally
        {
            Native.SetupDiDestroyDeviceInfoList(set);
        }

        return result;
    }

    private static string GetInstanceId(IntPtr set, ref Native.SP_DEVINFO_DATA did)
    {
        var buffer = new char[1024];
        return Native.SetupDiGetDeviceInstanceId(set, ref did, buffer, buffer.Length, out var required)
            ? new string(buffer, 0, Math.Max(0, required - 1))
            : "";
    }

    private static bool TryGetProperty(IntPtr set, ref Native.SP_DEVINFO_DATA did, Guid key, uint pid, out byte[] value)
    {
        value = Array.Empty<byte>();
        var propertyKey = new Native.DEVPROPKEY { fmtid = key, pid = pid };
        var buffer = new byte[256];
        if (!Native.SetupDiGetDeviceProperty(set, ref did, ref propertyKey, out _, buffer, buffer.Length, out var required, 0))
            return false;
        if (required <= 0 || required > buffer.Length) return false;
        value = buffer[..required];
        return true;
    }
}
