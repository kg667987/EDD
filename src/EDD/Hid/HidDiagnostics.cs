using System.Runtime.InteropServices;
using EDD.Interop;

namespace EDD.Hid;

/// <summary>枚举过程中的诊断输出，供 --selftest 定位 P/Invoke 问题。</summary>
public static class HidDiagnostics
{
    public static List<string> Run()
    {
        var log = new List<string>();
        Native.HidD_GetHidGuid(out var guid);
        log.Add($"HID GUID: {guid}");

        var set = Native.SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero,
            Native.DIGCF_PRESENT | Native.DIGCF_DEVICEINTERFACE);
        log.Add($"SetupDiGetClassDevs -> {set}, invalid={Native.IsInvalid(set)}, lastError={Marshal.GetLastWin32Error()}");
        if (Native.IsInvalid(set)) return log;

        var enumerated = 0;
        var opened = 0;
        for (var index = 0; index < 200; index++)
        {
            var did = new Native.SP_DEVICE_INTERFACE_DATA
            {
                cbSize = Marshal.SizeOf<Native.SP_DEVICE_INTERFACE_DATA>(),
            };
            if (!Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, index, ref did))
            {
                log.Add($"enum stop at {index}, lastError={Marshal.GetLastWin32Error()}");
                break;
            }
            enumerated++;

            var okDetail = Native.SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out var required, IntPtr.Zero);
            if (index < 3) log.Add($"  [{index}] detail(size probe) ok={okDetail} required={required} err={Marshal.GetLastWin32Error()}");
            if (required <= 0) continue;

            var buffer = Marshal.AllocHGlobal(required);
            try
            {
                Marshal.WriteInt32(buffer, nint.Size == 8 ? 8 : 6);
                if (!Native.SetupDiGetDeviceInterfaceDetail(set, ref did, buffer, required, out _, IntPtr.Zero))
                {
                    if (index < 3) log.Add($"  [{index}] detail call failed err={Marshal.GetLastWin32Error()}");
                    continue;
                }
                var path = Marshal.PtrToStringUni(buffer + 4);
                if (index < 3) log.Add($"  [{index}] path={(path == null ? "null" : path[..Math.Min(60, path.Length)])}");
                if (string.IsNullOrEmpty(path)) continue;

                var handle = Native.CreateFile(path, 0, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE,
                    IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
                if (Native.IsInvalid(handle))
                {
                    if (index < 3) log.Add($"  [{index}] CreateFile failed err={Marshal.GetLastWin32Error()}");
                    continue;
                }
                opened++;
                Native.CloseHandle(handle);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        log.Add($"enumerated={enumerated} opened={opened}");
        Native.SetupDiDestroyDeviceInfoList(set);
        return log;
    }
}
