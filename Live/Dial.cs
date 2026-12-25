using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace QuestLook.Live;

public sealed class Dial : FrameworkElement
{
    static readonly Brush Mint = new SolidColorBrush(Color.FromRgb(82, 230, 204));
    static readonly Brush Soft = new SolidColorBrush(Color.FromRgb(165, 186, 208));
    static readonly Pen Rule = new(new SolidColorBrush(Color.FromRgb(54, 77, 103)), 1);
    static readonly Pen Major = new(Soft, 1.6);
    static readonly Geometry Needle = Geometry.Parse("M0,-60 L31,39 0,23 -31,39Z");
    int? degrees;
    int tolerance;

    public void SetTolerance(int value)
    {
        tolerance = value;
        InvalidateVisual();
    }

    public void Set(int? value)
    {
        if (value == degrees) return;
        degrees = value;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        bool mini = ActualHeight < 100;
        double scale = ActualHeight / 228;
        dc.PushTransform(new TranslateTransform(ActualWidth / 2, ActualHeight / 2));
        dc.PushTransform(new ScaleTransform(scale, scale));
        Point At(double a, double r) => new(Math.Sin(a * Math.PI/180)*r, -Math.Cos(a * Math.PI/180)*r);
        dc.DrawEllipse(null, Rule, new Point(), 89, 89);
        if (tolerance > 0)
        {
            var zone = new StreamGeometry();
            using (var path = zone.Open())
            {
                path.BeginFigure(new Point(), true, true);
                path.LineTo(At(-tolerance, 89), false, false);
                path.ArcTo(At(tolerance, 89), new Size(89,89), 0, false, SweepDirection.Clockwise, false, false);
            }
            dc.PushOpacity(0.23);
            dc.DrawGeometry(Mint, null, zone);
            dc.Pop();
        }
        for (int i = 0; i < 360; i += mini ? 30 : 5)
            dc.DrawLine(i % 30 == 0 ? Major : Rule, At(i, i % 30 == 0 ? 77 : 83), At(i, 89));
        if (!mini)
        {
            foreach (var (angle, label) in new[] { (0,"0°"), (90,"+90°"), (180,"180°"), (-90,"−90°") })
            {
                var p = At(angle, angle % 180 == 0 ? 104 : 116);
                var text = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI Semibold"), 13, Soft, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                dc.DrawText(text, new Point(p.X - text.Width/2, p.Y - text.Height/2));
            }
        }
        if (degrees is int a)
        {
            if (a != 0)
            {
                var arc = new StreamGeometry();
                using (var path = arc.Open())
                {
                    path.BeginFigure(At(0,89), false, false);
                    path.ArcTo(At(a,89), new Size(89,89), 0, false,
                        a > 0 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true, false);
                }
                dc.DrawGeometry(null, new Pen(Mint, mini ? 8 : 4), arc);
            }
            dc.DrawEllipse(Mint, null, At(a,89), 4, 4);
            dc.PushTransform(new RotateTransform(a));
            dc.DrawGeometry(Mint, null, Needle);
            dc.Pop();
        }
        else
        {
            dc.DrawEllipse(null, Rule, new Point(), 38, 38);
            dc.DrawLine(Major, new Point(-9,0), new Point(9,0));
            dc.DrawLine(Major, new Point(0,-9), new Point(0,9));
        }
        dc.Pop();
        dc.Pop();
    }
}
