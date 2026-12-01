using System.Drawing.Drawing2D;
using EDD.UI;

namespace EDD.Services;

/// <summary>
/// 任务栏电量条复用的两个绘制工具：设备线稿与电量配色。
///
/// 历史上这里叫 TrayIconRenderer，负责生成 16/24 像素的托盘 Icon。
/// 托盘图标方案取消后，图标渲染的整套逻辑（Create/CreateOffline/Style/
/// DrawPercent/ToIcon/DestroyIcon）已经没有调用方，只留下
/// 任务栏条真正在用的这两部分，所以改名为 DeviceGlyph。
/// </summary>
public static class DeviceGlyph
{
    /// <summary>按电量取颜色：正常绿 / 偏低黄 / 告警红 / 充电蓝。</summary>
    public static Color ColorFor(int percent, bool charging)
    {
        if (charging) return Color.FromArgb(96, 190, 250);
        if (percent <= 15) return Color.FromArgb(248, 104, 98);
        if (percent <= 35) return Color.FromArgb(252, 196, 84);
        return Color.FromArgb(120, 214, 124);
    }

    /// <summary>
    /// 在任意矩形里画设备线稿。
    /// 全部用描边而不是填充：填充会糊成一个黑影，认不出是什么设备。
    /// 形状刻意简化，16 像素也认得出。
    /// </summary>
    public static void Draw(Graphics g, string kind, RectangleF rect, Color color, float strokeWidth)
    {
        var stroke = Math.Max(1f, strokeWidth);
        using var pen = new Pen(color, stroke)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };

        var pad = rect.Width * 0.10f;
        var w = rect.Width - pad * 2;
        var x0 = rect.X + pad;
        var y0 = rect.Y + pad;

        switch (kind)
        {
            case "mouse":
            {
                // 竖向椭圆 + 顶部中缝，读作「鼠标」
                var body = new RectangleF(x0 + w * 0.16f, y0, w * 0.68f, w);
                g.DrawEllipse(pen, body);
                g.DrawLine(pen, body.X + body.Width / 2f, body.Y + stroke * 0.7f,
                    body.X + body.Width / 2f, body.Y + body.Height * 0.36f);
                break;
            }

            case "keyboard":
            {
                // 横向圆角矩形 + 内部一条横线，读作「键盘」
                var body = new RectangleF(x0, y0 + w * 0.20f, w, w * 0.56f);
                using var path = DrawingUtils.RoundedRect(body, w * 0.12f);
                g.DrawPath(pen, path);
                g.DrawLine(pen, body.X + w * 0.22f, body.Y + body.Height * 0.66f,
                    body.X + w * 0.78f, body.Y + body.Height * 0.66f);
                break;
            }

            case "headset":
            {
                // 头梁弧 + 两侧实心耳罩，读作「耳机」
                var arc = new RectangleF(x0 + w * 0.06f, y0, w * 0.88f, w * 0.86f);
                g.DrawArc(pen, arc, 195f, 150f);

                var cupW = w * 0.20f;
                var cupH = w * 0.34f;
                var cupY = y0 + w * 0.44f;
                using var fill = new SolidBrush(color);
                using var left = DrawingUtils.RoundedRect(new RectangleF(x0 + w * 0.02f, cupY, cupW, cupH), w * 0.07f);
                using var right = DrawingUtils.RoundedRect(new RectangleF(x0 + w * 0.78f, cupY, cupW, cupH), w * 0.07f);
                g.FillPath(fill, left);
                g.FillPath(fill, right);
                break;
            }

            case "gamepad":
            {
                var body = new RectangleF(x0, y0 + w * 0.24f, w, w * 0.52f);
                using var path = DrawingUtils.RoundedRect(body, w * 0.26f);
                g.DrawPath(pen, path);
                g.DrawLine(pen, body.X + w * 0.28f, body.Y + body.Height / 2f,
                    body.X + w * 0.28f + w * 0.14f, body.Y + body.Height / 2f);
                break;
            }

            default:
            {
                // 未知类别：一个圆角方块，保证不会画出空洞
                using var path = DrawingUtils.RoundedRect(new RectangleF(x0, y0 + w * 0.18f, w, w * 0.62f), w * 0.2f);
                g.DrawPath(pen, path);
                break;
            }
        }
    }
}
