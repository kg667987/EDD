using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using EDD.Interop;
using EDD.Services;

namespace EDD.UI;

/// <summary>
/// 任务栏电量条。
///
/// 为什么不用 NotifyIcon：托盘图标最大 24×24 且只能放一张位图，
/// 塞不下「设备图标 + 百分比」；新图标还会被折叠进溢出区，位置不受控。
///
/// 为什么用分层窗口（WS_EX_LAYERED + UpdateLayeredWindow）：
///   1) 任务栏是亚克力/壁纸色，铺任何实心底色都会有色差，很突兀；
///   2) TransparencyKey 做透明会让透明像素「点穿」，只有画了图标的
///      几个像素能接点击，用户必须点得很准；
///   3) 分层窗口用 per-pixel alpha，既能完全透出任务栏，
///      又保留整个矩形的命中测试。
///
/// 视觉原则：**不铺任何背衬**，可读性完全靠图标/文字的深色描边解决，
/// 这样跟任务栏背景零色差。每台设备是一个独立区域，各自有悬停高亮。
/// </summary>
public sealed class TaskbarStrip : Form
{
    private static readonly Color SeparatorColor = Color.FromArgb(150, 210, 212, 218);
    private static readonly Color HoverFill = Color.FromArgb(52, 255, 255, 255);
    private static readonly Color HoverBorder = Color.FromArgb(90, 255, 255, 255);

    private const int ItemGap = 8;
    private const int SeparatorWidth = 1;
    private const int IconSize = 19;
    private const int SidePadding = 6;
    private const int ItemPaddingX = 5;
    private const int ItemPaddingY = 3;

    private readonly BatteryService _service;
    private readonly System.Windows.Forms.Timer _followTimer;
    private readonly System.Windows.Forms.Timer _hotplugTimer;
    private readonly ToolTip _tooltip;
    private Native.WinEventDelegate? _fgHookProc;
    private IntPtr _fgHook;
    private bool _disposed;

    /// <summary>每台设备的绘制区域（相对窗口），用于命中测试与高亮。</summary>
    private readonly List<Rectangle> _itemRects = new();

    private int _hoverIndex = -1;
    private bool _leftPressed;

