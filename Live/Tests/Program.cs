using QuestLook.Live;
using System.Windows.Input;
using System.IO;

static void Check(bool result, string message)
{
    if (!result) throw new Exception(message);
}

static Sample Frame(int? degrees, double captured) => new("", "",
    degrees is int angle ? new Detection(new Reading(angle, 0.96), default) : null,
    Origin: new Target(12, "test"), CapturedAt: captured);

// Model camera feedback with separate render and delivery delays. Do not send
// actual keyboard input, even on machines where the game is open.
var errors = new List<double>();
foreach (int direction in new[] {-1, 1})
foreach (int initial in new[] {6, 12, 24, 45, 90, 135, 179})
foreach (int framePeriod in new[] {16, 33})
foreach (int delay in new[] {12, 34, 60})
foreach (double rate in new[] {0.12, 0.18, 0.24})
{
    var keys = new FakeKeys();
    var turn = new TurnController(keys);
    // Isolate the first hold to measure predictive accuracy before the next check.
    turn.Configure(new(IntervalSeconds: 3));
    turn.Observe(Frame(initial * direction, -10), 0);
    turn.Toggle(12, 0);
    int up = 0;
    for (int time = 1; time <= 2600; time++)
    {
        if (time % framePeriod == 0)
        {
            int age = 6;
            double visible = Math.Max(time - age - delay, 0);
            if (up > 0) visible = Math.Min(visible, up);
            int angle = (int)Math.Round(initial - rate * visible);
            turn.Observe(Frame(angle * direction, time - age), time);
        }
        if (time % 5 == 0) turn.Tick(time);
        if (keys.Events.Count == 2 && up == 0) up = time;
    }
    string trace = $"{direction*initial}°, {framePeriod}ms, lag={delay}, rate={rate}, held={up}ms";
    Check(keys.Events.SequenceEqual(direction < 0 ? new[]{"Q+", "Q-"} : new[]{"E+", "E-"}), trace);
    double error = Math.Abs(initial - up * rate);
    errors.Add(error);
    if (error > 5) Console.WriteLine($"error={error:F1} {trace}");
}
Console.WriteLine($"{errors.Count} turns, within 3°: {errors.Count(e=>e<=3)}, max error: {errors.Max():F2}°");
Check(errors.Max() < 10, "Unexpected overshoot or early release");

foreach (string hazard in new[] {"lost", "focus", "stall", "frozen", "cancel", "reset", "repeat", "wrong", "wrap", "retry"})
{
    var keys = new FakeKeys();
    var turn = new TurnController(keys);
    turn.Observe(Frame(hazard == "wrap" ? 179 : 80, 0), 0);
    turn.Toggle(12, 1);
    switch (hazard)
    {
        case "lost": turn.Observe(Frame(null, 10), 10); break;
        case "focus": keys.Active = false; turn.Tick(10); break;
        case "stall": for (int t=30;t<=330;t+=30) turn.Observe(Frame(80,t), t); break;
        case "frozen": turn.Tick(130); break;
        case "cancel": keys.CancelRequested = true; turn.Tick(10); break;
        case "reset": turn.Reset(); break;
        case "repeat": turn.Toggle(12, 40); break;
        case "wrong": turn.Observe(Frame(88, 40), 40); break;
        case "wrap":
            turn.Observe(Frame(-180, 20), 20);
            Check(keys.Events.Count == 1, "Backwards wrap confused with zero");
            turn.Observe(Frame(-171, 40), 40);
            break;
        case "retry":
            keys.FailRelease = true;
            turn.Reset();
            keys.FailRelease = false;
            turn.Tick(25);
            break;
    }
    Check(keys.Events.SequenceEqual(new[]{"E+", "E-"}), hazard);
}
foreach (string block in new[] {"none", "off", "busy", "stale", "aligned", "other"})
{
    var keys = new FakeKeys { Active = block != "off", Busy = block == "busy" };
    var turn = new TurnController(keys);
    turn.Observe(Frame(block == "none" ? null : block == "aligned" ? -3 : 90, 0), 0);
    turn.Toggle(block == "other" ? 1 : 12, block == "stale" ? 160 : 10);
    Check(keys.Events.Count == 0, block);
}
Console.WriteLine("Release and start guards passed.");

