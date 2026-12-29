using System.Windows.Threading;
using System.Diagnostics;
using System.Net.Http;
using System.IO.Compression;
using System.Security.Cryptography;
using QuestLook.Live;
using System.Windows.Input;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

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

var combos = new TurnSettings { LeftExtraKeys = [Key.D, Key.Space], RightExtraKeys = [Key.Space, Key.A] };
Check(combos.Valid && !(combos with { LeftExtraKeys = [Key.D, Key.D] }).Valid, "Per-direction duplicates");
foreach (var key in new[] { Key.F8, Key.F12, Key.Q, Key.E, Key.LeftCtrl })
    Check(!(combos with { RightExtraKeys = [key] }).Valid, $"Reject invalid extra {key}");

TurnController StartCombo(FakeKeys keys, int angle = -50)
{
    var turn = new TurnController(keys);
    turn.Configure(combos);
    turn.Observe(Frame(angle, 0), 0);
    turn.Toggle(12, 0);
    return turn;
}

{
    var keys = new FakeKeys { PhysicalKey = Key.Space };
    var turn = StartCombo(keys);
    Check(turn.Enabled && keys.Attempts.Count == 0, "Held extra alone prevents a turn");
    keys.PhysicalKey = Key.None;
    turn.Observe(Frame(-50, 10), 10);
    Check(keys.Events.Count == 3, "Start once extra is released");
    turn.Reset();
}
{
    var turn = StartCombo(new FakeKeys(), -18);
    double scheduled = 0;
    turn.ScheduleRelease = deadline => scheduled = deadline;
    turn.Tick(101);
    turn.Observe(Frame(-9, 250), 250);
    Check(Math.Abs(scheduled - 351) < 0.01, "Learn rate from first hold");
    turn.Configure(combos with { LeftExtraKeys = [Key.Space] });
    turn.Toggle(12, 250);
    Check(Math.Abs(scheduled - 300) < 0.01, "Changing extras alone resets rate to 180 degrees/s");
    turn.Reset();
}
Console.WriteLine("Held extra guard and rate reset passed.");

foreach (string reason in new[] { "arrival", "manual", "stop", "configure", "toggle", "reset",
    "target", "focus", "delay", "lost", "jump", "stall", "limit" })
{
    var keys = new FakeKeys();
    var turn = StartCombo(keys, reason is "stall" or "limit" ? -120 : -50);
    turn.Tick(1);
    Check(turn.Status == "Q + D + Space 누르는 중" && keys.Events.SequenceEqual(["Q+", "D+", "Space+"]),
        "Synthetic keys stay down together");
    switch (reason)
    {
        case "arrival": turn.Observe(Frame(-2, 50), 50); break;
        case "manual": keys.ManualInputActive = true; turn.Tick(10); break;
        case "stop": keys.CancelRequested = true; turn.Tick(10); break;
        case "configure": turn.Configure(new()); break;
        case "toggle": turn.Toggle(12, 10); break;
        case "reset": turn.Reset(); break;
        case "target": turn.TargetChanged(10); break;
        case "focus": keys.Active = false; turn.Tick(10); break;
        case "delay": turn.Tick(126); break;
        case "lost": turn.Observe(Frame(null, 10), 10); break;
        case "jump": turn.Observe(Frame(50, 10), 10); break;
        case "limit":
            for (int t = 100; t <= 2500; t += 100)
            {
                Check(keys.Events.Count == 3, "Hold remains active until the limit");
                turn.Observe(Frame(-120 + t / 50, t), t);
            }
            break;
        case "stall":
            for (int t = 100; t <= 300; t += 100) turn.Observe(Frame(-120, t), t);
            break;
    }
    Check(keys.Events.SequenceEqual(["Q+", "D+", "Space+", "Space-", "D-", "Q-"]) &&
        turn.History().Any(line => line.Contains("Q + D + Space 해제")), $"Release combination on {reason}");
    if (reason == "arrival")
    {
        turn.Observe(Frame(50, 200), 200);
        turn.Reset();
        Check(keys.Events.Skip(6).SequenceEqual(["E+", "Space+", "A+", "A-", "Space-", "E-"]),
            "Shared Space can be pressed again on the other side");
    }
}
foreach (bool rollbackFails in new[] { false, true })
{
    var keys = new FakeKeys { FailDownKey = Key.Space };
    if (rollbackFails) keys.FailUpKeys.Add(Key.D);
    var turn = StartCombo(keys);
    Check(!turn.Enabled && turn.CriticalStopReason != null &&
        keys.Attempts.SequenceEqual(["Q+", "D+", "Space+", "D-", "Q-"]), "Rollback partial press");
    Check(turn.CriticalStopReason!.Summary == (rollbackFails ? "D 해제 실패" : "키 입력 실패"), "Rollback status");
    keys.FailUpKeys.Clear();
    turn.Tick(5);
    Check(keys.Attempts.Skip(5).SequenceEqual(rollbackFails ? new[] { "D-" } : []), "Retry failed rollback only");
}
{
    var keys = new FakeKeys();
    var turn = StartCombo(keys);
    keys.FailUpKeys.UnionWith([Key.Space, Key.Q]);
    turn.Toggle(12, 10);
    Check(!turn.Enabled && turn.CriticalStopReason?.Summary == "Q + Space 해제 실패" &&
        turn.CriticalStopReason.Detail.StartsWith("미해제 키: Q: 해제 실패, Space: 해제 실패") &&
        keys.Events.SequenceEqual(["Q+", "D+", "Space+", "D-"]), "Continue past release failures");
    keys.FailUpKeys.Remove(Key.Space);
    turn.Tick(15);
    Check(turn.CriticalStopReason?.Summary == "Q 해제 실패", "Only Q remains");
    turn.Toggle(12, 20);
    Check(!turn.Enabled, "Cannot re-enable while a key is stuck");
    keys.FailUpKeys.Clear();
    turn.Toggle(12, 150);
    Check(turn.Enabled && keys.Attempts.Skip(6).SequenceEqual(["Space-", "Q-", "Q-", "Q-"]),
        "Watchdog and toggle retry only pending keys");
}
Console.WriteLine("Multi-key holds, shared Space, safety stops, rollback and release retries passed.");

