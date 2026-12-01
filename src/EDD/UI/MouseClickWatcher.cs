using System.Runtime.InteropServices;

namespace EDD.UI;

/// <summary>
/// 全局鼠标钩子：在菜单弹出期间监听整个系统的按键。
///
/// 为什么不用 GetAsyncKeyState 轮询：
///   它有明确的坑 —— 只能读到「本线程入队后的」按键状态，
///   而我们的窗口是 NOACTIVATE 的、拿不到前台身份，
///   点桌面/别的应用时状态读不到，守卫看起来「没反应」。
///
/// 低级鼠标钩子（WH_MOUSE_LL）在系统层面派发，任何窗口的点击都会经过，
/// 是判断「点了菜单外面」最可靠的办法。钩子回调必须极快（系统有超时限制），
/// 所以这里只做一次矩形判断就放手。
/// </summary>
internal sealed class MouseClickWatcher : IDisposable
{
    private const int WH_MOUSE_LL = 14;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_RBUTTONDOWN = 0x0204;
    private const int WM_MBUTTONDOWN = 0x0207;

    private readonly Action<Point> _onClickOutside;
    private readonly Func<Rectangle?> _activeRect;
    private LowLevelMouseProc? _proc;
    private IntPtr _hook = IntPtr.Zero;
    private bool _disposed;

    public MouseClickWatcher(Func<Rectangle?> activeRect, Action<Point> onClickOutside)
    {
        _activeRect = activeRect;
        _onClickOutside = onClickOutside;
    }

    public void Start()
    {
        if (_hook != IntPtr.Zero) return;
        _proc = HookCallback;
        _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
    }

    public void Stop()
    {
        if (_hook == IntPtr.Zero) return;
        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && !_disposed)
        {
            var message = wParam.ToInt32();
            if (message is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN)
            {
                try
                {
                    var rect = _activeRect();
                    if (rect is { } r)
                    {
                        var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                        var point = new Point(data.pt.X, data.pt.Y);
                        if (!r.Contains(point)) _onClickOutside(point);
                    }
                }
                catch
                {
                    // 钩子回调绝不能抛异常，否则系统会卸载钩子
                }
            }
        }

        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);
}
