using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace QuestLook.Live;

// One-shot high-resolution wakeups for short turns. The independent watchdog
// still checks every hold and remains the fallback on unsupported systems.
sealed class ReleaseTimer : WaitHandle
{
    [DllImport("kernel32", EntryPoint = "CreateWaitableTimerExW")]
    static extern SafeWaitHandle Create(nint attributes, nint name, uint flags, uint access);
    [DllImport("kernel32", EntryPoint = "SetWaitableTimer")]
    static extern bool Arm(SafeWaitHandle timer, ref long due, int period, nint callback, nint state, bool resume);

    readonly RegisteredWaitHandle? subscription;

    public ReleaseTimer(TurnController turn)
    {
        SafeWaitHandle = Create(0, 0, 2, 0x00100002); // HIGH_RESOLUTION, SYNCHRONIZE | TIMER_MODIFY_STATE
        if (SafeWaitHandle.IsInvalid) return;
        subscription = ThreadPool.RegisterWaitForSingleObject(this, (_, _) =>
            turn.Tick(TurnController.Now), null, Timeout.Infinite, false);
        turn.ScheduleRelease = Schedule;
    }

    void Schedule(double deadline)
    {
        long due = -(long)Math.Max(1, Math.Ceiling((deadline - TurnController.Now) * 10000));
        Arm(SafeWaitHandle, ref due, 0, 0, 0, false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) subscription?.Unregister(null);
        base.Dispose(disposing);
    }
}
