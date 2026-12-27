using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace QuestLook.Simulator;

public partial class Lab : Window
{
    internal readonly Simulation Sim = new();
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(12) };
    readonly Stopwatch clock = Stopwatch.StartNew();
    long previous;
    readonly Random random;
    bool moving;
    int stopAt, nextAt;
    readonly Brush pressed = new SolidColorBrush(Color.FromRgb(16,122,117));
    readonly Brush normal = new SolidColorBrush(Color.FromRgb(37,57,78));

    public Lab() : this(new Random()) { }

    internal Lab(Random random)
    {
        this.random = random;
        InitializeComponent();
        Actual.Data = Camera.Arrow;
        Compass.SetTolerance(3);
        SourceInitialized += (_,_) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(KeyMessage);
        timer.Tick += (_,_) =>
        {
            long now = clock.ElapsedMilliseconds;
            Step((int)Math.Min(100, now - previous));
            previous = now;
        };
        Loaded += (_,_) => { previous = clock.ElapsedMilliseconds; timer.Start(); };
        Deactivated += (_,_) =>
        {
            // The simulated keys are local. Keep tracking when the user
            // checks another window, but never leave a physical key held.
            foreach (var key in new[]{Key.Q,Key.E,Key.F12,Key.Escape}) Sim.Input(key, false);
        };
        Closed += (_,_) => timer.Stop();
        Step(0);
    }

    nint KeyMessage(nint hwnd, int msg, nint vk, nint data, ref bool handled)
    {
        if (msg is not (0x100 or 0x101)) return 0;
        var key = KeyInterop.KeyFromVirtualKey((int)vk);
        if (key is not (Key.Q or Key.E or Key.F8 or Key.Escape or Key.F12)) return 0;
        if (msg == 0x101 || (data & (1 << 30)) == 0) Sim.Input(key, msg == 0x100);
        handled = true;
        return 0;
    }

    void ToggleMotion(object sender, RoutedEventArgs e)
    {
        moving = !moving;
        Sim.TargetSpeed = 0;
        nextAt = Sim.Time;
        FollowButton.Content = moving ? "목표 자동 이동 종료" : "목표 자동 이동 시작";
    }
    void Aim(object sender, RoutedEventArgs e) => Sim.Aim(int.Parse((string)((Button)sender).Tag));
    void Freeze(object sender, RoutedEventArgs e) => Sim.Freeze(1000);
    void Toggle(object sender, RoutedEventArgs e) => Sim.Toggle();
    void Press(object sender, MouseButtonEventArgs e)
    {
        var button = (Button)sender;
        button.CaptureMouse();
        Sim.Input(button == LeftKey ? Key.Q : Key.E, true);
        e.Handled = true;
    }
    void Lift(object sender, MouseEventArgs e)
    {
        var button = (Button)sender;
        Sim.Input(button == LeftKey ? Key.Q : Key.E, false);
        if (button.IsMouseCaptured) button.ReleaseMouseCapture();
    }

    internal void Step(int ms)
    {
        Sim.Rate = Speed.Value;
        Sim.Delay = (int)Delay.Value;
        Sim.Period = (int)Math.Round(1000/Fps.Value);
        if (moving && Sim.Time >= nextAt)
        {
            var (move, rest, speed) = Follow.Next(random);
            stopAt = Sim.Time + move;
            nextAt = stopAt + rest;
            Sim.TargetSpeed = speed;
        }
        else if (Sim.Time >= stopAt) Sim.TargetSpeed = 0;
        Motion.Text = !moving ? "고정 목표" : Sim.TargetSpeed == 0 ?
            $"목표 정지   {(nextAt-Sim.Time)/1000.0:F1}초 후 이동" :
            $"목표 이동   {Sim.TargetSpeed:+0;-0}°/초";
        Sim.Advance(ms);
        SpeedText.Text = $"{Sim.Rate}°/초";
        DelayText.Text = $"{Sim.Delay} ms";
        FpsText.Text = $"{Fps.Value} FPS";
        Rotation.Angle = Sim.Angle;
        Degrees.Text = $"실제 {Sim.Angle:+0.0;-0.0;0}°";
        Compass.Set(Sim.Measured);
        Reading.Text = Sim.Measured.HasValue ? $"인식 {Sim.Measured:+0;-0;0}°    /    허용 ±3°" : "새 목표 인식 대기";
        LeftKey.Background = Sim.Held == Key.Q || Sim.Down(Key.Q) ? pressed : normal;
        RightKey.Background = Sim.Held == Key.E || Sim.Down(Key.E) ? pressed : normal;
        string status = Sim.Status;
        if (!Sim.Enabled && status.Length == 0) status = "정렬 대기";
        if (Sim.Enabled && status.Length == 0)
            status = Sim.Measured is >= -3 and <= 3 ? "정면" : "방향 확인 중";
        State.Text = $"{(Sim.Enabled ? "ON" : "OFF")}   {status}";
        if (moving && !Sim.Enabled) Motion.Text = "목표만 이동 중   ·   F8로 추적 시작";
        Turn.Content = Sim.Enabled ? "자동 정렬 끄기　F8" : "자동 정렬 켜기　F8";
        string recent = string.Join("   ", Sim.Events.TakeLast(6).Select(x=>$"{x.key}{(x.down ? "↓" : "↑")}"));
        Stats.Text = $"자동 입력  {(Sim.Events.Count+1)/2}회　　 {recent}";
    }
}
