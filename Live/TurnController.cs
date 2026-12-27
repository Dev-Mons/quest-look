using System.Diagnostics;
using System.Windows.Input;

namespace QuestLook.Live;

// Capture, hotkey and watchdog callbacks serialize all state transitions under gate.
// Only a fresh observation may start a hold. The watchdog can only end one.
sealed class TurnController(ITurnKeys keys, Func<double>? clock = null)
{
    public sealed record CriticalStop(string Summary, string Detail, DateTime OccurredAt);

    const double FrameLimit = 125, MaxHoldFrameAge = 200, StallLimit = 300, HoldLimit = 2500;
    const double SettleTime = 140;
    TurnSettings settings = new();
    readonly object gate = new();
    readonly Queue<string> log = new();
    Sample? latest;
    nint window;
    Target? target;
    readonly List<Key> held = new();
    bool enabled;
    int cancelVersion;
    double nextCheck;
    int side;
    double started, lastProgress, deadline, releaseTime, messageUntil;
    double receivedAt, holdFrameAt;
    bool waitingForCapture;
    int? idleAngle;
    double idleAt, drift;
    bool movingAtStart, chasingAway;
    double lastDriftAt = double.NegativeInfinity;
    int initial, previous, remaining, best;
    double firstMotion, lastStill, speed, lag;
    int firstDistance;
    bool settling, verifyMovement, releaseFailed, learnTurn;
    int corrections;
    string message = "";
    CriticalStop? criticalStop;
    bool manualWasActive;
    double seenManualAt, manualResumeAt, manualFrameAfter;
    string? manualStatus;
    readonly double[] rates = [0.18, 0.18]; // degrees/ms, tuned separately per direction
    public Action<double>? ScheduleRelease { get; set; }

    public static double Now => Stopwatch.GetTimestamp() * 1000d / Stopwatch.Frequency;

    public CriticalStop? CriticalStopReason { get { lock (gate) return criticalStop; } }

    public void ClearCriticalStop() { lock (gate) criticalStop = null; }

    public void Configure(TurnSettings next)
    {
        if (!next.Valid) throw new ArgumentException("Invalid turn settings");
        lock (gate)
        {
            Disable("설정 변경", Now);
            if (settings.Left != next.Left || settings.Right != next.Right ||
                !settings.LeftExtraKeys.SequenceEqual(next.LeftExtraKeys) ||
                !settings.RightExtraKeys.SequenceEqual(next.RightExtraKeys))
                rates[0] = rates[1] = 0.18;
            settings = next;
        }
    }

    public bool Enabled { get { lock (gate) return enabled; } }

    public string[] History()
    {
        lock (gate) return log.ToArray();
    }

    void Record(string action, double now)
    {
        if (log.Count >= 256) log.Dequeue();
        string frame = latest?.Hit?.Reading.Degrees is int angle
            ? $"{angle}°  frame={now - latest.CapturedAt:F0}ms" : "no arrow";
        log.Enqueue($"{DateTime.Now:HH:mm:ss.fff}  {(enabled ? "ON " : "OFF")}  {action}  {frame}");
    }

    public string Status
    {
        get
        {
            lock (gate)
                return manualStatus ?? (waitingForCapture ? "캡처 지연" :
                    !enabled || held.Count != 0 || (clock?.Invoke() ?? Now) < messageUntil ? message : "");
        }
    }

    void Report(string text, double now)
    {
        message = text;
        messageUntil = now + 2600;
        Record(text, now);
    }

    public void Toggle(nint game, double now, int? pressedAtVersion = null)
    {
        lock (gate)
        {
            int version = keys.CancelVersion;
            if (pressedAtVersion != null && pressedAtVersion != version) return;
            if (enabled && cancelVersion != version) Disable("사용자 중단", now);
            if (enabled) { Disable("정렬 중단", now); return; }
            if (releaseFailed)
            {
                Release("키 해제됨", now);
                if (releaseFailed) return;
            }
            if (game == 0) { Report("게임 창 대기", now); return; }
            if (keys.CancelRequested) { Report("중단 키 확인", now); return; }
            cancelVersion = version;
            window = game;
            enabled = true;
            criticalStop = null;
            Record("정렬 시작", now);
            nextCheck = now;
            messageUntil = 0;
            seenManualAt = keys.LastManualInputAt;
            manualResumeAt = manualFrameAfter = double.NegativeInfinity;
            if (!PauseForManualInput(now)) CheckDirection(now);
        }
    }