static void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}");
}

Check(AutoUpdater.ParseVersion("v1.0.0") == new Version(1, 0, 0) &&
    AutoUpdater.ParseVersion("1.2.0+hash") < AutoUpdater.ParseVersion("1.10.0") &&
    AutoUpdater.ParseVersion("v2.0.0-rc.1") == null, "Stable semantic versions");
var digest = new string('a', 64);
var releaseJson = $$"""
    {"tag_name":"v99.10.0","draft":false,"prerelease":false,"html_url":"https://github.com/Dev-Mons/quest-look/releases/tag/v99.10.0",
     "assets":[{"name":"extras.zip","browser_download_url":"https://github.com/extras.zip"},
               {"name":"QuestLook.zip","digest":"sha256:{{digest}}","browser_download_url":"https://github.com/QuestLook.zip"},
               {"name":"QuestLook.zip.sha256","browser_download_url":"https://github.com/QuestLook.zip.sha256"}]}
    """;
AppRelease? Query(int code, string body)
{
    using var client = new HttpClient(new LocalRelease(code, body));
    return AutoUpdater.CheckAsync(default, client).GetAwaiter().GetResult();
}
var release = Query(200, releaseJson)!;
Check(release.Hash == digest && release.Zip.AbsolutePath == "/QuestLook.zip" &&
    release.Checksum?.AbsolutePath == "/QuestLook.zip.sha256" && release.Version == new Version(99, 10, 0),
    "Select release assets and digest");
Check(Query(404, "") == null && Query(200, releaseJson.Replace("draft\":false", "draft\":true")) == null &&
    Query(200, releaseJson.Replace("prerelease\":false", "prerelease\":true")) == null, "Ignore missing and preview releases");
Reject<HttpRequestException>(() => Query(403, ""));
Reject<System.Text.Json.JsonException>(() => Query(200, "{"));
foreach (var url in new[] { "http://github.com/a", "https://github.com.evil.test", "https://evilgithubusercontent.com",
    "https://github.com@evil.test", "file:///C:/file.zip" })
    Reject<InvalidDataException>(() => Query(200, releaseJson.Replace("https://github.com/QuestLook.zip", url)));
AutoUpdater.Trusted("https://release-assets.githubusercontent.com/download");

var fallback = releaseJson.Replace("extras.zip", "notes.txt").Replace("QuestLook.zip", "Windows.zip")
    .Replace("Windows.zip.sha256", "Windows.sha256");
Check(Query(200, fallback)?.Checksum?.AbsolutePath == "/Windows.sha256", "Single ZIP and alternate checksum name");
Reject<InvalidDataException>(() => Query(200, releaseJson.Replace("QuestLook.zip", "Windows.zip")));
Reject<InvalidDataException>(() => Query(200, releaseJson.Replace(digest, "not-hex")));
Reject<InvalidDataException>(() => Query(200, releaseJson.Replace("github.com/Dev-Mons", "evil.test/Dev-Mons")));

void Redirects(params string[] locations)
{
    var handler = new RedirectHandler(locations);
    using var client = new HttpClient(handler);
    using var output = new MemoryStream();
    AutoUpdater.Download(client, release.Zip, output, 32, default).GetAwaiter().GetResult();
    Check(handler.Seen.Last() == new Uri("https://objects.githubusercontent.com/final") &&
        output.Length == 2, "Trusted absolute and relative redirects");
}
Redirects("https://objects.githubusercontent.com/final");
Redirects("https://objects.githubusercontent.com/path/start", "../final");
Reject<InvalidDataException>(() => Redirects("https://example.org/unsafe"));
Reject<InvalidDataException>(() => Redirects("/1", "/2", "/3", "/4", "/5", "/6"));
Console.WriteLine("Release parsing branches and HTTP redirect guards passed.");