{
    var keys = new FakeKeys();
    var turn = new TurnController(keys);
    turn.Observe(Frame(80, 0), 0);
    turn.Toggle(12, 0);
    turn.Toggle(12, 40);
    keys.Active = false; // Re-enable from the panel, with the game in the background.
    turn.Toggle(12, 50);
    turn.Observe(Frame(-50, 70), 70);
    Check(turn.Enabled && keys.Events.SequenceEqual(new[]{"E+", "E-"}), "No background input after OFF/ON");
    keys.Active = true;
    turn.Observe(Frame(-50, 90), 90);
    turn.Toggle(12, 100);
    turn.Toggle(12, 110);
    Check(turn.Enabled && keys.Events.SequenceEqual(new[]{"E+", "E-", "Q+", "Q-", "Q+"}),
        "Resume on the same game without a controller restart");
    keys.FailRelease = true;
    turn.Toggle(12, 120);
    turn.Toggle(12, 125);
    Check(!turn.Enabled && keys.Events.Count == 5, "Block restart with an unreleased key");
    keys.FailRelease = false;
    turn.Toggle(12, 130);
    Check(turn.Enabled && keys.Events.TakeLast(2).SequenceEqual(new[]{"Q-", "Q+"}),
        "Finish a pending release before accepting a new turn");
}
{
    // 17 FPS, 90 ms transport and 30 ms in-game latency.
    var keys = new FakeKeys();
    var turn = new TurnController(keys);
    turn.Observe(Frame(90, 910), 1000);
    turn.Toggle(12, 1000);
    for (int t = 5; t <= 600; t += 5)
    {
        if (t % 60 == 0)
            turn.Observe(Frame(90 - (int)Math.Round(Math.Max(0, t-120)*0.18), 910+t), 1000+t);
        turn.Tick(1000+t);
        if (t < 480) Check(keys.Events.Count == 1, $"Interrupted delayed turn at {t} ms");
        if (t >= 520) Check(keys.Events.Count == 2, $"Overshoot during delayed turn at {t} ms");
    }
    Check(turn.Enabled, "Regular delayed feedback must not disable steering");
}
{
    var keys = new FakeKeys();
    var turn = new TurnController(keys);
    turn.Observe(Frame(90, 1000), 1000);
    turn.Toggle(12, 1000);
    turn.Observe(Frame(85, 1000), 1100);
    turn.Tick(1130);
    Check(turn.Enabled && turn.Status == "캡처 지연" && keys.Events.Count == 2,
        "A duplicate timestamp must not keep a held key alive");
    turn.Observe(Frame(-40, 1120), 1280);
    Check(keys.Events.Count == 2, "A stale frame must not restart after a freeze");
    turn.Observe(Frame(0, 1290), 1300);
    Check(turn.Enabled && turn.Status != "캡처 지연", "Clear the delay on fresh feedback");
    turn.Observe(Frame(-40, 1350), 1360);
    Check(keys.Events.Last() == "Q+", "Re-evaluate direction after a freeze");
}
{
    // Sudden direction jump or repeated reverse motion must release safely,
    // never enter "방향 재확인", never stall on drift, and never auto-disable.
    var keys = new FakeKeys();
    var turn = new TurnController(keys);
    turn.Observe(Frame(64, 1000), 1000);
    turn.Toggle(12, 1000);
    turn.Observe(Frame(83, 1060), 1060);
    Check(turn.Enabled && turn.Status != "방향 재확인" && keys.Events.SequenceEqual(new[]{"E+", "E-"}),
        "Release immediately on sudden camera swing without entering recheck state");
    // Even if the target keeps drifting every frame during settle, resume immediately after SettleTime.
    turn.Observe(Frame(-55, 1140), 1140);
    turn.Observe(Frame(-50, 1200), 1200);
    Check(turn.Enabled && turn.Status != "방향 재확인" && keys.Events.SequenceEqual(new[]{"E+", "E-", "Q+"}),
        "Resume immediately after SettleTime without waiting for zero drift");
    // Repeated reverse motion must still release and stay enabled (no auto-OFF).
    turn.Observe(Frame(-65, 1250), 1250);
    Check(turn.Enabled && turn.Status != "방향 재확인" && keys.Events.SequenceEqual(new[]{"E+", "E-", "Q+", "Q-"}),
        "Stay enabled on repeated reverse motion");
    turn.Observe(Frame(-60, 1400), 1400);
    Check(turn.Enabled && keys.Events.SequenceEqual(new[]{"E+", "E-", "Q+", "Q-", "Q+"}),
        "Continue aligning after repeated reverse motion");
}
{
    // Stalls (300ms without movement) and hold limit (2500ms) must release cleanly and stay enabled.
    var keys = new FakeKeys();
    var turn = new TurnController(keys);
    turn.Observe(Frame(80, 1000), 1000);
    turn.Toggle(12, 1000);
    for (int t = 1030; t <= 1330; t += 30) turn.Observe(Frame(80, t), t);
    Check(turn.Enabled && turn.Status != "방향 재확인" && keys.Events.SequenceEqual(new[]{"E+", "E-"}),
        "Stall releases safely without disabling or entering direction recheck");
    turn.Observe(Frame(80, 1500), 1500);
    Check(turn.Enabled && keys.Events.SequenceEqual(new[]{"E+", "E-", "E+"}),
        "Retry after stall once settled");

    // Repeated overshoots must adapt turn rate instead of disabling.
    var oKeys = new FakeKeys();
    var oTurn = new TurnController(oKeys);
    oTurn.Observe(Frame(10, 0), 0);
    oTurn.Toggle(12, 0);
    for (int i = 0; i < 6; i++)
    {
        int sign = i % 2 == 0 ? 1 : -1;
        double t0 = i * 400;
        if (i > 0) oTurn.Observe(Frame(10 * sign, t0), t0);
        oTurn.Tick(t0 + 60);
        oTurn.Observe(Frame(-10 * sign, t0 + 210), t0 + 210);
        Check(oTurn.Enabled, $"Must stay enabled across overshoot #{i + 1}");
    }
}
{
    // Critical input send/release failures must disable and expose a clear CriticalStopReason.
    var keys = new FakeKeys { FailPress = true, LastSendError = "SendInput 실패 (Win32=5)" };
    var turn = new TurnController(keys);
    turn.Observe(Frame(45, 1000), 1000);
    turn.Toggle(12, 1000);
    Check(!turn.Enabled && turn.CriticalStopReason != null &&
        turn.CriticalStopReason.Summary == "키 입력 실패" &&
        turn.CriticalStopReason.Detail.Contains("Win32=5"),
        "Critical press failure disables and records detail");
    keys.FailPress = false;
    keys.LastSendError = null;
    turn.Toggle(12, 1100);
    Check(turn.Enabled && turn.CriticalStopReason == null, "Re-enabling clears prior critical error");

    keys.FailRelease = true;
    keys.LastSendError = "SendInput 해제 실패 (Win32=5)";
    turn.Observe(Frame(0, 1150), 1150);
    Check(!turn.Enabled && turn.CriticalStopReason != null &&
        turn.CriticalStopReason.Summary.EndsWith("해제 실패") &&
        turn.CriticalStopReason.Detail.Contains("Win32=5"),
        "Critical release failure disables and records detail");
}
Console.WriteLine("Re-enable, capture latency, frozen frames and direction recovery passed.");