    void ClearTurnPrediction()
    {
        settling = verifyMovement = waitingForCapture = learnTurn = false;
        corrections = 0;
        idleAngle = null;
        lastDriftAt = double.NegativeInfinity;
        drift = 0;
        messageUntil = 0;
    }

    // An explicit waypoint replacement invalidates the current turn. It must
    // never enable a stopped controller or bypass a pending manual pause.
    public void TargetChanged(double now)
    {
        lock (gate)
        {
            latest = null;
            if (!enabled) return;
            if (held.Count != 0) Release("목표 변경", now);
            if (releaseFailed) return;
            ClearTurnPrediction();
            nextCheck = now;
        }
    }

    bool PauseForManualInput(double now)
    {
        bool active = keys.ManualInputActive;
        double activity = keys.LastManualInputAt;
        bool newActivity = activity > seenManualAt;
        bool missedRelease = manualWasActive && !active && !newActivity;
        manualWasActive = active;
        if (newActivity || missedRelease)
        {
            seenManualAt = activity;
            manualFrameAfter = missedRelease ? now : activity;
            manualResumeAt = manualFrameAfter + (double)settings.ManualDelaySeconds * 1000;
        }

        if (active || newActivity || missedRelease)
        {
            bool wasTurning = held.Count != 0;
            if (wasTurning)
            {
                Release("수동 입력 대기", now);
                if (releaseFailed) return true;
                manualFrameAfter = Math.Max(manualFrameAfter, now);
            }
            ClearTurnPrediction();
            nextCheck = now;
            if (wasTurning && !active && now >= manualResumeAt) return true;
        }

        var before = manualStatus;
        manualStatus = active ? "수동 입력 중" : now < manualResumeAt ? "수동 입력 대기" : null;
        if (before != manualStatus) Record(manualStatus ?? "수동 입력 종료", now);
        return manualStatus != null;
    }

    void CheckDirection(double now)
    {
        if (now < nextCheck || latest?.Hit?.Reading.Degrees is not int angle ||
            latest.Origin == null || latest.CapturedAt < manualFrameAfter ||
            now - latest.CapturedAt is < 0 or > FrameLimit ||
            keys.ModifiersDown || keys.Down(settings.Left) || keys.Down(settings.Right) ||
            !keys.Focused(window, latest.Origin)) return;

        var extras = angle < 0 ? settings.LeftExtraKeys : settings.RightExtraKeys;
        if (extras.Any(keys.Down)) return;

        // Schedule from this check, never queue a burst of missed turns.
        nextCheck = now + (double)settings.IntervalSeconds * 1000;
        if (Math.Abs(angle) <= settings.Tolerance) { corrections = 0; return; }
        target = latest.Origin;
        previous = angle;
        initial = remaining = best = Math.Abs(angle);
        started = lastProgress = now;
        firstMotion = lastStill = 0;
        lag = 20;
        side = angle < 0 ? 0 : 1;
        foreach (var key in settings.TurnKeys(side == 0))
        {
            if (!keys.Send(key, true))
            {
                // Disable releases only the keys successfully pressed so far.
                DisableCritical("키 입력 실패", $"{TurnSettings.Label(key)} 누름 실패. {keys.LastSendError}", now);
                return;
            }
            held.Add(key);
        }
        holdFrameAt = latest.CapturedAt;
        message = $"{TurnSettings.Combination(held)} 누르는 중";
        speed = rates[side];
        movingAtStart = now - lastDriftAt < 800;
        double away = movingAtStart ? (side == 0 ? -drift : drift) : 0;
        chasingAway = away > 0.015;
        idleAngle = null;
        drift = 0;
        Record($"{message}  {speed*1000:F0}°/s", now);
        // Bound the initial hold even when the first moving frame is late.
        deadline = now + initial / speed;
        if (chasingAway)
        {
            double closing = speed - away;
            deadline = now + (closing > 0.02
                ? Math.Clamp((initial + away * (now - holdFrameAt + 120)) / closing, 20, 1200)
                : Math.Clamp((initial + 45) / Math.Max(0.04, speed), 250, 1200));
            best += (int)Math.Round(Math.Clamp(away * (now - holdFrameAt + 45), 0, 16));
        }
        else if (movingAtStart)
        {
            // A moving bearing keeps changing during delivery and between taps.
            // Limit prediction to a short horizon in case the target stops.
            deadline = now + Math.Clamp((initial + away * (now - holdFrameAt + 120)) /
                Math.Max(0.04, speed - away), 5, 350);
        }
        ScheduleRelease?.Invoke(deadline);
    }