var sandbox = Directory.CreateTempSubdirectory("QuestLook-check-").FullName;
try
{
    string Zip(string name)
    {
        var path = Path.Combine(sandbox, Path.GetRandomFileName());
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        archive.CreateEntryFromFile(Path.Combine(Environment.SystemDirectory, "hostname.exe"), name);
        archive.CreateEntry("data/version.txt").Open().Dispose();
        return path;
    }
    foreach (var bad in new[] { "../escaped", @"..\escaped", "C:/escaped", "folder/../escaped", "bad:stream" })
    {
        var badZip = Zip(bad);
        using (var archive = ZipFile.Open(badZip, ZipArchiveMode.Update)) archive.CreateEntry("QuestLook.Live.exe");
        Reject<InvalidDataException>(() => AutoUpdater.Stage(badZip, sandbox, null));
    }
    Check(!File.Exists(Path.Combine(sandbox, "escaped")), "Prevent traversal before writing");
    Reject<InvalidDataException>(() => AutoUpdater.Stage(Zip("other.exe"), sandbox, null));
    var package = Zip("QuestLook.Live.exe");
    using (var archive = ZipFile.OpenRead(package))
    using (var stream = archive.GetEntry("QuestLook.Live.exe")!.Open())
    using (var output = new MemoryStream())
    {
        long remaining = 17;
        Reject<InvalidDataException>(() => AutoUpdater.CopyEntry(stream, output, new byte[8], ref remaining, default));
        Check(output.Length == 16 && remaining == 1, "Stop before writing over the actual stream budget");
    }
    var actual = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(package)));
    Reject<InvalidDataException>(() => AutoUpdater.Stage(package, sandbox, digest));
    var temp = Directory.CreateDirectory(Path.Combine(sandbox, "work area")).FullName;
    using var assets = new HttpClient(new LocalAssets(package, actual));
    var stage = AutoUpdater.PrepareAsync(release with { Hash = null }, temp, default, assets).GetAwaiter().GetResult();
    var nestedZip = Path.Combine(sandbox, "nested.zip");
    using (var archive = ZipFile.Open(nestedZip, ZipArchiveMode.Create))
        archive.CreateEntryFromFile(Path.Combine(stage, "QuestLook.Live.exe"), "QuestLook/QuestLook.Live.exe");
    Check(Path.GetFileName(AutoUpdater.Stage(nestedZip, sandbox, null)) == "QuestLook", "Nested package");
    var install = Directory.CreateDirectory(Path.Combine(sandbox, "설치 폴더 'test'")).FullName;
    AutoUpdater.CheckInstallFolder(install);
    var target = Path.Combine(install, "QuestLook.Live.exe");
    File.WriteAllText(target, "old");
    using var parent = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
    {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
        ArgumentList = { "-NoProfile", "-Command", "[Console]::ReadLine()" }
    })!;
    using var helper = AutoUpdater.Launch(temp, stage, install, parent.Id, redirectErrors: true);
    Check(!helper.WaitForExit(800) && File.ReadAllText(target) == "old", "Wait for running app");
    Directory.CreateDirectory(Path.Combine(install, "data"));
    using (var temporaryLock = File.Open(Path.Combine(install, "data/version.txt"), FileMode.Create, FileAccess.Write, FileShare.None))
    {
        parent.StandardInput.Close();
        Check(parent.WaitForExit(5000) && SpinWait.SpinUntil(() => new FileInfo(target).Length > 3, 5000),
            "Replaced first file after parent exited");
        Thread.Sleep(220);
    }
    Check(helper.WaitForExit(15000) && helper.ExitCode == 0, "Updater retries a transient lock");
    Check(File.ReadAllBytes(target).SequenceEqual(File.ReadAllBytes(Path.Combine(Environment.SystemDirectory, "hostname.exe"))) &&
        File.Exists(Path.Combine(install, "data/version.txt")) && !Directory.Exists(temp), "Replace files and clean staging");
    // Reject a later destination after replacing an existing file, then restore the original.
    var failedTemp = Directory.CreateDirectory(Path.Combine(sandbox, "rollback")).FullName;
    var failedStage = AutoUpdater.Stage(package, failedTemp, actual);
    install = Directory.CreateDirectory(Path.Combine(sandbox, "previous install")).FullName;
    Directory.CreateDirectory(Path.Combine(install, "data"));
    target = Path.Combine(install, "QuestLook.Live.exe");
    File.WriteAllText(target, "previous");
    File.WriteAllText(Path.Combine(failedStage, "added.txt"), "new");
    var added = Path.Combine(install, "added.txt");
    var locked = Path.Combine(install, "data/version.txt");
    using (var exclusive = File.Open(locked, FileMode.Create, FileAccess.Write, FileShare.None))
    using (var rollback = AutoUpdater.Launch(failedTemp, failedStage, install, parent.Id, redirectErrors: true))
    {
        Check(SpinWait.SpinUntil(() => File.Exists(added), 5000), "New file installed before locked file");
        Check(rollback.WaitForExit(10000) && rollback.ExitCode == 1 && File.ReadAllText(target) == "previous" &&
            !Directory.Exists(failedTemp) && !File.Exists(added), "Restore original and delete newly added file");
    }
    Console.WriteLine("Checksum download, transient lock retry, original restore and new file rollback passed.");
    Console.WriteLine("Release JSON, HTTP errors, URLs, SHA-256, ZIP safety, both layouts and Windows replacement passed.");
}
finally
{
    // The restarted hostname.exe may still have its image mapped for a moment.
    for (int attempt = 0; ; attempt++)
    {
        try { Directory.Delete(sandbox, true); break; }
        catch (Exception ex) when (attempt < 40 && ex is IOException or UnauthorizedAccessException)
        {
            Thread.Sleep(100);
        }
    }
}

