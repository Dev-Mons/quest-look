using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuestLook.Live;

namespace QuestLook.Simulator;

static class Scenarios
{
    [DllImport("user32")] static extern nint SendMessageW(nint hwnd, int msg, nint key, nint data);

    public static void Run(string folder, TextWriter log)
    {
        static void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
        }
        static bool Aligned(Simulation sim) => sim.Enabled && sim.Held == Key.None &&
            Math.Abs(sim.Angle) <= 3.5 && sim.Measured is >= -3 and <= 3;

        var app = new Application();
        var lab = new Lab(new Random(2318));
        var handle = new WindowInteropHelper(lab).EnsureHandle();
        var sim = lab.Sim;
        void Send(Key key, bool down) => SendMessageW(handle, down ? 0x100 : 0x101, KeyInterop.VirtualKeyFromKey(key), 0);
        Send(Key.Q, true);
        lab.Step(200);
        Send(Key.Q, false);
        Check(Math.Abs(sim.Angle-126)<0.01, "Q left");
        Send(Key.E, true);
        lab.Step(400);
        Send(Key.E, false);
        Check(Math.Abs(sim.Angle-54)<0.01, "E right");
        Send(Key.F8,true);
        Send(Key.F8,false);
        lab.Step(110);
        Check(sim.Held == Key.E, "F8 starts E");
        var body = (FrameworkElement)lab.Content;
        body.Measure(new Size(732,800));
        body.Arrange(new Rect(0,0,732,body.DesiredSize.Height));
        var snapshot = new RenderTargetBitmap(732,(int)Math.Ceiling(body.DesiredSize.Height),96,96,PixelFormats.Pbgra32);
        snapshot.Render(body);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(snapshot));
        using (var file = File.Create(Path.Combine(folder,"lab.png"))) png.Save(file);
        Send(Key.Q,true);
        lab.Step(180);
        Check(sim.Held == Key.None && sim.Enabled, "Manual priority");
        Send(Key.Q,false);
        lab.Step(499);
        Check(sim.Held == Key.None, "Delay after manual release");
        lab.Step(90);
        Check(sim.Held == Key.E, "Resume after manual input");
        Send(Key.F12,true);
        Send(Key.F12,false);
        Check(!sim.Enabled && sim.Held == Key.None,"F12");
        lab.AimLeft.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        lab.Step(3500);
        Check(!sim.Enabled && sim.Held == Key.None && sim.Status == "사용자 중단", "Keep OFF and the stop reason after retargeting");
        Send(Key.F8,true);
        Send(Key.F8,false);
        lab.Step(1800);
        Check(Aligned(sim), "F8 recovery");
        Send(Key.Escape,true);
        Send(Key.Escape,false);
        Check(!sim.Enabled && sim.Status == "사용자 중단", "Esc independent stop");
        Send(Key.F8,true);
        Send(Key.F8,false);
        Check(sim.Enabled, "F8 after Esc");
        lab.Speed.Value = 120;
        foreach (int interval in new[]{220, 250, 120, 330, 99, 165})
        {
            for (int click=0; click<20; click++)
            {
                lab.AimLeft.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                lab.Step(interval);
                Check(sim.Enabled, $"OFF after {click+1} clicks at {interval}ms: {sim.Status}");
            }
            lab.Step(2000);
            Check(Aligned(sim), $"Reacquire -90 after {interval}ms clicks");
        }
        log.WriteLine("120 repeated -90 button clicks at 120 deg/s, 20ms, 30 FPS passed.");
        lab.FollowButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        int starts = 0;
        for (int i=0; i<3000; i++)
        {
            bool stopped = sim.TargetSpeed == 0;
            if (i%250 < 60 && i%11 == 0)
                lab.AimLeft.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            lab.Step(20);
            Check(sim.Enabled, $"Unexpected OFF during automatic motion at {sim.Time} ms: {sim.Status}");
            if (stopped && sim.TargetSpeed != 0) starts++;
        }
        lab.FollowButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Check(starts >= 3 && sim.TargetSpeed == 0, "Automatic movement and pause cycles");
        lab.Step(2500);
        Check(Aligned(sim), "Align after repeated clicks during automatic motion");
        log.WriteLine($"Moving target, repeated clicks, {sim.Events.Count/2} automatic inputs and final alignment passed.");
        lab.Close();
        log.WriteLine("Simulator HWND Q/E, F8, manual override, F12, Esc and re-enable passed.");

        foreach (int speed in new[]{45,180,720})
        foreach (string fault in new[]{"freeze","off","focus","lost","late","swing"})
        {
            var test = new Simulation(-145){ Rate=speed };
            test.Toggle();
            test.Advance(85);
            Check(test.Held == Key.Q, "Starting left");
            switch(fault)
            {
                case "freeze": test.Freeze(600); break;
                case "off": test.Toggle(); break;
                case "focus": test.Active = false; break;
                case "lost": test.Visible = false; break;
                case "late": test.Delay = 200; break;
                case "swing": test.Angle = 85; break;
            }
            test.Advance(230);
            bool released = fault == "swing"
                ? test.Held != Key.Q && test.Events.Any(e => e.key == Key.Q && !e.down) && test.Enabled && test.Status != "방향 재확인"
                : test.Held == Key.None && test.Enabled == (fault != "off");
            Check(released, $"{speed} {fault} release");
            if (fault is "freeze" or "late") Check(test.Status == "캡처 지연",$"{speed} {fault} status");
            test.Advance(500);
            test.Active = test.Visible = true;
            test.Delay = 20;
            if (fault == "off") test.Toggle();
            test.Advance(6000);
            Check(Aligned(test), $"{speed} {fault} recovery {test.Angle} {test.Status}");
        }
        log.WriteLine("18 interruption and recovery cases passed.");

        foreach (int start in new[]{90,-90,8,-8,4,-4})
        foreach (int speed in new[]{45,180,720})
        foreach (int next in new[]{45,180,720})
        {
            var test = new Simulation(150*Math.Sign(start)) { Rate=speed, Delay=95, Period=59 };
            test.Toggle();
            test.Advance(6000);
            Check(Aligned(test), "First sensitivity");
            test.Rate = next;
            test.Angle = start;
            test.Advance(6000);
            Check(Aligned(test), $"Rate change {speed} -> {next}, {start} ended {test.Angle}, {test.Status}");
        }
        log.WriteLine("54 live sensitivity changes passed.");
        var late = new Simulation(100) { Delay=200 };
        late.Toggle();
        late.Advance(500);
        Check(late.Enabled && late.Events.Count == 0 && late.Status == "캡처 지연", "Late before first turn");
        late.Delay = 10;
        late.Advance(2000);
        Check(Aligned(late),"First fresh frame recovery");

        // Exercise the native timer on a real Windows clock, independently
        // of the virtual sweep. The input sink is still local to this process.
        var sink = new Simulation();
        var controller = new TurnController(sink);
        using var timer = new ReleaseTimer(controller);
        Check(controller.ScheduleRelease != null, "High resolution timer unavailable");
        var samples = new List<double>();
        for (int i = 0; i < 10; i++)
        {
            var hit = Camera.Read(i%2 == 0 ? -8 : 8);
            double begin = TurnController.Now;
            controller.Observe(new("", "", hit, Origin: new(1,"Simulator"), CapturedAt:begin), begin);
            controller.Toggle(1,begin);
            Check(sink.Held != Key.None,"Timed press");
            Check(SpinWait.SpinUntil(() => sink.Held == Key.None, 500),"Timed release");
            samples.Add(sink.ReleasedAt-begin);
            controller.Toggle(1,TurnController.Now);
        }
        log.WriteLine($"Windows timer released 10 Q/E taps. Target 44.4 ms, observed {samples.Min():F1} to {samples.Max():F1} ms.");
    }
}