    public void Observe(Sample sample, double now, CancellationToken token = default)
    {
        lock (gate)
        {
            if (token.IsCancellationRequested) return;
            bool fresh = now - sample.CapturedAt is >= 0 and <= FrameLimit;
            bool duplicate = latest?.Origin == sample.Origin && latest?.Hit != null && sample.Hit != null &&
                latest.CapturedAt <= now && sample.CapturedAt <= latest.CapturedAt;
            if (!duplicate)
            {
                latest = sample;
                if (fresh) receivedAt = now;
            }
            if (!enabled || releaseFailed) return;
            if (keys.CancelRequested || keys.CancelVersion != cancelVersion) { Disable("사용자 중단", now); return; }
            if (PauseForManualInput(now)) return;
            if (duplicate)
            {
                if (held.Count != 0) Safe(now);
                return;
            }
            if (!fresh && held.Count == 0 && sample.Hit != null && !waitingForCapture)
            {
                waitingForCapture = true;
                Record("캡처 지연", now);
            }
            if (waitingForCapture && fresh && sample.CapturedAt > releaseTime)
            {
                waitingForCapture = false;
                messageUntil = 0;
                Record("캡처 재개", now);
            }
            bool idlePair = false;
            // Estimate independent waypoint motion only while no key is held,
            // after any residual animation from the previous key-up.
            if (held.Count == 0 && fresh && sample.CapturedAt >= releaseTime + 85 &&
                sample.Hit?.Reading.Degrees is int bearing)
            {
                double gap = sample.CapturedAt - idleAt;
                if (idleAngle is int last && gap is > 0 and <= FrameLimit)
                {
                    idlePair = true;
                    int change = (bearing - last + 540) % 360 - 180;
                    drift = Math.Abs(change) <= 1 + gap * 0.12 ? change / gap : 0;
                    if (drift != 0)
                    {
                        lastDriftAt = now;
                        corrections = 0;
                    }
                }
                else if (idleAngle != null) drift = 0;
                idleAngle = bearing;
                idleAt = sample.CapturedAt;
            }
            if (settling)
            {
                if (now < releaseTime + SettleTime || sample.CapturedAt <= releaseTime) return;
                settling = false;
            }
            if (learnTurn)
            {
                // Wait for a frame showing the effect of key-up, even when
                // delivery takes longer than the game takes to render a turn.
                if (!fresh || sample.CapturedAt < releaseTime + (verifyMovement ? SettleTime : 85)) return;
                learnTurn = false;
                if (sample.Origin == target && sample.Hit?.Reading.Degrees is int error)
                {
                    int residual = side == 0 ? -error : error;
                    int moved = initial - residual;
                    if (movingAtStart || drift != 0 || moved < 0 ||
                        (moved == 0 && double.IsFinite(lastDriftAt)))
                    {
                        // Do not use a moving target to calibrate the turn rate.
                        // Wait for a second post-release sample when needed.
                        if (idleAt == sample.CapturedAt && !idlePair)
                        {
                            learnTurn = true;
                            return;
                        }
                        if (now - lastDriftAt < 800 || movingAtStart || moved < 0)
                        {
                            verifyMovement = false;
                            CheckDirection(now);
                            return;
                        }
                    }
                    if (verifyMovement && Math.Abs(error) > settings.Tolerance && moved <= 0)
                    {
                        // A very short tap at a high assumed sensitivity may not move even
                        // one degree. Step down the assumed rate and keep trying without disabling.
                        if (moved == 0 && releaseTime - started < 80 && rates[side] > 0.06)
                        {
                            rates[side] = rates[side] > 0.18 ? 0.18 : Math.Max(0.06, rates[side] * 0.65);
                            Record($"회전 속도 하향 보정  {rates[side] * 1000:F0}°/s", now);
                        }
                        verifyMovement = false;
                        CheckDirection(now);
                        return;
                    }
                    // A short tap can end before even one moving frame arrives.
                    // Measure total rotation against actual time held, not frame latency.
                    double heldMs = releaseTime - started;
                    if (heldMs > 0 && moved >= 1)
                    {
                        double rate = moved / heldMs;
                        if (rate is >= 0.025 and <= 0.85)
                        {
                            rates[side] = Math.Clamp(rate, 0.04, 0.72);
                            if (residual < -settings.Tolerance) rates[1 - side] = rates[side];
                        }
                        else if (rate > 0.85 && residual < -settings.Tolerance)
                        {
                            rates[side] = rates[1 - side] = 0.72;
                        }
                    }
                    if (residual < -settings.Tolerance)
                    {
                        if (++corrections >= 4)
                        {
                            rates[side] = Math.Min(0.72, rates[side] * 1.15);
                            rates[1 - side] = Math.Min(0.72, rates[1 - side] * 1.15);
                            corrections = 0;
                            Record($"반복 보정 완화  {rates[side] * 1000:F0}°/s", now);
                        }
                    }
                    else corrections = 0;
                }
                verifyMovement = false;
            }
            if (held.Count == 0) { CheckDirection(now); return; }
            if (sample.Origin != target || sample.Hit?.Reading.Degrees is not int angle)
            {
                Release("화살표 놓침", now);
                return;
            }
            if (fresh) holdFrameAt = sample.CapturedAt;
            if (!Safe(now) || !fresh || sample.CapturedAt <= started) return;

            // Unwrap ±180° relative to the original direction. A wrap at the
            // back of the compass must not be mistaken for passing through zero.
            int delta = (previous - angle + 540) % 360 - 180;
            previous = angle;
            remaining -= side == 0 ? -delta : delta;
            double dt = sample.CapturedAt - started;
            bool sameSide = side == 0 ? angle < -settings.Tolerance : angle > settings.Tolerance;
            bool reverseAbort = Math.Abs(delta) > 60 ||
                (chasingAway ? (!sameSide && remaining > settings.Tolerance) || remaining > 175
                             : remaining > best + 5);
            if (reverseAbort)
            {
                Release("정렬 확인 중", now, verify: false,
                    logReason: Math.Abs(delta) > 60 ? $"방향 급변 ({delta:+0;-0}°)" : $"역방향 변화 (+{Math.Max(0, remaining - best)}°)",
                    transient: true);
                return;
            }
            if (remaining < best - 1)
            {
                best = remaining;
                lastProgress = now;
            }
            int distance = initial - remaining;
            if (firstMotion == 0 && distance == 0) lastStill = dt;
            if (distance >= 2 && firstMotion == 0)
            {
                firstMotion = dt;
                firstDistance = distance;
                // If the last static frame was late, the first moving frame
                // can already cover much of a short turn. Bound the provisional
                // input latency until two moving frames give us a velocity.
                lag = Math.Clamp(dt - distance / speed, Math.Min(80, lastStill), 80);
            }
            if (firstMotion > 0 && dt - firstMotion >= 32 && distance - firstDistance >= 3)
            {
                double measured = (distance - firstDistance) / (dt - firstMotion);
                if (measured is >= 0.04 and <= 0.72)
                {
                    speed = measured;
                    lag = Math.Clamp(firstMotion - firstDistance / speed, 0, 80);
                    if (!movingAtStart && dt - firstMotion >= 90) rates[side] = speed;
                }
            }
            if (firstMotion > 0)
                deadline = sample.CapturedAt + remaining / speed - lag;
            else if (chasingAway && remaining > settings.Tolerance)
                deadline = Math.Max(deadline, now + Math.Max(20, remaining / speed - lag));
            if (remaining <= settings.Tolerance || now >= deadline)
                Release("정렬 확인 중", now, true);
            else if (firstMotion > 0 || chasingAway) ScheduleRelease?.Invoke(deadline);
        }
    }

