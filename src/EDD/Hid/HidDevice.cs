using System.Buffers;
using System.Runtime.InteropServices;
using EDD.Interop;

namespace EDD.Hid;

/// <summary>一个 HID 接口（一组 usage page / usage 对应的设备路径）。</summary>
public sealed class HidInterface
{
    public required string Path { get; init; }
    public ushort VendorId { get; init; }
    public ushort ProductId { get; init; }
    public ushort UsagePage { get; init; }
    public ushort Usage { get; init; }
    public int InputReportLength { get; init; }
    public int OutputReportLength { get; init; }
    public int FeatureReportLength { get; init; }
    public string ProductName { get; init; } = "";
    public string Manufacturer { get; init; } = "";

    public override string ToString() =>
        $"{VendorId:X4}:{ProductId:X4} UP={UsagePage:X4} U={Usage:X4} in={InputReportLength} out={OutputReportLength} feat={FeatureReportLength} {ProductName}";
}

/// <summary>
/// 用 SetupAPI 枚举 HID 接口，并用 overlapped IO 打开设备。
/// 之所以不直接依赖某个第三方库：外设电量协议全部要发原始报文，
/// 而且雷蛇这类设备需要 desired_access=0 才能绕过 mouclass 独占锁。
/// </summary>
public static class HidEnumerator
{
    public static List<HidInterface> Enumerate()
    {
        var result = new List<HidInterface>();
        Native.HidD_GetHidGuid(out var guid);
        var set = Native.SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero,
            Native.DIGCF_PRESENT | Native.DIGCF_DEVICEINTERFACE);
        if (Native.IsInvalid(set)) return result;

        try
        {
            for (var index = 0; ; index++)
            {
                var did = new Native.SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<Native.SP_DEVICE_INTERFACE_DATA>() };
                if (!Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, index, ref did)) break;

