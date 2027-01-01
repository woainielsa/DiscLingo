using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

internal static class Style
{
    public static readonly Color Ink = Color.FromArgb(26, 40, 68);
    public static readonly Color Muted = Color.FromArgb(79, 97, 122);
    public static readonly Color Accent = Color.FromArgb(36, 78, 185);
    public static readonly Color Tint = Color.FromArgb(229, 238, 255);
    public static readonly Color Canvas = Color.FromArgb(245, 248, 252);
    public static readonly Color Border = Color.FromArgb(213, 223, 236);

    public static Font Font(float size, bool bold = false)
    {
        return new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular);
    }

    public static Label Label(Control parent, string text, int x, int y, int width, int height, float size = 10, bool bold = false)
    {
        var label = new Label {
            Text = text, AutoEllipsis = true, UseMnemonic = false, BackColor = Color.Transparent,
            Font = Font(size, bold), ForeColor = bold ? Ink : Muted, TextAlign = ContentAlignment.MiddleLeft
        };
        label.SetBounds(x, y, width, height);
        parent.Controls.Add(label);
        return label;
    }

    public static Button Button(Control parent, string text, int x, int y, int width, int height, bool primary = false)
    {
        var button = new Button {
            Text = text, Font = Font(10, primary), Cursor = Cursors.Hand,
            FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false,
            BackColor = primary ? Accent : Color.White, ForeColor = primary ? Color.White : Ink
        };
        button.FlatAppearance.BorderColor = Border;
        button.FlatAppearance.BorderSize = primary ? 0 : 1;
        button.SetBounds(x, y, width, height);
        parent.Controls.Add(button);
        return button;
    }

    public static CheckBox Check(Control parent, string label, int x, int y, int width, bool value)
    {
        var check = new CheckBox {
            Text = label, Checked = value, AutoSize = false, BackColor = Color.Transparent,
            ForeColor = Ink, Cursor = Cursors.Hand
        };
        check.SetBounds(x, y, width, 32);
        parent.Controls.Add(check);
        return check;
    }

    public static TextBox Field(Control parent, string text, int x, int y, int width)
    {
        var field = new TextBox { Text = text, ForeColor = Ink, Font = Font(11), BorderStyle = BorderStyle.FixedSingle };
        field.SetBounds(x, y, width, 30);
        parent.Controls.Add(field);
        return field;
    }

    static GraphicsPath Rounded(Rectangle rectangle, int radius)
    {
        var shape = new GraphicsPath();
        int d = 2 * radius;
        int right = rectangle.Right - d, bottom = rectangle.Bottom - d;
        shape.AddArc(rectangle.Left, rectangle.Top, d, d, 180, 90);
        shape.AddArc(right, rectangle.Top, d, d, 270, 90);
        shape.AddArc(right, bottom, d, d, 0, 90);
        shape.AddArc(rectangle.Left, bottom, d, d, 90, 90);
        shape.CloseFigure();
        return shape;
    }

    static void Disc(Graphics g)
    {
        const float cx = 681, cy = 148, radius = 113;
        for (int i = 0; i < 4; i++)
        {
            float r = 132 + i * 24;
            using (var edge = new Pen(Color.FromArgb(42 - i * 8, 144, 235, 246), 1))
                g.DrawEllipse(edge, cx - r, cy - r, r * 2, r * 2);
        }
        using (var shadow = new SolidBrush(Color.FromArgb(48, 7, 14, 40)))
            g.FillEllipse(shadow, cx - radius, cy - radius + 8, radius * 2, radius * 2);
        using (var disc = new LinearGradientBrush(new PointF(cx - radius, cy - 42),
            new PointF(cx + radius, cy + 60), Color.White, Color.White))
        {
            disc.InterpolationColors = new ColorBlend {
                Colors = new[] { Color.FromArgb(101, 234, 217), Color.FromArgb(173, 235, 254),
                    Color.FromArgb(150, 173, 251), Color.FromArgb(201, 185, 255), Color.FromArgb(245, 246, 255), Color.FromArgb(114, 204, 251) },
                Positions = new[] { 0f, .18f, .43f, .65f, .83f, 1f }
            };
            g.FillEllipse(disc, cx - radius, cy - radius, radius * 2, radius * 2);
        }
        for (int i = 0; i < 4; i++)
        {
            using (var streak = new SolidBrush(Color.FromArgb(42, Color.White)))
                g.FillPie(streak, cx - radius, cy - radius, radius * 2, radius * 2, 18 + 90 * i, 19);
        }
        foreach (int r in new[] { 50, 61, 67, 75, 94, 98, 108, 113 })
        {
            using (var ring = new Pen(Color.FromArgb(r == 113 ? 200 : 105, Color.White), r == 113 ? 2 : 1))
                g.DrawEllipse(ring, cx - r, cy - r, r * 2, r * 2);
        }
        using (var ink = new SolidBrush(Color.FromArgb(25, 49, 91)))
            g.FillEllipse(ink, cx - 43, cy - 43, 86, 86);
        g.FillPolygon(Brushes.White, new[] { new PointF(cx - 11, cy - 21), new PointF(cx - 11, cy + 21), new PointF(cx + 23, cy) });
    }

    public static Bitmap Banner()
    {
        var image = new Bitmap(848, 296);
        using (var g = Graphics.FromImage(image))
        using (var outline = Rounded(new Rectangle(0, 0, 847, 295), 16))
        using (var bg = new LinearGradientBrush(new Point(0, 0), new Point(848, 230),
            Color.FromArgb(21, 37, 69), Color.FromArgb(36, 75, 123)))
        using (var title = Font(23, true))
        using (var body = Font(11))
        using (var small = new Font("Segoe UI", 10, FontStyle.Bold))
        using (var accent = new SolidBrush(Color.FromArgb(117, 240, 218)))
        using (var pale = new SolidBrush(Color.FromArgb(215, 228, 247)))
        {
            g.Clear(Canvas);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.FillPath(bg, outline);
            g.SetClip(outline);
            Disc(g);
            g.DrawString("BIN   /   CUE   /   ISO", small, accent, 40, 36);
            g.DrawString("拖入光盘，开始游戏", title, Brushes.White, 35, 69);
            g.DrawString("将 BIN 和 CUE 一起拖到这里，或单独拖入 CUE、ISO。", body, pale, 38, 130);
            g.DrawString("首次使用会提取游戏文件，之后可直接启动。", body, pale, 38, 159);
        }
        return image;
    }
}