    bool Safe(double now)
    {
        string? reason = !keys.Focused(window, target!) ? "게임 창 대기" :
            keys.ModifiersDown ? "보조 키 입력 중" :
            keys.Down(side == 0 ? settings.Right : settings.Left) ? "수동 회전 중" :
            // Delivery time and frame age differ by the GPU/readback latency.
            now - receivedAt > FrameLimit || now - holdFrameAt > MaxHoldFrameAge ? "캡처 지연" :
            null;
        if (reason != null)
        {
            Release(reason, now);
            waitingForCapture = enabled && reason == "캡처 지연";
        }
        else if (!chasingAway && now - lastProgress >= StallLimit)
        {
            Release("정렬 확인 중", now, verify: false, logReason: "회전 무반응 재시도", transient: true);
        }
        else if (now - started >= HoldLimit)
        {
            if (initial - best >= 30) Release("정렬 확인 중", now, verify: true);
            else Release("정렬 확인 중", now, verify: false, logReason: "최대 유지 시간 도달", transient: true);
        }
        else return true;
        return false;
    }

    public void CancelIfRequested()
    {
        lock (gate)
            if (enabled && keys.CancelVersion != cancelVersion) Disable("사용자 중단", Now);
    }

    // Runs independently of frame arrival, including when capture or the UI stalls.
    public void Tick(double now)
    {
        lock (gate)
        {
            if (releaseFailed) { Release("키 해제됨", now); return; }
            if (!enabled) return;
            if (keys.CancelRequested || keys.CancelVersion != cancelVersion) { Disable("사용자 중단", now); return; }
            if (PauseForManualInput(now)) return;
            if (held.Count == 0)
            {
                if (!waitingForCapture && latest?.Hit != null && now - receivedAt > FrameLimit)
                {
                    waitingForCapture = true;
                    Record("캡처 지연", now);
                }
                return;
            }
            if (Safe(now) && now >= deadline) Release("정렬 확인 중", now, true);
        }
    }

