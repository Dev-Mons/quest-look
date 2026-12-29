using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Threading;

namespace QuestLook.Live;

interface ITurnKeys
{
    bool Focused(nint window, Target target);
    bool CancelRequested { get; }
    int CancelVersion => 0;
    bool ModifiersDown { get; }
    bool ManualInputActive { get; }
    double LastManualInputAt { get; }
    string? LastSendError => null;
    bool Down(Key key);
    bool Send(Key key, bool down);
}

sealed class GameKeys : ITurnKeys, IDisposable
{
    const uint InputTag = 0x514C4956;
    const int Injected = 0x10, KeyUp = 0x80;
    const int LeftMouse = 1, RightMouse = 2, MiddleMouse = 4, XMouse1 = 5, XMouse2 = 6;

    // Win64 INPUT contains an 8-byte header and a 32-byte union.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint Flags;
        [FieldOffset(24)] public nuint ExtraInfo;
    }

    delegate nint InputHook(int code, nint message, nint data);
    [DllImport("user32", SetLastError = true)] static extern nint SetWindowsHookExW(int id, InputHook hook, nint module, uint thread);
    [DllImport("user32")] static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32")] static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("kernel32")] static extern nint GetModuleHandleW(nint moduleName);
    [DllImport("user32")] internal static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32")] static extern nint WindowFromPoint(System.Drawing.Point point);
    [DllImport("user32")] static extern nint GetAncestor(nint window, uint flag);
    [DllImport("user32")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32", SetLastError = true)] static extern uint SendInput(uint count, ref Input input, int size);
    [DllImport("user32")] static extern uint MapVirtualKeyW(uint key, uint mapType);

    // A key-up clears only the press and stop chord from the same input source.
    sealed class KeyState
    {
        public readonly double[] DownAt = new double[256];
        public volatile int HeldStop;
        public bool Held(int vk) => Volatile.Read(ref DownAt[vk]) != 0;

        public void Release(int vk)
        {
            if (vk == HeldStop) HeldStop = 0;
            Volatile.Write(ref DownAt[vk], 0);
        }
    }

    readonly KeyState physical = new(), software = new();
    readonly InputHook keyboardHook, mouseHook;
    volatile Dispatcher? inputDispatcher;
    Thread? inputThread;
    volatile bool disposed;
    volatile bool monitoring;
    volatile string? monitorError;
    volatile string? lastSendError;
    volatile TurnSettings controls = new();
    int cancelVersion;
    public event Action? StopPressed;
    public event Action<nint, int>? AlignPressed;
    public int CancelVersion => Volatile.Read(ref cancelVersion);
    public bool CancelRequested => Held(0x1B) ||
        ((physical.HeldStop != 0 || software.HeldStop != 0) && HeldModifiers == controls.StopModifiers);
    public void SetControlKeys(TurnSettings settings) => controls = settings;

    double lastManualInputAt = double.NegativeInfinity;

    public GameKeys()
    {
        keyboardHook = KeyboardInput;
        mouseHook = MouseInput;
    }

    public bool Monitoring => monitoring;
    public string? MonitorError => monitorError;
    public string? LastSendError => lastSendError;

    public void StartMonitoring()
    {
        inputThread = new Thread(MonitorInput) { IsBackground = true, Name = "QuestLook input" };
        inputThread.SetApartmentState(ApartmentState.STA);
        inputThread.Start();
    }

    void MonitorInput()
    {
        nint keyboard = 0, mouse = 0;
        try
        {
            var dispatcher = inputDispatcher = Dispatcher.CurrentDispatcher;
            if (disposed) return;
            nint module = GetModuleHandleW(0);
            keyboard = SetWindowsHookExW(13, keyboardHook, module, 0); // WH_KEYBOARD_LL
            if (keyboard == 0) throw new System.ComponentModel.Win32Exception();
            mouse = SetWindowsHookExW(14, mouseHook, module, 0); // WH_MOUSE_LL
            if (mouse == 0) throw new System.ComponentModel.Win32Exception();
            double now = TurnController.Now;
            for (int vk = 1; vk < physical.DownAt.Length; vk++)
                if (vk is not (0x10 or 0x11 or 0x12) && Down(vk))
                    Volatile.Write(ref physical.DownAt[vk], now);
            monitorError = null;
            // Recover missed releases even while OFF, when the controller
            // does not poll manual input. Keep state changes on the hook pump.
            var recovery = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(75) };
            recovery.Tick += (_, _) => RecoverMissedReleases();
            recovery.Start();
            monitoring = true;
            Dispatcher.Run();
            recovery.Stop();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            monitorError = ex is System.ComponentModel.Win32Exception w32
                ? $"입력 후크 설치 실패 (Win32={w32.NativeErrorCode}: {w32.Message})"
                : $"입력 감시 실패 ({ex.Message})";
            Trace.TraceError($"Manual input monitor: {ex}");
        }
        finally
        {
            monitoring = false;
            if (mouse != 0) UnhookWindowsHookEx(mouse);
            if (keyboard != 0) UnhookWindowsHookEx(keyboard);
            inputDispatcher = null;
        }
    }

    // Both callbacks run on the input pump. Never resolve processes or send keys here.
    nint KeyboardInput(int code, nint message, nint data)
    {
        if (code == 0)
        {
            int vk = Marshal.ReadInt32(data); // KBDLLHOOKSTRUCT.vkCode
            int flags = Marshal.ReadInt32(data, 8);
            ProcessKeyboard(vk, flags, (nuint)Marshal.ReadIntPtr(data, 16));
        }
        return CallNextHookEx(0, code, message, data);
    }

    // Positive timestamps are manual input. Negative ones track keys for
    // shortcut matching and repeat suppression only.
    bool Held(int vk) => physical.Held(vk) || software.Held(vk);
    static readonly int[] ModifierVks = [0x10, 0x11, 0x12, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C];

    ModifierKeys HeldModifiers =>
        (Held(0x10) || Held(0xA0) || Held(0xA1) ? ModifierKeys.Shift : 0) |
        (Held(0x11) || Held(0xA2) || Held(0xA3) ? ModifierKeys.Control : 0) |
        (Held(0x12) || Held(0xA4) || Held(0xA5) ? ModifierKeys.Alt : 0) |
        (Held(0x5B) || Held(0x5C) ? ModifierKeys.Windows : 0);

    internal void ProcessKeyboard(int vk, int flags, nuint tag)
    {
        if (vk is <= 0 or >= 256 || tag == InputTag) return;
        bool injected = (flags & Injected) != 0;
        var state = injected ? software : physical;
        bool down = (flags & KeyUp) == 0;
        double previous = Volatile.Read(ref state.DownAt[vk]);
        if (!down || previous != 0)
        {
            if (previous > 0) RecordPhysical(vk, down);
            else if (!down) state.Release(vk);
            else Volatile.Write(ref state.DownAt[vk], -TurnController.Now);
            return;
        }

        var binding = controls;
        bool stopKey = vk == KeyInterop.VirtualKeyFromKey(binding.Stop);
        bool alignKey = vk == KeyInterop.VirtualKeyFromKey(binding.Align);
        // Parsec can inject shortcuts. Keep unrelated software input out of manual tracking.
        if (injected && vk != 0x1B && !stopKey && !alignKey && !ModifierVks.Contains(vk)) return;
        var modifiers = HeldModifiers;
        bool stop = vk == 0x1B || (stopKey && modifiers == binding.StopModifiers);
        bool align = alignKey && modifiers == binding.AlignModifiers;
        if (!injected && !stop && !align)
        {
            RecordPhysical(vk, true);
            return;
        }

        double stamp = -TurnController.Now;
        Volatile.Write(ref state.DownAt[vk], stamp);
        if (stop)
        {
            if (vk != 0x1B) state.HeldStop = vk;
            // The watchdog and capture thread also see taps completed between ticks.
            Interlocked.Increment(ref cancelVersion);
            StopPressed?.Invoke();
            return;
        }
        if (!align) return;
        foreach (int modifier in ModifierVks)
            if (physical.Held(modifier)) Volatile.Write(ref physical.DownAt[modifier], stamp);
        AlignPressed?.Invoke(GetForegroundWindow(), CancelVersion);
    }

    nint MouseInput(int code, nint message, nint data)
    {
        if (code == 0 && (Marshal.ReadInt32(data, 12) & 1) == 0 &&
            (nuint)Marshal.ReadIntPtr(data, 24) != InputTag) // MSLLHOOKSTRUCT
        {
            int type = (int)message;
            int button = type switch
            {
                0x0201 or 0x0202 => LeftMouse,
                0x0204 or 0x0205 => RightMouse,
                0x0207 or 0x0208 => MiddleMouse,
                0x020B or 0x020C => (Marshal.ReadInt32(data, 8) >> 16) == 1 ? XMouse1 : XMouse2,
                _ => 0,
            };
            if (button != 0) RecordPhysical(button, type is 0x0201 or 0x0204 or 0x0207 or 0x020B);
            else if (type is 0x020A or 0x020E || (type == 0x0200 && MouseHeld()))
                Volatile.Write(ref lastManualInputAt, TurnController.Now);
        }
        return CallNextHookEx(0, code, message, data);
    }

    bool MouseHeld() => physical.Held(LeftMouse) || physical.Held(RightMouse) || physical.Held(MiddleMouse) ||
        physical.Held(XMouse1) || physical.Held(XMouse2);

    void RecordPhysical(int vk, bool down)
    {
        double now = TurnController.Now;
        Volatile.Write(ref physical.DownAt[vk], down ? now : 0);
        Volatile.Write(ref lastManualInputAt, now);
    }

    public double LastManualInputAt => Volatile.Read(ref lastManualInputAt);

    public bool ManualInputActive
    {
        get
        {
            for (int vk = 1; vk < physical.DownAt.Length; vk++)
                if (Volatile.Read(ref physical.DownAt[vk]) > 0) return true;
            return false;
        }
    }

    void RecoverMissedReleases()
    {
        double now = TurnController.Now;
        RecoverMissedReleases(physical, now);
        RecoverMissedReleases(software, now);
    }

    static void RecoverMissedReleases(KeyState state, double now)
    {
        for (int vk = 1; vk < state.DownAt.Length; vk++)
        {
            double since = state.DownAt[vk];
            if (since == 0) continue;
            // Allow keyboard repeats to refresh keys whose async state was
            // cleared by a synthetic turn release.
            double grace = vk <= XMouse2 ? 75 : 1250;
            if (now - Math.Abs(since) < grace || Down(vk)) continue;
            state.Release(vk);
        }
    }

    public void Dispose()
    {
        disposed = true;
        inputDispatcher?.BeginInvokeShutdown(DispatcherPriority.Send);
        inputThread?.Join(250);
    }

    public static nint ForegroundGame() => GameWindow(GetForegroundWindow());

    public static nint CapturedGame(Target? origin) => origin == null ? 0 :
        GameWindow(origin.Manual ? GetAncestor(WindowFromPoint(new(origin.X, origin.Y)), 2) : origin.Handle);

    static nint GameWindow(nint window)
    {
        if (window == 0 || GetWindowThreadProcessId(window, out var pid) == 0) return 0;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return Target.GameNames.Contains(process.ProcessName, StringComparer.OrdinalIgnoreCase)
                && process.MainWindowHandle == window ? window : 0;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return 0;
        }
    }

    public bool Focused(nint window, Target target) =>
        window != 0 && window == GetForegroundWindow() &&
        (target.Manual ? GetAncestor(WindowFromPoint(new(target.X, target.Y)), 2) : target.Handle) == window;

    internal static bool Down(int vk) => GetAsyncKeyState(vk) < 0;
    public bool ModifiersDown => HeldModifiers != ModifierKeys.None ||
        Down(0x10) || Down(0x11) || Down(0x12) || Down(0x5B) || Down(0x5C);
    public bool Down(Key key) => Down(KeyInterop.VirtualKeyFromKey(key));

    public bool Send(Key key, bool down)
    {
        // Some layouts map the navigation cluster to unprefixed keypad scans.
        // Keep the extended flag explicit so Right cannot become NumPad6.
        uint code = MapVirtualKeyW((uint)KeyInterop.VirtualKeyFromKey(key), 4);
        if (code == 0)
        {
            lastSendError = $"키 스캔코드 변환 실패 ({TurnSettings.Label(key)}/{key})";
            return false;
        }
        bool extended = key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home
            or Key.End or Key.PageUp or Key.PageDown or Key.Insert or Key.Delete or Key.Divide;
        var input = new Input {
            Type = 1, Scan = (ushort)(code & 0xff),
            Flags = 0x08u | (down ? 0u : 0x02u) | (extended ? 1u : 0u),
            ExtraInfo = InputTag
        };
        if (SendInput(1, ref input, Marshal.SizeOf<Input>()) == 1)
        {
            lastSendError = null;
            return true;
        }
        int err = Marshal.GetLastWin32Error();
        string hint = err == 5
            ? "권한 부족 (WoW가 관리자 권한으로 실행 중일 수 있음)"
            : new System.ComponentModel.Win32Exception(err).Message;
        lastSendError = $"SendInput 실패 ({TurnSettings.Label(key)} {(down ? "누름" : "해제")}, Win32={err}: {hint})";
        return false;
    }
}