const ModifierKeys ctrl = ModifierKeys.Control, shift = ModifierKeys.Shift, alt = ModifierKeys.Alt;
{
    using var input = new GameKeys();
    var turn = new TurnController(new PhysicalTestKeys(input));
    input.AlignPressed += (_, version) => turn.Toggle(12, TurnController.Now, version);
    input.StopPressed += turn.CancelIfRequested;
    void Remote(Key key, bool up = false, nuint tag = 0) =>
        input.ProcessKeyboard(KeyInterop.VirtualKeyFromKey(key), up ? 0x90 : 0x10, tag);

    Remote(Key.F8);
    Check(turn.Enabled, "Remote F8 starts alignment");
    Remote(Key.F8);
    Check(turn.Enabled, "Remote F8 repeat does not toggle");
    Remote(Key.F8, up: true);
    Remote(Key.F8);
    Remote(Key.F8, up: true);
    Check(!turn.Enabled, "Second remote F8 stops alignment");
    foreach (var key in new[] { Key.F12, Key.Escape })
    {
        Remote(Key.F8);
        Remote(Key.F8, up: true);
        int version = input.CancelVersion;
        Remote(key);
        Remote(key);
        Check(!turn.Enabled && input.CancelRequested && input.CancelVersion == version + 1, $"Remote {key} cancels once");
        Remote(key, up: true);
        Check(!input.CancelRequested, $"Remote {key} released");
    }

    input.SetControlKeys(new(Align: Key.Q) { AlignModifiers = ctrl, StopModifiers = ctrl | shift });
    Remote(Key.LeftCtrl);
    Remote(Key.Q, tag: 0x514C4956);
    Check(!turn.Enabled, "Ignore our own turn key even during a remote chord");
    Remote(Key.Q);
    Check(turn.Enabled && input.ModifiersDown, "Remote Ctrl+Q");
    Remote(Key.LeftCtrl, up: true);
    Remote(Key.Q, up: true);
    Remote(Key.LeftCtrl);
    Remote(Key.RightShift);
    Remote(Key.Q);
    Remote(Key.RightShift, up: true);
    Remote(Key.Q);
    Remote(Key.Q, up: true);
    Check(turn.Enabled, "Changing modifiers during remote repeat cannot trigger a shortcut");
    Remote(Key.RightShift);
    Remote(Key.F12);
    Remote(Key.F12, up: true);
    Remote(Key.RightShift, up: true);
    Remote(Key.LeftCtrl, up: true);
    Check(!turn.Enabled && !input.CancelRequested && double.IsNegativeInfinity(input.LastManualInputAt),
        "Remote stop chord works without changing manual delay");
    input.ProcessKeyboard(0x51, 0, 0); // physical Q
    Remote(Key.Q);
    Remote(Key.Q, up: true);
    Check(input.ManualInputActive, "Remote release preserves held physical key");
    input.ProcessKeyboard(0x51, 0x80, 0);
    Check(!input.ManualInputActive, "Physical release clears manual input");

    // The physical F12 was pressed without modifiers and never matched the stop chord.
    input.SetControlKeys(new() { StopModifiers = alt });
    int f12 = KeyInterop.VirtualKeyFromKey(Key.F12);
    input.ProcessKeyboard(f12, 0, 0);
    Remote(Key.LeftAlt);
    input.ProcessKeyboard(f12, 0x32, 1); // injected, lower integrity, Alt down
    Check(input.CancelRequested, "Remote Alt+F12 with an external input tag");
    input.ProcessKeyboard(f12, 0xB2, 1);
    Check(!input.CancelRequested && input.ManualInputActive, "Only the remote stop chord was released");
    Remote(Key.LeftAlt, up: true);
    input.ProcessKeyboard(f12, 0x80, 0);
    Console.WriteLine("Remote shortcuts, repeats, cancellation and physical input isolation passed.");
}
{
    using var input = new GameKeys();
    void Press(Key key, int flags = 0, nuint tag = 0) => input.ProcessKeyboard(KeyInterop.VirtualKeyFromKey(key), flags, tag);
    void Up(Key key) => Press(key, 0x80);
    int toggles = 0, stops = 0;
    input.AlignPressed += (_, _) => toggles++;
    input.StopPressed += () => stops++;
    input.SetControlKeys(new(Align: Key.F));
    Press(Key.W, 0x10);
    Press(Key.F, 0, 0x514C4956);
    Press(Key.Escape, 0x10, 0x514C4956);
    Press(Key.Q, 0, 0x514C4956);
    Check(toggles == 0 && stops == 0 && double.IsNegativeInfinity(input.LastManualInputAt) &&
        !input.ManualInputActive, "Ignore unrelated injected keys and our own tagged input");
    Press(Key.F);
    Press(Key.F);
    Up(Key.F);
    Check(toggles == 1 && !input.ManualInputActive, "F only fires on first down");
    Press(Key.LeftCtrl);
    Press(Key.F);
    Up(Key.LeftCtrl);
    Press(Key.F);
    Check(toggles == 1 && input.ManualInputActive, "Ctrl+F remains manual through repeats");
    Up(Key.F);
    var chords = new TurnSettings(Align: Key.F, ManualDelaySeconds: 3)
        { AlignModifiers = ctrl, StopModifiers = ctrl | shift };
    input.SetControlKeys(chords);
    var sink = new PhysicalTestKeys(input);
    var turn = new TurnController(sink);
    turn.Configure(chords);
    input.AlignPressed += (_, version) => turn.Toggle(12, TurnController.Now, version);
    Press(Key.RightCtrl);
    Press(Key.F);
    double before = input.LastManualInputAt;
    double now = TurnController.Now;
    turn.Observe(Frame(-60, now), now);
    Check(turn.Enabled && input.ModifiersDown && !input.ManualInputActive && sink.Events.Count == 0,
        "Guard Ctrl+Q until Ctrl release");
    Up(Key.RightCtrl);
    Press(Key.F);
    turn.Observe(Frame(-60, now + 10), now + 10);
    Up(Key.F);
    Check(input.LastManualInputAt == before && sink.Events.SequenceEqual(["Q+"]),
        "Resume on the very next frame without manual delay");
    Press(Key.Escape);
    Up(Key.Escape);
    turn.Tick(now + 11);
    Check(!turn.Enabled && turn.Status == "사용자 중단" && sink.Events.Last() == "Q-", "Esc between ticks releases Q");
    int stale = input.CancelVersion;
    Press(Key.Escape);
    Press(Key.Escape);
    Check(input.CancelRequested && stops == 2, "Esc held without repeats");
    Up(Key.Escape);
    turn.Toggle(12, now + 12, stale);
    Check(!turn.Enabled, "Esc invalidates queued toggle");
    turn.Toggle(12, now + 13);
    turn.CancelIfRequested();
    Check(turn.Enabled, "Esc while off and delayed cancellation do not block restart");
    Press(Key.LeftCtrl);
    Press(Key.RightShift);
    Press(Key.F12);
    Check(input.CancelRequested, "Stop chord held");
    Up(Key.RightShift);
    Check(!input.CancelRequested, "Stop chord no longer held once Shift is released");
    Up(Key.F12);
    Up(Key.LeftCtrl);
    turn.CancelIfRequested();
    Check(!input.CancelRequested && !turn.Enabled && turn.Status == "사용자 중단" && stops == 3,
        "Ctrl+Shift+F12 tap cancels without watchdog");
    Press(Key.W);
    Press(Key.LeftCtrl);
    Press(Key.F);
    Up(Key.LeftCtrl);
    Up(Key.F);
    turn.Tick(TurnController.Now);
    Check(turn.Enabled && turn.Status == "수동 입력 중", "W survives shortcut suppression");
    Up(Key.W);
    turn.Tick(TurnController.Now + 100);
    Check(turn.Status == "수동 입력 대기", "W release preserves manual delay");
    input.SetControlKeys(new(Align: Key.F, Stop: Key.F) { StopModifiers = shift });
    Press(Key.LeftShift);
    Press(Key.F);
    Check(input.CancelRequested && stops == 4, "Shift+F distinct from F");
    Up(Key.F);
    Up(Key.LeftShift);
    input.SetControlKeys(new(Align: Key.F12, Stop: Key.F) { AlignModifiers = alt });
    int initialToggles = toggles;
    Press(Key.LWin);
    Press(Key.F);
    Check(!input.CancelRequested && input.ManualInputActive, "Win+F does not count as bare Stop");
    Up(Key.F);
    Up(Key.LWin);
    Press(Key.LeftAlt);
    Press(Key.F12, 0x20);
    Up(Key.F12);
    Up(Key.LeftAlt);
    Check(toggles == initialToggles + 1, "Alt+F12 with LLKHF_ALTDOWN");
    Console.WriteLine("Passive shortcuts, manual delay and independent cancellation passed.");
}