                // 首次调用只探测所需长度：它必然返回 FALSE + ERROR_INSUFFICIENT_BUFFER，
                // 但 requiredSize 是有效值，所以不能用返回值判断失败。
                Native.SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out var required, IntPtr.Zero);
                if (required <= 0) continue;

                var buffer = Marshal.AllocHGlobal(required);
                try
                {
                    // SP_DEVICE_INTERFACE_DETAIL_DATA_W: cbSize(4) + 路径（WCHAR 数组）
                    // x64 结构体对齐为 8，x86 为 4 + 2(wchar) = 6
                    Marshal.WriteInt32(buffer, nint.Size == 8 ? 8 : 6);
                    if (!Native.SetupDiGetDeviceInterfaceDetail(set, ref did, buffer, required, out _, IntPtr.Zero))
                        continue;
                    var path = Marshal.PtrToStringUni(buffer + 4);
                    if (string.IsNullOrEmpty(path)) continue;

                    var item = ProbeInterface(path);
                    if (item != null) result.Add(item);
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
        }
        finally
        {
            Native.SetupDiDestroyDeviceInfoList(set);
        }

        return result;
    }

    private static HidInterface? ProbeInterface(string path)
    {
        var handle = Native.CreateFile(path, 0, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE,
            IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
        if (Native.IsInvalid(handle)) return null;

        try
        {
            var attributes = new Native.HIDD_ATTRIBUTES { Size = Marshal.SizeOf<Native.HIDD_ATTRIBUTES>() };
            if (!Native.HidD_GetAttributes(handle, ref attributes)) return null;

            var caps = new Native.HIDP_CAPS();
            if (Native.HidD_GetPreparsedData(handle, out var preparsed))
            {
                try { Native.HidP_GetCaps(preparsed, ref caps); }
                finally { Native.HidD_FreePreparsedData(preparsed); }
            }

            return new HidInterface
            {
                Path = path,
                VendorId = attributes.VendorID,
                ProductId = attributes.ProductID,
                UsagePage = caps.UsagePage,
                Usage = caps.Usage,
                InputReportLength = caps.InputReportByteLength,
                OutputReportLength = caps.OutputReportByteLength,
                FeatureReportLength = caps.FeatureReportByteLength,
                ProductName = ReadString(handle, true),
                Manufacturer = ReadString(handle, false),
            };
        }
        finally
        {
            Native.CloseHandle(handle);
        }
    }

    private static string ReadString(IntPtr handle, bool product)
    {
        const int maxBytes = 512;
        var buffer = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            var ok = product
                ? Native.HidD_GetProductString(handle, buffer, maxBytes)
                : Native.HidD_GetManufacturerString(handle, buffer, maxBytes);
            if (!ok) return "";
            var text = System.Text.Encoding.Unicode.GetString(buffer, 0, maxBytes);
            var nul = text.IndexOf('\0');
            return (nul >= 0 ? text[..nul] : text).Trim();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}

/// <summary>打开后的 HID 通道：写输出报文、读输入报文、读特性报文。</summary>
public sealed class HidChannel : IDisposable
{
    private IntPtr _handle;
    public HidInterface Interface { get; }

    private HidChannel(IntPtr handle, HidInterface iface)
    {
        _handle = handle;
        Interface = iface;
    }

    /// <summary>
    /// 打开设备。desiredAccess 传 0 可以绕过鼠标类驱动（mouclass）的独占访问限制，
    /// 雷蛇鼠标的特性报文只能这样拿到。
    /// </summary>
    public static HidChannel? Open(HidInterface iface, bool readWrite = true)
    {
        var access = readWrite
            ? Native.GENERIC_READ | Native.GENERIC_WRITE
            : 0u;
        var handle = Native.CreateFile(iface.Path, access,
            Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero,
            Native.OPEN_EXISTING, Native.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
        return Native.IsInvalid(handle) ? null : new HidChannel(handle, iface);
    }

    public int Write(byte[] data) => Transfer(data, 350, write: true);

    public int Write(byte[] data, int timeoutMs) => Transfer(data, timeoutMs, write: true);

    public byte[]? Read(int length) => OverlappedRead(length, 400);

    public byte[]? Read(int length, int timeoutMs) => OverlappedRead(length, timeoutMs);

    public byte[]? GetFeature(int reportId, int length)
    {
        var buffer = new byte[Math.Max(length, 1)];
        buffer[0] = (byte)reportId;
        if (!Native.HidD_GetFeature(_handle, buffer, buffer.Length)) return null;
        return buffer;
    }

    public bool SetFeature(byte[] data) => Native.HidD_SetFeature(_handle, data, data.Length);

    public bool SetOutputReport(byte[] data) => Native.HidD_SetOutputReport(_handle, data, data.Length);

    private byte[]? OverlappedRead(int length, int timeoutMs)
    {
        var data = new byte[length];
        var count = Transfer(data, timeoutMs, write: false);
        if (count <= 0) return null;
        return count == length ? data : data[..count];
    }

    private unsafe int Transfer(byte[] data, int timeoutMs, bool write)
    {
        if (_handle == IntPtr.Zero) return -1;
        var ev = Native.CreateEvent(IntPtr.Zero, true, false, null);
        if (ev == IntPtr.Zero) return -1;
        try
        {
            var operation = new Native.OVERLAPPED { hEvent = ev };
            var address = (IntPtr)(&operation);
            fixed (byte* buffer = data)
            {
                var started = write
                    ? Native.WriteFile(_handle, (IntPtr)buffer, data.Length, IntPtr.Zero, address)
                    : Native.ReadFile(_handle, (IntPtr)buffer, data.Length, IntPtr.Zero, address);
                if (!started && Marshal.GetLastWin32Error() != Native.ERROR_IO_PENDING) return -1;
                if (!started && Native.WaitForSingleObject(ev, (uint)timeoutMs) != 0)
                {
                    Native.CancelIoEx(_handle, address);
                    // 取消请求也可能异步完成；完成前缓冲区和 OVERLAPPED 都必须有效。
                    Native.GetOverlappedResult(_handle, address, out _, true);
                    return -1;
                }
                return Native.GetOverlappedResult(_handle, address, out var count, false) ? count : -1;
            }
        }
        finally
        {
            Native.CloseHandle(ev);
        }
    }

    public void Dispose()
    {
        if (_handle == IntPtr.Zero) return;
        Native.CloseHandle(_handle);
        _handle = IntPtr.Zero;
    }
}