foreach (int sign in new[] { -1, 1 })
foreach (int tolerance in new[] { 1, 8, 30 })
{
    var keys = new FakeKeys();
    var turn = new TurnController(keys);
    turn.Configure(new(tolerance));
    var edge = Frame(tolerance * sign, 0);
    Check(edge.Hit!.Reading.DirectionFor(tolerance) == "정면", "Direction at tolerance boundary");
    turn.Observe(edge, 0);
    turn.Toggle(12, 1);
    Check(keys.Events.Count == 0, "No input at inclusive boundary");
    turn.Observe(Frame((tolerance + 1) * sign, 10), 10);
    Check(keys.Events.Count == 1, "Start outside tolerance");
    turn.Observe(Frame(tolerance * sign, 15), 15);
    Check(keys.Events.Count == 2, "Release on entry into tolerance");
    turn.Observe(Frame(-sign * tolerance, 160), 160);
    turn.Observe(Frame(-sign * tolerance, 190), 190);
    Check(keys.Events.Count == 2, "No reverse tap after crossing zero");
}

{
    var keys = new FakeKeys();
    var turn = new TurnController(keys);
    turn.Configure(new(Left: Key.A, Right: Key.D, IntervalSeconds: 1));
    turn.Observe(Frame(40, 0), 0);
    turn.Toggle(12, 0);
    turn.Observe(Frame(0, 100), 100);
    turn.Observe(Frame(-18, 300), 300);
    turn.Observe(Frame(-25, 999), 999);
    Check(turn.Enabled && keys.Events.SequenceEqual(new[]{"D+", "D-"}), "Wait between turns, not between frames");
    turn.Observe(Frame(-25, 1000), 1000);
    turn.Observe(Frame(0, 1100), 1100);
    turn.Observe(Frame(0, 2000), 2000);
    turn.Observe(Frame(60, 2900), 2900);
    Check(keys.Events.SequenceEqual(new[]{"D+", "D-", "A+", "A-"}), "Custom keys and idle check cadence");
    turn.Observe(Frame(60, 3000), 3000);
    turn.Toggle(12, 3005);
    turn.Observe(Frame(-80, 5000), 5000);
    Check(!turn.Enabled && keys.Events.TakeLast(2).SequenceEqual(new[]{"D+", "D-"}) &&
        keys.Events.Count == 6, "Toggle off releases and prevents later input");
}
{
    var keys = new FakeKeys();
    var turn = new TurnController(keys);
    turn.Configure(new(Left: Key.Left, Right: Key.Right));
    turn.Toggle(12, 0);
    turn.Observe(Frame(null, 10), 10);
    turn.Observe(Frame(-30, 24), 24);
    turn.Observe(Frame(0, 100), 100);
    turn.Observe(Frame(42, 110), 110);
    Check(keys.Events.Count == 2, "Ignore residual motion during settling");
    turn.Observe(Frame(42, 240), 240);
    turn.Observe(Frame(null, 270), 270);
    keys.Active = false;
    turn.Observe(Frame(-33, 510), 510);
    Check(turn.Enabled && keys.Events.SequenceEqual(new[]{"Left+", "Left-", "Right+", "Right-"}),
        "Real-time tracking must wait during loss of signal or focus");
    keys.Active = true;
    turn.Observe(Frame(-33, 530), 530);
    turn.Observe(Frame(0, 620), 620);
    keys.CancelRequested = true;
    turn.Tick(650);
    keys.CancelRequested = false;
    turn.Observe(Frame(-35, 980), 980);
    Check(!turn.Enabled && keys.Events.Count == 6, "Emergency stop between holds");
}
{
    var keys = new FakeKeys();
    var turn = new TurnController(keys);
    turn.Configure(new(Left: Key.A, Right: Key.D, IntervalSeconds: 0.1m));
    turn.Toggle(12, 0);
    for (int t=0;t<=500;t+=50) turn.Observe(Frame(160 - t/5, t), t);
    Check(keys.Events.SequenceEqual(new[]{"D+"}), "Missed intervals must not interrupt a long hold");
    turn.Configure(new(Left: Key.J, Right: Key.L));
    Check(!turn.Enabled && keys.Events.SequenceEqual(new[]{"D+","D-"}), "Release original key before changing bindings");
}
Console.WriteLine("Toggle, remapping, real-time monitoring and interval checks passed.");