string file = Path.Combine(Path.GetTempPath(), $"QuestLook-{Guid.NewGuid():N}.json");
try
{
    File.WriteAllText(file, """{"Tolerance":8,"Align":"F7","Stop":"F10"}""");
    Check(TurnSettings.Load(file) == new TurnSettings(8, Key.F7, Key.F10), "Upgrade previous settings");
    Check(TurnSettings.Load(file).ManualDelaySeconds == 1, "Default manual delay for old settings");
    var shared = new TurnSettings(8, Key.Q, Key.Q) { AlignModifiers = ctrl, StopModifiers = shift };
    Check(shared.Valid && !(shared with { AlignModifiers = shift }).Valid &&
        !(shared with { AlignModifiers = 0 }).Valid && !(shared with { StopModifiers = 0 }).Valid &&
        (shared with { Align = Key.F12 }).Valid && !(shared with { Left = Key.F12 }).Valid,
        "Compare complete chords and reserve bare turn keys");
    var extra = shared with { Stop = Key.Space, RightExtraKeys = [Key.Space] };
    Check(extra.Valid && !(extra with { StopModifiers = 0 }).Valid, "Modified shortcut shares extra key");
    extra.Save(file);
    Check(TurnSettings.Load(file) == extra && extra != (extra with { AlignModifiers = alt }),
        "Modifier equality and extra round trip");
    foreach (var invalid in new[] { "Windows", "Unknown", "Control, Windows", "42" })
    {
        File.WriteAllText(file, $$"""{"Tolerance":8,"StopModifiers":"{{invalid}}"}""");
        Check(TurnSettings.Load(file) == new TurnSettings(), $"Reject {invalid}");
    }
    Check(!TurnSettings.AllowedControl(Key.F4, alt) && !TurnSettings.AllowedControl(Key.Delete, ctrl | alt)
        && !TurnSettings.AllowedControl(Key.Space, alt), "Reject reserved system shortcuts");
    var settings = new TurnSettings(9, Key.F6, Key.F9, Key.Left, Key.Right, 1.25m, 2.125m);
    settings.Save(file);
    Check(TurnSettings.Load(file) == settings, "Settings round trip");
    var saved = combos with { CheckUpdatesOnStartup = false };
    saved.Save(file);
    var loaded = TurnSettings.Load(file);
    Check(loaded == saved && saved.Equals(loaded) && loaded.GetHashCode() == saved.GetHashCode() &&
        loaded != combos && loaded != (saved with { LeftExtraKeys = [Key.Space, Key.D] }), "Structural settings equality");
    var invalidArray = saved with { LeftExtraKeys = default };
    Check(!invalidArray.Valid && !(saved with { RightExtraKeys = default }).Valid &&
        invalidArray == (invalidArray with { }) && invalidArray != (saved with { LeftExtraKeys = [] }),
        "Default immutable arrays are invalid and distinct from empty arrays");
    _ = invalidArray.GetHashCode();
    Reject<InvalidOperationException>(() => invalidArray.Save(file));
    Check(!loaded.CheckUpdatesOnStartup && loaded.LeftExtraKeys.SequenceEqual(combos.LeftExtraKeys) &&
        loaded.RightExtraKeys.SequenceEqual(combos.RightExtraKeys), "Extra keys round trip");
    File.WriteAllText(file, """
        {"Tolerance":7,"Align":"F7","Stop":"F10","Left":"Z","Right":"X",
         "LeftExtraKeys":["D",false,{},null,18,"D","F7","F10","Z","X","F12","Space","Bad","LeftCtrl"],
         "RightExtraKeys":["Space","A","A"]}
        """);
    loaded = TurnSettings.Load(file);
    Check(loaded.Tolerance == 7 && loaded.Left == Key.Z && loaded.Valid &&
        loaded.LeftExtraKeys.SequenceEqual([Key.D, Key.Space]) &&
        loaded.RightExtraKeys.SequenceEqual([Key.Space, Key.A]), "Recover individual entries");
    File.WriteAllText(file, """{"Tolerance":7,"LeftExtraKeys":null,"RightExtraKeys":"Space"}""");
    Check(TurnSettings.Load(file) == new TurnSettings(7), "Ignore malformed extra fields");
    foreach (string invalid in new[] { "-1", "30.001", "0.0001" })
    {
        File.WriteAllText(file, $$"""{"Tolerance":8,"ManualDelaySeconds":{{invalid}}}""");
        Check(TurnSettings.Load(file) == new TurnSettings(8), $"Default only the invalid manual delay ({invalid})");
    }
    File.WriteAllText(file, """{"Tolerance":9,"Align":"E","Stop":"F9"}""");
    Check(TurnSettings.Load(file) == new TurnSettings(), "Do not duplicate a turn key");
    var many = new[] { Key.A, Key.B, Key.C, Key.D, Key.Space, Key.F1, Key.F2, Key.F3,
        Key.NumPad1, Key.NumPad2, Key.NumPad3, Key.PageDown, Key.Home, Key.End, Key.Insert, Key.Delete };
    var longKeys = new TurnSettings(Align: Key.PageDown, Stop: Key.PageUp)
    {
        AlignModifiers = ctrl | shift | alt, StopModifiers = ctrl | shift | alt,
        LeftExtraKeys = [.. many], RightExtraKeys = [.. many]
    };
    longKeys.Save(file);
    Check(TurnSettings.Load(file) == longKeys, "Multi-modifier JSON round trip");
    // Measure the real WPF settings page without showing a window or starting input hooks.
    var layout = new Thread(() =>
    {
        var preview = new MainWindow(file);
        var view = (FrameworkElement)preview.Content;
        void Snapshot(string name)
        {
            view.Measure(new Size(preview.Width, double.PositiveInfinity));
            view.Arrange(new Rect(0, 0, preview.Width, view.DesiredSize.Height));
            view.UpdateLayout();
            var image = new RenderTargetBitmap((int)preview.Width, (int)Math.Ceiling(view.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            var background = new DrawingVisual();
            using (var dc = background.RenderOpen()) dc.DrawRectangle(preview.Background, null, new Rect(view.RenderSize));
            image.Render(background);
            image.Render(view);
            if (Environment.GetEnvironmentVariable("QUESTLOOK_SNAPSHOTS") is not { Length: > 0 } folder) return;
            Directory.CreateDirectory(folder);
            using var output = File.Create(Path.Combine(folder, name + ".png"));
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            png.Save(output);
        }
        preview.TurnStatus.Text = "수동 입력 대기";
        Snapshot("shortcuts-main");
        var labels = preview.ShortcutLabels;
        var bounds = labels.TransformToAncestor(preview.TurnBindings).TransformBounds(new Rect(labels.RenderSize));
        Check(preview.AlignLabel.Text == "Ctrl+Shift+Alt+PgDn" && preview.StopLabel.Text == "Ctrl+Shift+Alt+PgUp" &&
            bounds.Width > 150 && bounds.Right <= preview.TurnStatus.TranslatePoint(new Point(), preview.TurnBindings).X &&
            bounds.Bottom <= preview.TurnBindings.ActualHeight, "Long shortcuts fit next to status");
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click(preview.SettingsButton);
        preview.SettingsPage.MaxHeight = 1600;
        Snapshot("shortcuts-settings");
        foreach (Button button in new[] { preview.AlignButton, preview.StopButton })
        {
            var text = new TextBlock { Text = (string)button.Content, FontSize = button.FontSize,
                FontFamily = button.FontFamily, FontWeight = button.FontWeight };
            text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Check(text.DesiredSize.Width <= button.ActualWidth && text.DesiredSize.Height <= button.ActualHeight &&
                button.TranslatePoint(new Point(), view).X + button.ActualWidth <= view.ActualWidth, "Shortcut button fits");
        }
        foreach (var (key, mods, expected) in new[] { (Key.F, ctrl, "Ctrl+F"), (Key.F8, shift, "Shift+F8"),
            (Key.F1, alt, "Alt+F1"), (Key.F, ctrl | shift, "Ctrl+Shift+F") })
        {
            Click(preview.AlignButton);
            string hint = preview.Validation.Text;
            Check(preview.ReadShortcut(Key.LeftCtrl, ctrl) && preview.Validation.Text == hint &&
                !preview.SaveButton.IsEnabled, "Modifier alone keeps listening");
            bool handled = mods == alt ? preview.ReadShortcut(Key.System, mods, systemKey: key)
                : key == Key.F ? preview.ReadShortcut(Key.ImeProcessed, mods, imeProcessedKey: key)
                : preview.ReadShortcut(key, mods);
            Check(handled && (string)preview.AlignButton.Content == expected &&
                preview.SaveButton.IsEnabled, expected);
        }
        Click(preview.StopButton);
        Check(!preview.ReadShortcut(Key.System, alt, systemKey: Key.F4) && !preview.SaveButton.IsEnabled, "Pass Alt+F4");
        Check(preview.ReadShortcut(Key.F12, alt) && (string)preview.StopButton.Content == "Alt+F12", "Stop binding");
        Click(preview.LeftButton);
        preview.ReadShortcut(Key.F, ctrl);
        Check(!preview.SaveButton.IsEnabled, "No modifiers on rotation");
        preview.ReadShortcut(Key.Escape, 0);
        Check(preview.SaveButton.IsEnabled && preview.SettingsPage.Visibility == Visibility.Visible, "Esc cancels capture");
        preview.ReadShortcut(Key.Escape, 0);
        Check(preview.SettingsPage.Visibility == Visibility.Collapsed, "Esc closes settings");
        preview.Close();
        Console.WriteLine("Shortcut capture and long-label rendering passed.");

        var window = new MainWindow(file);
        window.ShowRelease(release);
        var main = (FrameworkElement)window.Content;
        main.Measure(new Size(window.Width, double.PositiveInfinity));
        main.Arrange(new Rect(main.DesiredSize));
        main.UpdateLayout();
        new RenderTargetBitmap(390, 1000, 96, 96, PixelFormats.Pbgra32).Render(main);
        Check(window.UpdateBanner.ActualHeight > 0 && window.UpdateTitle.Text.Contains("99.10.0"), "New version banner");
        window.SettingsPage.MaxHeight = 360;
        window.SettingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var root = (FrameworkElement)window.Content;
        root.Measure(new Size(window.Width, double.PositiveInfinity));
        root.Arrange(new Rect(root.DesiredSize));
        root.UpdateLayout();
        Check(root.ActualHeight <= 434, "Settings height excludes hidden main view");
        var scroll = window.SettingsPage.Children.OfType<ScrollViewer>().Single();
        Check(scroll.ScrollableHeight > 0 && scroll.ScrollableWidth == 0, "Vertical scrolling only");
        foreach (var panel in new[] { window.LeftExtras, window.RightExtras })
        {
            Check(panel.Children.Count == many.Length && panel.ActualHeight > 60, "Extra buttons wrap");
            foreach (Button chip in panel.Children)
            {
                Check(System.Windows.Automation.AutomationProperties.GetName(chip).EndsWith(" 삭제"), "Accessible chip name");
                var point = chip.TranslatePoint(new Point(), panel);
                Check(point.X >= 0 && point.X + chip.ActualWidth <= panel.ActualWidth &&
                    point.Y + chip.ActualHeight <= panel.ActualHeight, "Extra button fits");
            }
        }
        scroll.ScrollToVerticalOffset(window.LeftExtras.TranslatePoint(new Point(), (UIElement)scroll.Content).Y - 90);
        root.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        scroll.ScrollToEnd();
        root.UpdateLayout();
        bitmap.Render(root);
        Check(window.CheckAtStartup.IsChecked == true && window.SettingsInstall.ActualHeight > 0 &&
            window.UpdatePanel.ActualHeight <= scroll.ViewportHeight && window.CurrentVersion.Text.Contains(AutoUpdater.Current.ToString()),
            "Update settings visible and automatic checks on by default");
        Check(scroll.ViewportWidth - window.UpdatePanel.ActualWidth >= 8, "Scrollbar spacing");
        using var timedOut = new HttpClient(new TimeoutHandler());
        window.CheckForUpdates(false, timedOut).GetAwaiter().GetResult();
        Check(window.UpdateStatus.Text.Contains("시간이 초과") && window.CheckButton.IsEnabled, "Manual timeout in Korean");
        window.CheckForUpdates(true, timedOut).GetAwaiter().GetResult();
        Check(window.UpdateStatus.Text == "", "Silent startup timeout");
        window.CheckButton.IsEnabled = false;
        Check(window.CheckButton.Opacity < 1, "Disabled update button has visual feedback");
        Console.WriteLine("Offscreen update banner and settings panel passed.");
        ((Button)window.LeftExtras.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(window.LeftExtras.Children.Count == many.Length - 1 && window.RightExtras.Children.Count == many.Length,
            "Deleting a shared extra affects one side only");
        Console.WriteLine($"Offscreen settings passed: {many.Length} keys per side, scroll range {scroll.ScrollableHeight:F0}.");
        window.Close();

        // Run cancellation through a real dispatcher without starting game capture or network access.
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var closing = new MainWindow(file);
        closing.ShowRelease(release);
        var started = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var installTask = closing.InstallAsync(async (_, folder, token) =>
        {
            using var output = File.Create(Path.Combine(folder, "download.zip"));
            started.SetResult(folder);
            await Task.Delay(Timeout.Infinite, token);
            throw new Exception("Download should have been cancelled");
        });
        Check(started.Task.Wait(3000), "Download started");
        Check(!closing.DismissUpdateButton.IsEnabled && !closing.ChoosePointButton.IsEnabled &&
            !closing.LogButton.IsEnabled, "Disable dismissal and modals while installing");
        var frame = new DispatcherFrame();
        bool closed = false;
        closing.Closed += (_, _) => { closed = true; frame.Continue = false; };
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timeout.Tick += (_, _) => frame.Continue = false;
        timeout.Start();
        closing.Close();
        Dispatcher.PushFrame(frame);
        timeout.Stop();
        Check(closed && installTask.IsCompletedSuccessfully && !Directory.Exists(started.Task.Result),
            "Close waits for download cancellation and cleanup");
        Console.WriteLine("Install modal guards and download cancellation cleanup passed.");
    });
    layout.SetApartmentState(ApartmentState.STA);
    layout.Start();
    layout.Join();
    File.WriteAllText(file, "{");
    Check(TurnSettings.Load(file) == new TurnSettings(), "Recover from damaged settings");
}
finally { File.Delete(file); }
Console.WriteLine("Tolerance boundaries and settings recovery passed.");

// Exercise the real hook state and controller with a fake foreground window and output sink.
sealed class PhysicalTestKeys(GameKeys input) : ITurnKeys
{
    public List<string> Events { get; } = [];
    public bool CancelRequested => input.CancelRequested;
    public int CancelVersion => input.CancelVersion;
    public bool ModifiersDown => input.ModifiersDown;
    public bool ManualInputActive => input.ManualInputActive;
    public double LastManualInputAt => input.LastManualInputAt;
    public bool Focused(nint window, Target target) => window == target.Handle;
    public bool Down(Key key) => false;
    public bool Send(Key key, bool down)
    {
        Events.Add($"{key}{(down ? "+" : "-")}");
        return true;
    }
}

sealed class FakeKeys : ITurnKeys
{
    public bool Active = true, FailPress, FailRelease;
    public bool CancelRequested { get; set; }
    public bool ModifiersDown { get; set; }
    public bool ManualInputActive { get; set; }
    public double LastManualInputAt { get; set; } = double.NegativeInfinity;
    public string? LastSendError { get; set; }
    public Key FailDownKey;
    public HashSet<Key> FailUpKeys = [];
    public List<string> Attempts = [];
    readonly HashSet<Key> pressed = [];
    public Key PhysicalKey;
    public bool Down(Key key) => Busy || key == PhysicalKey || pressed.Contains(key);
    public bool Busy { get; set; }
    public bool Focused(nint window, Target target) => Active && window == target.Handle;
    public List<string> Events = new();
    public bool Send(Key key, bool down)
    {
        Attempts.Add($"{key}{(down ? "+" : "-")}");
        if (down ? FailPress || key == FailDownKey : FailRelease || FailUpKeys.Contains(key)) return false;
        if (down) pressed.Add(key);
        else pressed.Remove(key);
        Events.Add($"{key}{(down ? "+" : "-")}");
        return true;
    }
}

sealed class TimeoutHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
        Task.FromCanceled<HttpResponseMessage>(new CancellationToken(true));
}

sealed class LocalRelease(int status, string body) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
        Task.FromResult(new HttpResponseMessage((System.Net.HttpStatusCode)status) { Content = new StringContent(body) });
}

sealed class LocalAssets(string package, string hash) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
        Task.FromResult(new HttpResponseMessage
        {
            Content = request.RequestUri!.AbsolutePath.EndsWith(".sha256")
                ? new StringContent($"{hash}  QuestLook.zip")
                : new ByteArrayContent(File.ReadAllBytes(package))
        });
}

sealed class RedirectHandler(string[] locations) : HttpMessageHandler
{
    public List<Uri> Seen { get; } = [];
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.RequestUri!.Host == "example.org" || Seen.Count > 5)
            throw new Exception("Redirect should have been rejected before sending");
        Seen.Add(request.RequestUri);
        if (Seen.Count > locations.Length)
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent("ok") });
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Found)
        {
            Headers = { Location = new Uri(locations[Seen.Count - 1], UriKind.RelativeOrAbsolute) }
        });
    }
}