    public void FailCritical(string summary, string detail, double now)
    {
        lock (gate) DisableCritical(summary, detail, now);
    }

    void DisableCritical(string summary, string detail, double now)
    {
        criticalStop = new(summary, detail, DateTime.Now);
        Record($"치명 오류 중단: {summary} — {detail}", now);
        bool wasEnabled = enabled;
        Disable(summary, now);
        if (!wasEnabled && !releaseFailed) message = summary;
    }

    void Disable(string reason, double now)
    {
        bool wasEnabled = enabled;
        enabled = manualWasActive = false;
        ClearTurnPrediction();
        manualStatus = null;
        if (held.Count != 0) Release(reason, now);
        else if (wasEnabled) Report(reason, now);
    }

    void Release(string reason, double now, bool verify = false, string? logReason = null, bool transient = false)
    {
        if (held.Count == 0) return;
        string combination = TurnSettings.Combination(held);
        List<string>? errors = null;
        // Keep failed keys in press order for the next watchdog or toggle retry.
        for (int i = held.Count - 1; i >= 0; i--)
        {
            var key = held[i];
            if (keys.Send(key, false)) held.RemoveAt(i);
            else (errors ??= []).Add($"{TurnSettings.Label(key)}: {keys.LastSendError ?? "해제 실패"}");
        }
        if (errors != null)
        {
            enabled = false;
            releaseFailed = true;
            manualStatus = null;
            errors.Reverse(); // Match the press order in the summary.
            string summary = $"{TurnSettings.Combination(held)} 해제 실패";
            string detail = $"미해제 키: {string.Join(", ", errors)}. 해당 키를 직접 한 번씩 눌렀다 놓아 주세요.";
            criticalStop = new(summary, detail, DateTime.Now);
            Report(summary, now);
            Record($"치명 오류: {detail}", now);
            return;
        }
        Record($"{combination} 해제  {now-started:F0}ms  {logReason ?? reason}", now);
        releaseFailed = false;
        settling = enabled;
        learnTurn = verify;
        verifyMovement = verify && firstMotion == 0;
        releaseTime = now;
        message = reason;
        messageUntil = now + (verify || transient ? SettleTime : 2600);
    }

    public void Reset()
    {
        lock (gate)
        {
            latest = null;
            messageUntil = 0;
            if (!releaseFailed) message = "";
            Disable("정렬 중단", Now);
        }
    }
}