{
    var keys = new FakeKeys();
    var turn = new TurnController(keys);
    turn.Observe(Frame(40, 1000), 1000);
    turn.Toggle(12, 1000);
    keys.ManualInputActive = true;
    keys.LastManualInputAt = 1010;
    // The watchdog must release even before the next frame arrives.
    turn.Tick(1010);
    Check(turn.Enabled && turn.Status == "수동 입력 중" && keys.Events.SequenceEqual(new[] {"E+", "E-"}),
        "A manual hold immediately releases the turn key without toggling off");
    turn.Observe(Frame(-90, 1100), 1100);
    turn.Observe(Frame(-70, 2500), 2500);
    Check(turn.Enabled && turn.Status == "수동 입력 중" && keys.Events.Count == 2,
        "Manual camera motion must not disable alignment or start a turn while input is held");
    keys.ManualInputActive = false;
    keys.LastManualInputAt = 2510;
    turn.Tick(2510);
    turn.Observe(Frame(-70, 3509), 3509);
    Check(turn.Status == "수동 입력 대기" && keys.Events.Count == 2, "Wait the full delay after release");
    turn.Observe(Frame(-70, 3510), 3510);
    Check(turn.Enabled && keys.Events.SequenceEqual(new[] {"E+", "E-", "Q+"}), "Resume with fresh direction");
}
{
    var keys = new FakeKeys();
    var turn = new TurnController(keys);
    turn.Observe(Frame(0, 1000), 1000);
    turn.Toggle(12, 1000);
    keys.ManualInputActive = true;
    keys.LastManualInputAt = 1100;
    turn.Observe(Frame(50, 1200), 1200);
    Check(keys.Events.Count == 0 && turn.Status == "수동 입력 중", "Manual input while idle defers the next turn");
    keys.ManualInputActive = false;
    keys.LastManualInputAt = 1300;
    turn.Observe(Frame(50, 2200), 2200);
    Check(keys.Events.Count == 0, "Idle alignment waits after manual release");
    keys.LastManualInputAt = 2250; // Wheel or a tap between watchdog ticks.
    turn.Tick(2255);
    turn.Observe(Frame(50, 2300), 2300);
    turn.Observe(Frame(50, 3249), 3249);
    Check(keys.Events.Count == 0, "New input resets the countdown");
    turn.Observe(Frame(50, 3250), 3250);
    Check(turn.Enabled && keys.Events.SequenceEqual(new[] {"E+"}), "Resume after the updated deadline");
}
{
    var keys = new FakeKeys { LastManualInputAt = 999 };
    var turn = new TurnController(keys);
    turn.Observe(Frame(40, 1000), 1000);
    turn.Toggle(12, 1000);
    Check(keys.Events.SequenceEqual(new[] {"E+"}), "A prior input event should not delay enabling");
    keys.LastManualInputAt = 1010;
    turn.Observe(Frame(-90, 1010), 1010);
    Check(turn.Enabled && keys.Events.SequenceEqual(new[] {"E+", "E-"}),
        "An input tap must release before the same frame can trigger wrong-direction safety");
    keys.CancelRequested = true;
    turn.Tick(1020);
    Check(!turn.Enabled, "Emergency stop still disables during the manual delay");
}
{
    var keys = new FakeKeys { ManualInputActive = true, LastManualInputAt = 999 };
    var turn = new TurnController(keys);
    turn.Configure(new(ManualDelaySeconds: 0));
    turn.Observe(Frame(40, 1000), 1000);
    turn.Toggle(12, 1000);
    turn.Observe(Frame(40, 1200), 1200);
    Check(turn.Enabled && keys.Events.Count == 0, "A key already held at toggle time must pause alignment");
    keys.ManualInputActive = false;
    keys.LastManualInputAt = 1210;
    turn.Observe(Frame(40, 1210), 1210);
    Check(keys.Events.SequenceEqual(new[] {"E+"}), "Zero delay resumes on the first frame after release");
}
{
    var keys = new FakeKeys();
    var turn = new TurnController(keys);
    turn.Observe(Frame(40, 1000), 1000);
    turn.Toggle(12, 1000);
    turn.Observe(Frame(null, 1100), 1100);
    turn.Observe(Frame(40, 0), 1240);
    turn.Observe(Frame(40, 1090), 1245);
    Check(turn.Enabled && keys.Events.SequenceEqual(new[] {"E+", "E-"}),
        "Missing and pre-release timestamps must not steer after a release");
    turn.Observe(Frame(40, 1230), 1250);
    Check(keys.Events.SequenceEqual(new[] {"E+", "E-", "E+"}),
        "Wall clock completes settling when the frame clock behind it is still safe to steer");
}
{
    var keys = new FakeKeys();
    var turn = new TurnController(keys);
    turn.Observe(Frame(10, 1000), 1000);
    turn.Toggle(12, 1000);
    turn.Tick(1056);
    turn.Observe(Frame(10, 0), 1196);
    Check(turn.Enabled && keys.Events.Count == 2, "Missing timestamp cannot falsely verify a predicted hold");
    turn.Observe(Frame(10, 1200), 1200);
    Check(turn.Enabled && keys.Events.SequenceEqual(new[]{"E+", "E-", "E+"}),
        "A fresh stationary frame retries without disabling");
}
Check(Capture.FrameTime(0, 1000) == 1000 && Capture.FrameTime(1, 1000) == 1000 &&
    Capture.FrameTime(20000000, 1000) == 1000 && Capture.FrameTime(10300000, 1000) == 1000 &&
    Capture.FrameTime(9000000, 1000) == 900, "Normalize missing and divergent timestamps, keeping valid frame age");
