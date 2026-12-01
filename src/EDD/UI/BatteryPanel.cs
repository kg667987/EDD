using System.Drawing.Drawing2D;
using System.Drawing.Text;
using EDD.Interop;
using EDD.Services;

namespace EDD.UI;

/// <summary>
/// 外设电量面板：无边框圆角深色窗口，全部自绘。
/// 布局对齐设计稿 —— 标题栏（图标 + 标题 + 折叠按钮）、
/// 每台设备一行（名称 / 百分比 / 胶囊进度条）、底部状态栏与「立即刷新」。
/// </summary>
public sealed class BatteryPanel : Form
{
    // ── 配色 ──────────────────────────────────────────────
    private static readonly Color WindowBg = Color.FromArgb(43, 43, 46);
    private static readonly Color TitleBarBg = Color.FromArgb(43, 43, 46);
    private static readonly Color Separator = Color.FromArgb(58, 58, 62);
    private static readonly Color PrimaryText = Color.FromArgb(237, 238, 240);
    private static readonly Color SecondaryText = Color.FromArgb(176, 177, 182);
    private static readonly Color FooterText = Color.FromArgb(142, 143, 148);
    private static readonly Color TrackColor = Color.FromArgb(59, 59, 64);
    private static readonly Color BarGreen = Color.FromArgb(76, 175, 80);
    private static readonly Color BarAmber = Color.FromArgb(232, 168, 62);
    private static readonly Color BarRed = Color.FromArgb(224, 92, 86);
    private static readonly Color ButtonBg = Color.FromArgb(54, 54, 58);
    private static readonly Color ButtonBorder = Color.FromArgb(90, 90, 95);
    private static readonly Color ButtonBorderHover = Color.FromArgb(140, 140, 148);
    private static readonly Color HoverBg = Color.FromArgb(62, 62, 67);

    // ── 布局（96 DPI 逻辑像素，运行时按 DPI 缩放）────────
    private const int LogicalWidth = 480;
    private const int TitleBarHeight = 44;
    private const int RowHeight = 64;
    private const int FooterHeight = 76;
    private const int SidePadding = 16;
    private const int BarHeight = 10;
    private const int ButtonWidth = 120;
    private const int ButtonHeight = 34;

    private enum HitArea { None, Hide, Refresh, TitleDrag }

    private readonly BatteryService _service;
    private readonly System.Windows.Forms.Timer _fadeTimer;
    private readonly System.Windows.Forms.Timer _dismissArmTimer;
    private MouseClickWatcher? _dismissWatcher;
    private HitArea _hover = HitArea.None;
    private float _opacity;
    private string? _cachedFooterText;
    private float _cachedFooterFontSize;

    private float UiScale => DeviceDpi / 96f;
    private int Px(float logical) => (int)Math.Round(logical * UiScale);

