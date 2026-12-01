using System.Drawing.Drawing2D;
using System.Drawing.Text;
using EDD.Interop;
using EDD.Model;
using EDD.Services;

namespace EDD.UI;

/// <summary>
/// 轻量深色低电量浮层提示：无边框、不抢焦点（WS_EX_NOACTIVATE），
/// 5 秒后自动淡出关闭，点击即可收起。
/// </summary>
internal sealed class LowBatteryToast : Form
{
    private static readonly Color Surface = Color.FromArgb(43, 43, 46);
    private static readonly Color Border = Color.FromArgb(72, 73, 78);
    private static readonly Color PrimaryText = Color.FromArgb(237, 238, 240);
    private static readonly Color SecondaryText = Color.FromArgb(176, 177, 182);

    private readonly DeviceConfig _device;
    private readonly int _percent;
    private readonly System.Windows.Forms.Timer _animTimer;
    private readonly System.Windows.Forms.Timer _holdTimer;
    private float _opacity;
    private bool _fadingOut;

    private float UiScale => DeviceDpi / 96f;
    private int Px(float logical) => (int)Math.Round(logical * UiScale);

    public LowBatteryToast(DeviceConfig device, int percent, Point? anchorScreenPoint = null)
    {
        _device = device;
        _percent = percent;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = Surface;

        ClientSize = new Size(Px(300), Px(64));
        using var path = DrawingUtils.RoundedRect(new RectangleF(0, 0, Width, Height), Px(10));
        Region = new Region(path);

        var screen = anchorScreenPoint is { } pt
            ? Screen.FromPoint(pt)
            : Screen.PrimaryScreen!;
        var area = screen.WorkingArea;
        Location = new Point(area.Right - Width - Px(16), area.Bottom - Height - Px(16));

        _animTimer = new System.Windows.Forms.Timer { Interval = 16 };
        _animTimer.Tick += OnAnimTick;

        _holdTimer = new System.Windows.Forms.Timer { Interval = 5000 };
        _holdTimer.Tick += (_, _) =>
        {
            _holdTimer.Stop();
            _fadingOut = true;
            _animTimer.Start();
        };

        Click += (_, _) => Close();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
            cp.ClassStyle |= Native.CS_DROPSHADOW;
            return cp;
        }
    }

    public void ShowPopup()
    {
        _opacity = 0f;
        _fadingOut = false;
        Opacity = 0f;
        Show();
        _animTimer.Start();
        _holdTimer.Start();
    }

    private void OnAnimTick(object? sender, EventArgs e)
    {
        if (!_fadingOut)
        {
            _opacity = Math.Min(1f, _opacity + 0.16f);
            Opacity = _opacity;
            if (_opacity >= 1f) _animTimer.Stop();
        }
        else
        {
            _opacity = Math.Max(0f, _opacity - 0.12f);
            Opacity = _opacity;
            if (_opacity <= 0f)
            {
                _animTimer.Stop();
                Close();
            }
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.Clear(Surface);

        using var borderPen = new Pen(Border, Math.Max(1f, UiScale));
        using var borderPath = DrawingUtils.RoundedRect(
            new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), Px(10));
        g.DrawPath(borderPen, borderPath);

        var accent = DeviceGlyph.ColorFor(_percent, charging: false);
        var iconRect = new RectangleF(Px(16), (Height - Px(24)) / 2f, Px(24), Px(24));
        DeviceGlyph.Draw(g, _device.Kind, iconRect, accent, Math.Max(1.5f, 1.8f * UiScale));

        using var titleFont = new Font("Microsoft YaHei UI", 9.5f * UiScale, FontStyle.Bold, GraphicsUnit.Point);
        using var subFont = new Font("Microsoft YaHei UI", 9f * UiScale, FontStyle.Regular, GraphicsUnit.Point);
        using var titleBrush = new SolidBrush(PrimaryText);
        using var subBrush = new SolidBrush(SecondaryText);

        var textX = Px(52);
        g.DrawString("外设电量偏低", titleFont, titleBrush, textX, Px(12));
        g.DrawString($"{_device.Name} · 剩余 {_percent}%", subFont, subBrush, textX, Px(34));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _animTimer.Dispose();
            _holdTimer.Dispose();
        }
        base.Dispose(disposing);
    }
}