Console.WriteLine("Manual pause, resume delay and capture timestamp checks passed.");

string file = Path.Combine(Path.GetTempPath(), $"QuestLook-{Guid.NewGuid():N}.json");
try
{
    File.WriteAllText(file, """{"Tolerance":8,"Align":"F7","Stop":"F10"}""");
    Check(TurnSettings.Load(file) == new TurnSettings(8, Key.F7, Key.F10), "Upgrade previous settings");
    Check(TurnSettings.Load(file).ManualDelaySeconds == 1, "Default manual delay for old settings");
    var settings = new TurnSettings(9, Key.F6, Key.F9, Key.Left, Key.Right, 1.25m, 2.125m);
    settings.Save(file);
    Check(TurnSettings.Load(file) == settings, "Settings round trip");
    foreach (string invalid in new[] { "-1", "30.001", "0.0001" })
    {
        File.WriteAllText(file, $$"""{"Tolerance":8,"ManualDelaySeconds":{{invalid}}}""");
        Check(TurnSettings.Load(file) == new TurnSettings(8), $"Default only the invalid manual delay ({invalid})");
    }
    File.WriteAllText(file, """{"Tolerance":9,"Align":"E","Stop":"F9"}""");
    Check(TurnSettings.Load(file) == new TurnSettings(), "Do not duplicate a turn key");
    File.WriteAllText(file, "{");
    Check(TurnSettings.Load(file) == new TurnSettings(), "Recover from damaged settings");
}
finally { File.Delete(file); }
Console.WriteLine("Tolerance boundaries and settings recovery passed.");

sealed class FakeKeys : ITurnKeys
{
    public bool Active = true, FailPress, FailRelease;
    public bool CancelRequested { get; set; }
    public bool ModifiersDown { get; set; }
    public bool ManualInputActive { get; set; }
    public double LastManualInputAt { get; set; } = double.NegativeInfinity;
    public string? LastSendError { get; set; }
    public bool Down(Key key) => Busy;
    public bool Busy { get; set; }
    public bool Focused(nint window, Target target) => Active && window == target.Handle;
    public List<string> Events = new();
    public bool Send(Key key, bool down)
    {
        if (down && FailPress) return false;
        if (!down && FailRelease) return false;
        Events.Add($"{key}{(down ? "+" : "-")}");
        return true;
    }
}
