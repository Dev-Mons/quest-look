using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using OpenCvSharp;
using Point = System.Drawing.Point;

sealed class ReviewBoard : IDisposable
{
    public const int Width = 1920, Height = 1080;
    static readonly Color Ink = Color.FromArgb(240, 246, 252);
    static readonly Color Soft = Color.FromArgb(164, 182, 204);
    static readonly Color Rule = Color.FromArgb(48, 65, 85);
    static readonly Color Panel = Color.FromArgb(20, 30, 45);
    static readonly Color Mint = Color.FromArgb(78, 232, 206);
    static readonly Color Gold = Color.FromArgb(255, 197, 91);
    const int Cx = 1692, Cy = 539, Radius = 126;
    const int GraphLeft = 125, GraphRight = 1860, Baseline = 964;
    readonly List<Reading> data;
    readonly double fps;
    readonly Bitmap background = new(Width, Height, PixelFormat.Format24bppRgb);

    static void Label(Graphics g, string text, float x, float y, int size, Color color,
        string family = "Malgun Gothic", bool bold = false, StringAlignment align = StringAlignment.Near)
    {
        using var font = new Font(family, size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var format = new StringFormat { Alignment = align, LineAlignment = StringAlignment.Center };
        g.DrawString(text, font, brush, x, y, format);
    }

    static void Center(Graphics g, string text, float x, float y, int size, Color ink) =>
        Label(g, text, x, y, size, ink, "Segoe UI", true, StringAlignment.Center);

    static PointF Radial(double degree, float radius) =>
        new(Cx + radius * (float)Math.Sin(degree * Math.PI / 180),
            Cy - radius * (float)Math.Cos(degree * Math.PI / 180));

    static void Setup(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.InterpolationMode = InterpolationMode.Bilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
    }

    float TimeX(double index) => GraphLeft + (GraphRight - GraphLeft) * (float)(index / Math.Max(1, data.Count - 1));
    static float AngleY(int degrees) => Baseline - degrees * 0.36f;

    void Plot(Graphics g, Color color, float width)
    {
        using var p = new Pen(color, width) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        for (int i = 1; i < data.Count; i++)
            if (data[i - 1].Degrees is int a && data[i].Degrees is int b && Math.Abs(a - b) <= 180)
                g.DrawLine(p, TimeX(i - 1), AngleY(a), TimeX(i), AngleY(b));
    }

    public ReviewBoard(List<Reading> readings, double frameRate)
    {
        data = readings;
        fps = frameRate;
        using var g = Graphics.FromImage(background);
        Setup(g);
        g.Clear(Color.FromArgb(10, 16, 26));
        using var panel = new SolidBrush(Panel);
        using var mint = new SolidBrush(Mint);
        using var rule = new Pen(Rule, 1);
        g.FillPolygon(mint, new Point[] {new(52, 23), new(72, 67), new(52, 57), new(32, 67)});
        Label(g, "Quest Look", 85, 44, 34, Ink, "Segoe UI", true);
        g.DrawLine(rule, 299, 29, 299, 64);
        Label(g, "퀘스트 방향 분석", 321, 45, 23, Soft, bold: true);
        Label(g, $"{fps:0.##} FPS", 1450, 46, 22, Soft, "Consolas", align: StringAlignment.Far);
        g.DrawLine(rule, 1478, 32, 1478, 60);
        Label(g, $"/  {Clock(data.Count / fps)}", 1700, 46, 26, Soft, "Consolas");

        g.FillRectangle(panel, 1496, 92, 392, 756);
        Label(g, "원본 화살표", 1518, 117, 22, Ink, bold: true);
        Label(g, "4×", 1867, 117, 23, Gold, "Segoe UI", true, StringAlignment.Far);
        g.DrawLine(rule, 1520, 375, 1864, 375);
        using var tick = new Pen(Soft, 2);
        g.DrawEllipse(rule, Cx - Radius, Cy - Radius, Radius * 2, Radius * 2);
        for (int a = 0; a < 360; a += 5)
        {
            bool major = a % 30 == 0;
            g.DrawLine(major ? tick : rule, Radial(a, Radius - (major ? 14 : 7)), Radial(a, Radius));
        }
        g.DrawLine(rule, Cx - 103, Cy, Cx + 103, Cy);
        g.DrawLine(rule, Cx, Cy - 103, Cx, Cy + 103);
        Center(g, "0°", Cx, Cy - 149, 21, Ink);
        Center(g, "−90°", Cx - 158, Cy, 19, Soft);
        Center(g, "+90°", Cx + 158, Cy, 19, Soft);
        Center(g, "180°", Cx, Cy + 145, 19, Soft);
        g.DrawLine(rule, 1520, 788, 1864, 788);
        Label(g, "형태 일치도", 1519, 817, 19, Soft);

        g.FillRectangle(panel, 32, 870, 1856, 185);
        for (int sec = 0; sec * fps < data.Count; sec += 2)
        {
            float x = TimeX(sec * fps);
            g.DrawLine(rule, x, 899, x, 1029);
            Center(g, $"{sec}s", x, 1040, 15, Soft);
        }
        foreach (int deg in new[] { 180, 0, -180 })
        {
            float y = AngleY(deg);
            g.DrawLine(deg == 0 ? tick : rule, GraphLeft, y, GraphRight, y);
            Label(g, $"{deg:+0;-0;0}°", 111, y, 17, Soft, "Consolas", align: StringAlignment.Far);
        }
        Plot(g, Color.FromArgb(90, 112, 139), 3);
    }

    static string Clock(double seconds) => TimeSpan.FromSeconds(seconds).ToString(@"mm\:ss\.fff");

    public Bitmap Render(Mat frame, int index)
    {
        var image = (Bitmap)background.Clone();
        using var g = Graphics.FromImage(image);
        Setup(g);
        using var source = new Bitmap(frame.Width, frame.Height, (int)frame.Step(),
            PixelFormat.Format24bppRgb, frame.Data);
        g.DrawImage(source, new Rectangle(32, 92, 1440, 756), 0, 0, frame.Width, frame.Height, GraphicsUnit.Pixel);
        g.DrawImage(source, new Rectangle(1520, 143, 344, 224),
            ArrowDetector.X - 43, ArrowDetector.Y - 28, 86, 56, GraphicsUnit.Pixel);

        var r = data[index];
        var color = r.Degrees.HasValue ? Mint : Gold;
        using var pen = new Pen(color, 2);
        using var brush = new SolidBrush(color);
        int px = 32 + ArrowDetector.X * 3 / 4, py = 92 + ArrowDetector.Y * 3 / 4;
        foreach (int dx in new[] {-1, 1})
        foreach (int dy in new[] {-1, 1})
        {
            int x = px + dx * 24, y = py + dy * 24;
            g.DrawLine(pen, x, y, x - 10 * dx, y);
            g.DrawLine(pen, x, y, x, y - 10 * dy);
        }
        Label(g, Clock(index / fps), 1509, 46, 29, Ink, "Consolas", true);
        Label(g, $"{r.Match * 100:F1}%", 1866, 817, 23, Ink, "Consolas", true, StringAlignment.Far);

        float time = TimeX(index);
        g.SetClip(new RectangleF(GraphLeft - 3, 890, time - GraphLeft + 3, 145));
        Plot(g, Mint, 4);
        g.ResetClip();
        g.DrawLine(pen, time, 889, time, 1030);
        if (r.Degrees is int angle)
        {
            float y = AngleY(angle);
            g.FillEllipse(Brushes.White, time - 7, y - 7, 14, 14);
            g.FillEllipse(brush, time - 4, y - 4, 8, 8);
            using var arc = new Pen(color, 6) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            if (angle != 0) g.DrawArc(arc, Cx - Radius, Cy - Radius, Radius * 2, Radius * 2, -90, angle);
            g.DrawLine(pen, Radial(angle, 76), Radial(angle, Radius));
            g.FillPolygon(brush, new PointF[] {
                Radial(angle, 83), Radial(angle + 137, 55), Radial(angle, -16), Radial(angle - 137, 55)
            });
        }
        Center(g, r.Degrees is int d ? $"{d:+0;-0;0}°" : "—", Cx - 50, 738, 58, color);
        Label(g, r.Direction, Cx + 92, 744, 27, Ink, bold: true, align: StringAlignment.Center);
        return image;
    }

    public void Dispose() => background.Dispose();
}