    public TaskbarStrip(BatteryService service)
    {
        _service = service;

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Black;
        DoubleBuffered = true;
        TopMost = true;

        _tooltip = new ToolTip
        {
            AutoPopDelay = 5000,
            InitialDelay = 350,
            ReshowDelay = 200,
            ShowAlways = true,
        };

        RecalcSize();

        // 120ms 轻量巡检兜底（处理同窗口 F11/视频全屏），空闲时不重绘位图
        _followTimer = new System.Windows.Forms.Timer { Interval = 120 };
        _followTimer.Tick += (_, _) => FollowTaskbar();
        _followTimer.Start();

        // 前台窗口切换立即触发，避免切换全屏应用时出现 1~2 秒延迟
        _fgHookProc = OnForegroundChanged;
        _fgHook = Native.SetWinEventHook(
            Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _fgHookProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);

        _hotplugTimer = new System.Windows.Forms.Timer { Interval = 1500 };
        _hotplugTimer.Tick += (_, _) =>
        {
            _hotplugTimer.Stop();
            DeviceTopologyChanged?.Invoke();
        };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
            return cp;
        }
    }

    private float UiScale => DeviceDpi / 96f;
    private int Px(float logical) => (int)Math.Round(logical * UiScale);

    private static Font ValueFont() =>
        new("Segoe UI", 10.5f, FontStyle.Bold, GraphicsUnit.Point);

    private static string ValueText(DeviceSnapshot snap) =>
        snap.Online ? snap.Percent + "%" : "—";

    // ── 布局：算出每台设备的矩形 ──────────────────────────

    private void RecalcSize()
    {
        using var g = CreateGraphics();
        using var font = ValueFont();

        _itemRects.Clear();

        var x = Px(SidePadding);
        var height = Math.Max(24, TaskbarHeight());
        var devices = _service.Devices;

        for (var i = 0; i < devices.Count; i++)
        {
            var snap = devices[i].Current;

            if (i > 0) x += Px(ItemGap) * 2 + SeparatorWidth;

            var contentWidth = Px(IconSize) + Px(4)
                               + (int)Math.Ceiling(g.MeasureString(ValueText(snap), font).Width);
            var itemWidth = contentWidth + Px(ItemPaddingX) * 2;

            _itemRects.Add(new Rectangle(x, 0, itemWidth, height));
            x += itemWidth;
        }

        Size = new Size(Math.Max(Px(60), x + Px(SidePadding)), height);
    }

    // ── 绘制 ──────────────────────────────────────────────

    private void RenderLayered()
    {
        if (!IsHandleCreated || Width <= 0 || Height <= 0) return;

        using var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        // 与 CreateGraphics() 使用相同的 DeviceDpi，确保测量与绘制字体大小一致
        bitmap.SetResolution(DeviceDpi, DeviceDpi);

        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            // 铺 1/255 透明底：肉眼完全看不出（与任务栏零色差），
            // 但 UpdateLayeredWindow 要求 Alpha > 0 才会接命中测试，
            // 否则点击图标/数字之间的透明像素会直接穿透到任务栏。
            g.Clear(Color.FromArgb(1, 0, 0, 0));

            using var valueFont = ValueFont();
            var devices = _service.Devices;

            for (var i = 0; i < devices.Count; i++)
            {
                if (i >= _itemRects.Count) break;
                var state = devices[i];
                var snap = state.Current;
                var rect = _itemRects[i];

                if (i > 0) DrawSeparator(g, rect);

                if (i == _hoverIndex)
                {
                    var hover = new RectangleF(rect.X + 1, rect.Y + Px(ItemPaddingY),
                        rect.Width - 2, rect.Height - Px(ItemPaddingY) * 2);
                    using var path = DrawingUtils.RoundedRect(hover, Px(5));
                    using (var fill = new SolidBrush(HoverFill)) g.FillPath(fill, path);
                    using var border = new Pen(HoverBorder, 1f);
                    g.DrawPath(border, path);
                }

                DrawItem(g, state.Config.Kind, snap, rect, valueFont);
            }
        }

        PushLayeredBitmap(bitmap);
    }

    private void DrawSeparator(Graphics g, Rectangle itemRect)
    {
        var gapCenter = itemRect.X - Px(ItemGap) - SeparatorWidth / 2f;
        using var pen = new Pen(SeparatorColor, 1f);
        g.DrawLine(pen, gapCenter, Height * 0.32f, gapCenter, Height * 0.68f);
    }

    private void DrawItem(Graphics g, string kind, DeviceSnapshot snap, Rectangle rect, Font font)
    {
        var color = StatusColor(snap);
        var contentX = rect.X + Px(ItemPaddingX);
        var iconRect = new RectangleF(contentX, (Height - Px(IconSize)) / 2f, Px(IconSize), Px(IconSize));

        DeviceGlyph.Draw(g, kind, iconRect, Color.FromArgb(105, 0, 0, 0), 2.2f);
        DeviceGlyph.Draw(g, kind, iconRect, color, 1.7f);

        var label = ValueText(snap);
        var size = g.MeasureString(label, font);
        var labelX = contentX + Px(IconSize) + Px(4);
        var labelY = (Height - size.Height) / 2f;

        using (var shadow = new SolidBrush(Color.FromArgb(120, 0, 0, 0)))
        {
            g.DrawString(label, font, shadow, labelX + 1f, labelY + 1f);
        }

        using var brush = new SolidBrush(color);
        g.DrawString(label, font, brush, labelX, labelY);
    }

    /// <summary>
    /// 颜色编码。实时值与 stale 值（设备休眠、显示上次读数）
    /// 靠饱和度区分：stale 明显偏灰，但仍保持足够亮度。
    /// </summary>
    private static Color StatusColor(DeviceSnapshot snap)
    {
        if (!snap.Online) return Color.FromArgb(210, 200, 202, 208);

        var baseColor = DeviceGlyph.ColorFor(snap.Percent, snap.Reading.Charging == true);
        if (!snap.Stale) return baseColor;

        return Color.FromArgb(
            (baseColor.R * 55 + 160 * 45) / 100,
            (baseColor.G * 55 + 162 * 45) / 100,
            (baseColor.B * 55 + 168 * 45) / 100);
    }

    // ── 分层窗口推送 ──────────────────────────────────────

    private void PushLayeredBitmap(Bitmap bitmap)
    {
        var screenDc = Native.GetDC(IntPtr.Zero);
        var memDc = Native.CreateCompatibleDC(screenDc);
        var hBitmap = IntPtr.Zero;
        var oldBitmap = IntPtr.Zero;

        try
        {
            hBitmap = bitmap.GetHbitmap(Color.FromArgb(0));
            oldBitmap = Native.SelectObject(memDc, hBitmap);

            var size = new Native.SIZE { CX = bitmap.Width, CY = bitmap.Height };
            var src = new Native.POINT { X = 0, Y = 0 };
            var topPos = new Native.POINT { X = Left, Y = Top };
            var blend = new Native.BLENDFUNCTION
            {
                BlendOp = Native.AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = Native.AC_SRC_ALPHA,
            };

            Native.UpdateLayeredWindow(Handle, screenDc, ref topPos, ref size,
                memDc, ref src, 0, ref blend, Native.ULW_ALPHA);
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero) Native.SelectObject(memDc, oldBitmap);
            if (hBitmap != IntPtr.Zero) Native.DeleteObject(hBitmap);
            Native.DeleteDC(memDc);
            Native.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    // ── 定位 ──────────────────────────────────────────────

    private static bool IsTaskbarVisible()
    {
        var bar = TaskbarRect();

        var fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == Native.GetShellWindow())
            return true;

        // 桌面（WorkerW/Progman）和任务栏自身（Shell_TrayWnd/Shell_SecondaryTrayWnd）
        // 成为前台窗口时，任务栏本身仍然是可见的，绝不能隐藏电量条。
        var cls = GetWindowClassName(fg);
        if (cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW")
            return true;

        if (!Native.GetWindowRect(fg, out var fr))
            return true;

        var fgRect = fr.ToRectangle();
        var screen = Screen.FromRectangle(bar).Bounds;

        // 只有非桌面/非任务栏的普通前台窗口真正铺满整块屏幕（全屏游戏/视频）时才隐藏
        var isFullscreen = fgRect.Left <= screen.Left
                           && fgRect.Right >= screen.Right
                           && fgRect.Top <= screen.Top
                           && fgRect.Bottom >= screen.Bottom;
        return !isFullscreen;
    }

    private static string GetWindowClassName(IntPtr hwnd)
    {
        var buf = new char[64];
        var len = Native.GetClassName(hwnd, buf, buf.Length);
        return len > 0 ? new string(buf, 0, len) : "";
    }

    private static Rectangle TaskbarRect()
    {
        var tray = Native.FindWindow("Shell_TrayWnd", null);
        if (tray != IntPtr.Zero && Native.GetWindowRect(tray, out var tr))
        {
            var rect = tr.ToRectangle();
            if (rect.Width > 0 && rect.Height > 0) return rect;
        }

        var screen = Screen.PrimaryScreen!;
        var height = Math.Max(32, screen.Bounds.Height - screen.WorkingArea.Height);
        return new Rectangle(screen.Bounds.Left, screen.Bounds.Bottom - height,
            screen.Bounds.Width, height);
    }

    private static int TaskbarHeight() => TaskbarRect().Height;

    private static int TrayNotifyLeft(int fallbackRight)
    {
        var tray = Native.FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero) return fallbackRight;
        var notify = Native.FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
        if (notify == IntPtr.Zero) return fallbackRight;
        return Native.GetWindowRect(notify, out var r) ? r.Left : fallbackRight;
    }

    /// <summary>
    /// 把窗口贴到任务栏，并根据任务栏是否可见决定显示/隐藏。
    /// 仅在尺寸变化、刚恢复显示或显式要求重绘时调用 RenderLayered，避免空转分配 Bitmap。
    /// </summary>
    public void FollowTaskbar(bool skipVisibilityCheck = false, bool forceRender = false)
    {
        if (!skipVisibilityCheck && !IsTaskbarVisible())
        {
            if (Visible) Hide();
            return;
        }

        var bar = TaskbarRect();
        var anchor = TrayNotifyLeft(bar.Right);

        if (anchor < bar.Right - bar.Width / 2)
        {
            anchor = bar.Right;
        }

        var needsRender = forceRender;
        var nextHeight = Math.Max(24, bar.Height);
        if (Height != nextHeight)
        {
            Height = nextHeight;
            needsRender = true;
        }

        var target = new Point(anchor - Width - Px(4),
                               bar.Top + (bar.Height - Height) / 2);

        if (Location != target) Location = target;
        if (!Visible)
        {
            Show();
            needsRender = true;
        }

        EnsureAboveTaskbar();

        if (needsRender) RenderLayered();
    }

    /// <summary>
    /// 点击任务栏时 Windows 会把 Shell_TrayWnd 提到最前，把电量条压到任务栏下面；
    /// 仅设 WinForms.TopMost = true（值没变时为空操作）无法重新置顶。
    /// 若发现电量条排在任务栏之后，则用 SetWindowPos(HWND_TOPMOST, SWP_NOACTIVATE) 抬回最前。
    /// </summary>
    private void EnsureAboveTaskbar()
    {
        if (!IsHandleCreated) return;
        var tray = Native.FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero) return;

        // 从任务栏往 Z 序上方（GW_HWNDPREV）找，如果找不到自己，说明自己被压在任务栏下方
        var cur = tray;
        for (var i = 0; i < 64 && cur != IntPtr.Zero; i++)
        {
            cur = Native.GetWindow(cur, Native.GW_HWNDPREV);
            if (cur == Handle) return;
        }

        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    // ── 交互：按设备区域 ──────────────────────────────────

    private int HitTest(Point point)
    {
        for (var i = 0; i < _itemRects.Count; i++)
        {
            if (_itemRects[i].Contains(point)) return i;
        }
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var index = HitTest(e.Location);
        if (index == _hoverIndex) return;
        _hoverIndex = index;
        Cursor = index >= 0 ? Cursors.Hand : Cursors.Default;
        UpdateTooltip(index);
        RenderLayered();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverIndex < 0) return;
        _hoverIndex = -1;
        _tooltip.SetToolTip(this, null);
        _tooltip.Hide(this);
        RenderLayered();
    }

    private void UpdateTooltip(int index)
    {
        var devices = _service.Devices;
        if (index < 0 || index >= devices.Count)
        {
            _tooltip.SetToolTip(this, null);
            _tooltip.Hide(this);
            return;
        }

        var state = devices[index];
        var snap = state.Current;
        string status;
        if (snap.Online)
        {
            var tag = snap.Stale ? "上次读数" : snap.Reading.Charging == true ? "充电中" : "实时";
            var time = snap.SuccessTimeText;
            status = $"{snap.Percent}%（{tag} · {time}）";
        }
        else
        {
            status = !string.IsNullOrWhiteSpace(state.Config.Hint)
                ? state.Config.Hint
                : snap.Reading.Error ?? "未读到电量";
        }

        _tooltip.SetToolTip(this, $"{state.Config.Name}\n{status}");
    }

    /// <summary>点击了某台设备（-1 表示点在空白处）。</summary>
    public event Action<int>? ItemClicked;

    /// <summary>右键请求弹出菜单，参数是屏幕坐标。</summary>
    public event Action<Point>? MenuRequested;

    /// <summary>系统检测到设备热插拔（已防抖）。</summary>
    public event Action? DeviceTopologyChanged;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        _tooltip.Hide(this);

        if (e.Button == MouseButtons.Left)
            _leftPressed = true;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);

        if (e.Button == MouseButtons.Right)
        {
            if (ClientRectangle.Contains(e.Location))
                MenuRequested?.Invoke(Cursor.Position);
            return;
        }

        if (e.Button == MouseButtons.Left && _leftPressed)
        {
            _leftPressed = false;
            if (ClientRectangle.Contains(e.Location))
                ItemClicked?.Invoke(HitTest(e.Location));
        }
    }

    public void Sync()
    {
        RecalcSize();
        FollowTaskbar(forceRender: true);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Sync();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_DEVICECHANGE)
        {
            var code = m.WParam.ToInt32();
            if (code is Native.DBT_DEVNODES_CHANGED or Native.DBT_DEVICEARRIVAL or Native.DBT_DEVICEREMOVECOMPLETE)
            {
                _hotplugTimer.Stop();
                _hotplugTimer.Start();
            }
        }

        base.WndProc(ref m);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
    }

    private void OnForegroundChanged(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (_disposed || !IsHandleCreated) return;
        BeginInvoke(() =>
        {
            if (!_disposed && IsHandleCreated) FollowTaskbar();
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _disposed = true;
            if (_fgHook != IntPtr.Zero)
            {
                Native.UnhookWinEvent(_fgHook);
                _fgHook = IntPtr.Zero;
            }
            _followTimer.Dispose();
            _hotplugTimer.Dispose();
            _tooltip.Dispose();
        }
        base.Dispose(disposing);
    }
}