    public BatteryPanel(BatteryService service)
    {
        _service = service;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        BackColor = WindowBg;
        DoubleBuffered = true;
        ShowInTaskbar = false;
        Text = "EDD · 外设电量";
        KeyPreview = true;

        SyncSize();

        _fadeTimer = new System.Windows.Forms.Timer { Interval = 16 };
        _fadeTimer.Tick += (_, _) =>
        {
            _opacity = Math.Min(1f, _opacity + 0.16f);
            Opacity = _opacity;
            if (_opacity >= 1f) _fadeTimer.Stop();
        };

        _dismissArmTimer = new System.Windows.Forms.Timer { Interval = 260 };
        _dismissArmTimer.Tick += (_, _) =>
        {
            _dismissArmTimer.Stop();
            ArmDismissWatcher();
        };

        ApplyRoundedRegion();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= Native.CS_DROPSHADOW;
            return cp;
        }
    }

    private void SyncSize()
    {
        var count = Math.Max(1, _service.Devices.Count);
        var nextSize = new Size(Px(LogicalWidth), Px(TitleBarHeight + RowHeight * count + FooterHeight));
        if (ClientSize != nextSize) ClientSize = nextSize;
    }

    private void ApplyRoundedRegion()
    {
        using var path = DrawingUtils.RoundedRect(new RectangleF(0, 0, Width, Height), Px(12));
        Region = new Region(path);
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        ApplyRoundedRegion();
    }

    // ── 定位 ──────────────────────────────────────────────

    /// <summary>贴着任务栏所在显示器右下角弹出。</summary>
    public void ShowNearTray(Point? anchorScreenPoint = null)
    {
        SyncSize();
        var screen = anchorScreenPoint is { } pt
            ? Screen.FromPoint(pt)
            : Screen.FromPoint(Cursor.Position);
        var area = screen.WorkingArea;
        Location = new Point(area.Right - Width - Px(16), area.Bottom - Height - Px(16));
        ShowWithFade();
    }

    /// <summary>居中弹出（调试用）。</summary>
    public void ShowCentered()
    {
        SyncSize();
        var area = Screen.PrimaryScreen!.WorkingArea;
        Location = new Point(area.Left + (area.Width - Width) / 2,
                             area.Top + (area.Height - Height) / 2);
        ShowWithFade();
    }

    private void ShowWithFade()
    {
        TopMost = true;
        _opacity = 0f;
        Opacity = 0f;
        Show();
        BringToFront();
        Activate();
        _fadeTimer.Start();

        _dismissArmTimer.Stop();
        _dismissArmTimer.Start();
    }

    private void ArmDismissWatcher()
    {
        _dismissWatcher ??= new MouseClickWatcher(
            () => Visible && Native.GetWindowRect(Handle, out var r)
                ? r.ToRectangle()
                : null,
            _ => Hide());
        _dismissWatcher.Start();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible)
        {
            _dismissArmTimer.Stop();
            _dismissWatcher?.Stop();
        }
    }

    public void UpdateFromService()
    {
        SyncSize();
        Invalidate();
    }

    // ── 绘制 ──────────────────────────────────────────────

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.Clear(WindowBg);

        DrawTitleBar(g);
        DrawSeparator(g);

        var devices = _service.Devices;
        if (devices.Count == 0)
        {
            using var emptyFont = new Font("Microsoft YaHei UI", 10f * UiScale, FontStyle.Regular, GraphicsUnit.Point);
            using var emptyBrush = new SolidBrush(FooterText);
            var rect = new RectangleF(Px(SidePadding), Px(TitleBarHeight),
                Width - Px(SidePadding) * 2, Px(RowHeight));
            using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("暂无已启用设备", emptyFont, emptyBrush, rect, fmt);
        }
        else
        {
            for (var i = 0; i < devices.Count; i++) DrawDeviceRow(g, devices[i], i);
        }

        DrawFooter(g);
    }

    private void DrawTitleBar(Graphics g)
    {
        using (var brush = new SolidBrush(TitleBarBg))
        {
            g.FillRectangle(brush, 0, 0, Width, Px(TitleBarHeight));
        }

        DrawAppIcon(g);

        using var titleFont = new Font("Microsoft YaHei UI", 9.5f * UiScale, FontStyle.Regular, GraphicsUnit.Point);
        using var titleBrush = new SolidBrush(PrimaryText);
        var titleY = (Px(TitleBarHeight) - g.MeasureString("外设电量", titleFont).Height) / 2f;
        g.DrawString("外设电量", titleFont, titleBrush, Px(46), titleY);

        var size = Px(34);
        var y = (Px(TitleBarHeight) - size) / 2f;
        var hideX = Width - Px(10) - size;

        DrawCaptionButton(g, hideX, y, size, HitArea.Hide);
    }

    private void DrawCaptionButton(Graphics g, float x, float y, int size, HitArea area)
    {
        var rect = new RectangleF(x, y, size, size);
        if (_hover == area)
        {
            using var path = DrawingUtils.RoundedRect(rect, Px(6));
            using var brush = new SolidBrush(HoverBg);
            g.FillPath(brush, path);
        }

        using var pen = new Pen(SecondaryText, Math.Max(1f, 1.1f * UiScale));
        var cx = rect.X + size / 2f;
        var cy = rect.Y + size / 2f;
        var half = size * 0.16f;

        if (area == HitArea.Hide)
            g.DrawLine(pen, cx - half, cy, cx + half, cy);
    }

    private void DrawAppIcon(Graphics g)
    {
        var size = Px(20);
        var x = Px(SidePadding);
        var y = (Px(TitleBarHeight) - size) / 2f;
        var rect = new RectangleF(x, y, size, size);

        using var pen = new Pen(SecondaryText, Math.Max(1f, 1.2f * UiScale));
        var body = new RectangleF(rect.X, rect.Y + size * 0.18f, size * 0.78f, size * 0.64f);
        using var path = DrawingUtils.RoundedRect(body, Px(2));
        g.DrawPath(pen, path);

        using var capBrush = new SolidBrush(SecondaryText);
        g.FillRectangle(capBrush, rect.X + size * 0.80f, rect.Y + size * 0.38f,
            size * 0.12f, size * 0.26f);

        using var fill = new SolidBrush(BarGreen);
        g.FillRectangle(fill, body.X + size * 0.10f, body.Y + size * 0.12f,
            body.Width * 0.55f, body.Height - size * 0.24f);
    }

    private void DrawSeparator(Graphics g)
    {
        using var pen = new Pen(Separator, Math.Max(1f, UiScale));
        g.DrawLine(pen, Px(SidePadding), Px(TitleBarHeight), Width - Px(SidePadding), Px(TitleBarHeight));
    }

    private void DrawDeviceRow(Graphics g, DeviceState state, int index)
    {
        var top = Px(TitleBarHeight) + index * Px(RowHeight);
        var snap = state.Current;

        using var nameFont = new Font("Microsoft YaHei UI", 10.5f * UiScale, FontStyle.Regular, GraphicsUnit.Point);
        using var valueFont = new Font("Microsoft YaHei UI", 10.5f * UiScale, FontStyle.Regular, GraphicsUnit.Point);
        using var nameBrush = new SolidBrush(PrimaryText);
        using var valueBrush = new SolidBrush(SecondaryText);

        var textY = top + Px(12);
        g.DrawString(state.Config.Name, nameFont, nameBrush, Px(SidePadding), textY);

        var value = snap.Online ? snap.Percent + "%" : "—";
        var valueWidth = g.MeasureString(value, valueFont).Width;
        var valueX = Width - Px(SidePadding) - valueWidth;
        g.DrawString(value, valueFont, valueBrush, valueX, textY);

        if (snap.Online)
        {
            var tag = snap.Stale ? $"上次读数 · {snap.SuccessTimeText}" : snap.Reading.Charging == true ? "充电中" : null;
            if (tag != null)
            {
                using var tagFont = new Font("Microsoft YaHei UI", 8.5f * UiScale, FontStyle.Regular, GraphicsUnit.Point);
                using var tagBrush = new SolidBrush(FooterText);
                var tagSize = g.MeasureString(tag, tagFont);
                g.DrawString(tag, tagFont, tagBrush,
                    valueX - tagSize.Width - Px(6), textY + Px(3));
            }
        }
        else
        {
            using var hintFont = new Font("Microsoft YaHei UI", 8.5f * UiScale,
                FontStyle.Regular, GraphicsUnit.Point);
            using var hintBrush = new SolidBrush(FooterText);
            var hint = !string.IsNullOrWhiteSpace(state.Config.Hint)
                ? state.Config.Hint
                : snap.Reading.Error ?? "未读到电量";
            var hintWidth = g.MeasureString(hint, hintFont).Width;
            g.DrawString(hint, hintFont, hintBrush,
                Width - Px(SidePadding) - hintWidth, top + Px(52));
        }

        var barRect = new RectangleF(Px(SidePadding), top + Px(40),
            Width - Px(SidePadding) * 2, Px(BarHeight));

        using (var trackPath = DrawingUtils.RoundedRect(barRect, Px(BarHeight / 2f)))
        using (var trackBrush = new SolidBrush(TrackColor))
        {
            g.FillPath(trackBrush, trackPath);
        }

        if (!snap.Online || snap.Percent <= 0) return;

        var full = barRect.Width * Math.Clamp(snap.Percent, 0, 100) / 100f;
        var fillWidth = Math.Max(barRect.Height, full);
        var fillRect = new RectangleF(barRect.X, barRect.Y,
            Math.Min(fillWidth, barRect.Width), barRect.Height);

        using var fillPath = DrawingUtils.RoundedRect(fillRect, Px(BarHeight / 2f));
        using var fillBrush = new SolidBrush(BarColor(snap));
        g.FillPath(fillBrush, fillPath);
    }

    private static Color BarColor(DeviceSnapshot snap)
    {
        if (snap.Reading.Charging == true) return Color.FromArgb(86, 170, 226);
        if (snap.Percent <= 15) return BarRed;
        if (snap.Percent <= 30) return BarAmber;
        return BarGreen;
    }

    private void DrawFooter(Graphics g)
    {
        var count = Math.Max(1, _service.Devices.Count);
        var top = Px(TitleBarHeight) + count * Px(RowHeight);

        var lastRefresh = _service.LastRefresh;
        var time = lastRefresh == DateTime.MinValue
            ? "--:--:--"
            : lastRefresh.ToString("HH:mm:ss");
        var text = "最近轮询 " + time + "（" + _service.RefreshSeconds + " 秒刷新 · 设备动作时即时）";

        var rect = RefreshButtonRect();
        var textArea = new RectangleF(Px(SidePadding), top,
            rect.X - Px(SidePadding) - Px(12), Px(FooterHeight));

        var fontSize = ResolveFooterFontSize(g, text, textArea.Width);
        using var footerFont = new Font("Microsoft YaHei UI", fontSize * UiScale,
            FontStyle.Regular, GraphicsUnit.Point);
        using var footerBrush = new SolidBrush(FooterText);
        using var format = new StringFormat
        {
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap,
        };
        g.DrawString(text, footerFont, footerBrush, textArea, format);

        using var path = DrawingUtils.RoundedRect(rect, Px(4));
        using (var bg = new SolidBrush(_hover == HitArea.Refresh
                   ? Color.FromArgb(66, 66, 71)
                   : ButtonBg))
        {
            g.FillPath(bg, path);
        }

        using var borderPen = new Pen(_hover == HitArea.Refresh ? ButtonBorderHover : ButtonBorder,
            Math.Max(1f, UiScale));
        g.DrawPath(borderPen, path);

        using var buttonFont = new Font("Microsoft YaHei UI", 10.5f * UiScale,
            FontStyle.Regular, GraphicsUnit.Point);
        using var buttonBrush = new SolidBrush(PrimaryText);
        const string label = "立即刷新";
        var labelSize = g.MeasureString(label, buttonFont);
        g.DrawString(label, buttonFont, buttonBrush,
            rect.X + (rect.Width - labelSize.Width) / 2f,
            rect.Y + (rect.Height - labelSize.Height) / 2f);
    }

    private float ResolveFooterFontSize(Graphics g, string text, float maxWidth)
    {
        if (string.Equals(_cachedFooterText, text, StringComparison.Ordinal) && _cachedFooterFontSize > 0)
            return _cachedFooterFontSize;

        var fontSize = 9f;
        while (fontSize > 5f)
        {
            using var f = new Font("Microsoft YaHei UI", fontSize * UiScale, FontStyle.Regular, GraphicsUnit.Point);
            if (g.MeasureString(text, f).Width <= maxWidth) break;
            fontSize -= 0.5f;
        }

        _cachedFooterText = text;
        _cachedFooterFontSize = fontSize;
        return fontSize;
    }

    private RectangleF RefreshButtonRect()
    {
        var count = Math.Max(1, _service.Devices.Count);
        var top = Px(TitleBarHeight) + count * Px(RowHeight);
        return new RectangleF(
            Width - Px(SidePadding) - Px(ButtonWidth),
            top + (Px(FooterHeight) - Px(ButtonHeight)) / 2f,
            Px(ButtonWidth), Px(ButtonHeight));
    }

    // ── 交互 ──────────────────────────────────────────────

    private HitArea HitTest(Point point)
    {
        if (point.Y <= Px(TitleBarHeight))
        {
            var size = Px(34);
            var hideX = Width - Px(10) - size;

            if (point.X >= hideX) return HitArea.Hide;
            return HitArea.TitleDrag;
        }

        if (RefreshButtonRect().Contains(point)) return HitArea.Refresh;
        return HitArea.None;
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover == HitArea.None) return;
        _hover = HitArea.None;
        Invalidate();
    }

    private bool _dragging;
    private Point _dragOrigin;
    private Point _dragWindowOrigin;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        switch (HitTest(e.Location))
        {
            case HitArea.Hide:
                Hide();
                return;
            case HitArea.Refresh:
                _service.RefreshNow();
                return;
            case HitArea.TitleDrag:
                _dragging = true;
                _dragOrigin = e.Location;
                _dragWindowOrigin = Location;
                return;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _dragging = false;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging)
        {
            Location = new Point(
                _dragWindowOrigin.X + (e.Location.X - _dragOrigin.X),
                _dragWindowOrigin.Y + (e.Location.Y - _dragOrigin.Y));
            return;
        }

        var hit = HitTest(e.Location);
        if (hit == _hover) return;
        _hover = hit;
        Cursor = hit is HitArea.Hide or HitArea.Refresh
            ? Cursors.Hand
            : Cursors.Default;
        Invalidate();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape) Hide();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _fadeTimer.Dispose();
            _dismissArmTimer.Dispose();
            _dismissWatcher?.Dispose();
        }
        base.Dispose(disposing);
    }
}
