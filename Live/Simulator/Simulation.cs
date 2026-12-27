using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuestLook.Live;

namespace QuestLook.Simulator;

// Render the same vector shown on the dial. Cache detections by whole degree so
// the virtual-time sweep can run thousands of turns without skipping the tracker.
static class Camera
{
    public static readonly Geometry Arrow = Geometry.Parse("M 0,-19 L 16,18 0,8 -16,18 Z");
    static readonly Tracker tracker = new();
    static readonly Dictionary<int, Detection?> frames = new();

    public static Detection? Read(double angle)
    {
        int degree = (int)Math.Round(angle);
        if (frames.TryGetValue(degree, out var result)) return result;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new TranslateTransform(64, 64));
            dc.PushTransform(new RotateTransform(degree));
            dc.PushTransform(new ScaleTransform(1.8, 1.8));
            dc.DrawGeometry(Brushes.Gold, null, Arrow);
        }
        var bitmap = new RenderTargetBitmap(128, 128, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        using var mat = new OpenCvSharp.Mat(128, 128, OpenCvSharp.MatType.CV_8UC4);
        bitmap.CopyPixels(Int32Rect.Empty, mat.Data, 128*128*4, 128*4);
        return frames[degree] = tracker.Find(mat);
    }
}

// The simulator is its own input destination. No global hooks or SendInput.
sealed class Simulation : ITurnKeys
{
    static readonly Target scene = new(1, "Simulator");
    readonly Queue<(int due, Sample frame)> frames = new();
    readonly HashSet<Key> manual = new();
    readonly TurnController turn;
    // Use an exact virtual epoch so rounding a timer deadline is repeatable.
    const double epoch = 10000;
    int nextFrame, frozenUntil;
    double wakeAt = double.PositiveInfinity;
    volatile Key auto;
    public int Time { get; private set; }
    public double Angle { get; set; }
    public double TargetSpeed { get; set; }
    public string[] History => turn.History();
    public double Rate { get; set; } = 180;
    public int Period { get; set; } = 33;
    public int Delay { get; set; } = 20;
    public int TickPeriod { get; set; } = 5;
    public int TimerLatency { get; set; } = 1;
    public double ReleasedAt { get; private set; }
    public int RenderLag { get; set; } = 30;
    public bool Visible = true, Active = true;
    public int? Measured { get; private set; }
    public bool Enabled => turn.Enabled;
    public string Status => turn.Status;
    public Key Held => auto;
    public List<(int time, Key key, bool down)> Events { get; } = new();
    public bool ManualInputActive => manual.Count > 0;
    public double LastManualInputAt { get; private set; } = double.NegativeInfinity;
    public bool ModifiersDown => false;
    readonly HashSet<Key> stops = new();
    public bool CancelRequested => stops.Count != 0;
    public bool Down(Key key) => manual.Contains(key);
    public bool Focused(nint window, Target target) => Active && window == scene.Handle && target == scene;

    public Simulation(double start = 90, int tolerance = 3)
    {
        Angle = start;
        turn = new(this, () => epoch + Time);
        turn.ScheduleRelease = deadline => wakeAt = Math.Ceiling(deadline - epoch) + TimerLatency;
        turn.Configure(new(tolerance, ManualDelaySeconds: 0.5m));
    }

    public bool Send(Key key, bool down)
    {
        if (key is not (Key.Q or Key.E) || (down ? auto != Key.None : auto != key))
            throw new InvalidOperationException($"Unbalanced {key} at {Time} ms");
        Events.Add((Time, key, down));
        if (!down) ReleasedAt = TurnController.Now;
        auto = down ? key : Key.None;
        return true;
    }

    public void Toggle() => turn.Toggle(scene.Handle, epoch + Time);

    public void Aim(int degrees)
    {
        turn.TargetChanged(epoch + Time);
        frames.Clear();
        Measured = null;
        Angle = degrees;
    }

    public void Input(Key key, bool down)
    {
        if (key == Key.F8) { if (down) Toggle(); return; }
        if (key is Key.F12 or Key.Escape)
        {
            if (down) stops.Add(key);
            else stops.Remove(key);
        }
        else if (key is Key.Q or Key.E)
        {
            if (!(down ? manual.Add(key) : manual.Remove(key))) return;
            LastManualInputAt = epoch + Time;
        }
        turn.Tick(epoch + Time);
    }

    public void Freeze(int ms)
    {
        frames.Clear();
        frozenUntil = Time + ms;
    }

    public void Advance(int ms)
    {
        int until = Time + ms;
        while (Time < until)
        {
            Time++;
            int q = auto == Key.Q || Down(Key.Q) ? 1 : 0;
            int e = auto == Key.E || Down(Key.E) ? 1 : 0;
            Angle += (TargetSpeed + (q - e) * Rate) / 1000;
            if (Angle > 180) Angle -= 360;
            if (Angle <= -180) Angle += 360;
            if (Time >= frozenUntil && Time >= nextFrame)
            {
                nextFrame = Time + Period;
                var hit = Visible ? Camera.Read(Angle) : null;
                frames.Enqueue((Time + RenderLag + Delay, new("", "", hit,
                    Origin: scene, CapturedAt: epoch + Time + RenderLag)));
            }
            while (frames.TryPeek(out var next) && next.due <= Time)
            {
                var sample = frames.Dequeue().frame;
                Measured = sample.Hit?.Reading.Degrees;
                turn.Observe(sample, epoch + Time);
            }
            if (Time >= wakeAt || Time % TickPeriod == 0)
            {
                if (Time >= wakeAt) wakeAt = double.PositiveInfinity;
                turn.Tick(epoch + Time);
            }
        }
    }
}
