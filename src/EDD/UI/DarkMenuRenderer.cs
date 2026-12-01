using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace EDD.UI;

/// <summary>
/// 深色右键菜单渲染器。
///
/// 系统默认 ContextMenuStrip 是白底 + 蓝色选中条的 Win7 风格，
/// 摆在电量条旁边非常突兀。这里用和电量面板完全相同的配色重绘：
///   Surface #2B2B2E / 文字 #EDEEF0 / 悬停 #3E3E43 / 分隔线 #3A3A3E
/// 并去掉左侧的图标与勾选留白，改成紧凑的圆角菜单。
/// </summary>
internal sealed class DarkMenuRenderer : ToolStripRenderer
{
    private static readonly Color Surface = Color.FromArgb(43, 43, 46);
    private static readonly Color Border = Color.FromArgb(66, 67, 72);
    private static readonly Color TextColor = Color.FromArgb(237, 238, 240);
    private static readonly Color DisabledText = Color.FromArgb(118, 120, 126);
    private static readonly Color HoverBg = Color.FromArgb(62, 62, 67);
    private static readonly Color Separator = Color.FromArgb(58, 58, 62);

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        e.Graphics.Clear(Surface);
        using var brush = new SolidBrush(Surface);
        e.Graphics.FillRectangle(brush, new Rectangle(Point.Empty, e.ToolStrip.Size));
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(Border, 1f);
        e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
    }

    /// <summary>去掉左侧那条图标/勾选留白。</summary>
    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
    {
        // 故意留空：本项目菜单没有图标，留白只会让菜单变宽
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;

        using var path = DrawingUtils.RoundedRect(
            new RectangleF(3, 1, e.Item.Width - 6, e.Item.Height - 2), 4);
        using var brush = new SolidBrush(HoverBg);
        e.Graphics.FillPath(brush, path);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? TextColor : DisabledText;
        base.OnRenderItemText(e);

        if (e.Item is ToolStripMenuItem { Checked: true } item)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(Color.FromArgb(120, 214, 124), 1.8f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round,
            };
            var cx = item.Width - 16f;
            var cy = item.Height / 2f;
            e.Graphics.DrawLines(pen, new[]
            {
                new PointF(cx - 4.5f, cy),
                new PointF(cx - 1.2f, cy + 3.2f),
                new PointF(cx + 4.5f, cy - 3.2f),
            });
        }
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(Separator, 1f);
        var y = e.Item.Height / 2f;
        e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = TextColor;
        base.OnRenderArrow(e);
    }

    /// <summary>把菜单本体裁成圆角，和面板的视觉语言统一。</summary>
    public static void ApplyRoundedRegion(ContextMenuStrip menu)
    {
        if (menu.Width <= 0 || menu.Height <= 0) return;
        using var path = DrawingUtils.RoundedRect(new RectangleF(0, 0, menu.Width, menu.Height), 8);
        menu.Region = new Region(path);
    }
}
