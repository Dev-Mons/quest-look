using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Threading;

namespace QuestLook.Live;

interface ITurnKeys
{
    bool Focused(nint window, Target target);
    bool CancelRequested { get; }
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

    readonly double[] physicalDownAt = new double[256];
    readonly InputHook keyboardHook, mouseHook;
    volatile Dispatcher? inputDispatcher;
    Thread? inputThread;
    volatile bool disposed;
    volatile bool monitoring;
    volatile string? monitorError;
    volatile string? lastSendError;
    volatile int alignKey = KeyInterop.VirtualKeyFromKey(Key.F8);
    volatile int stopKey = KeyInterop.VirtualKeyFromKey(Key.F12);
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
            for (int vk = 1; vk < physicalDownAt.Length; vk++)
                if (vk != alignKey && vk != stopKey && Down(vk))
                    Volatile.Write(ref physicalDownAt[vk], now);
            monitorError = null;
            monitoring = true;
            Dispatcher.Run();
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

    // Both callbacks run on the input pump. Leave foreground checks and
    // GetAsyncKeyState reconciliation to the consumer.
    nint KeyboardInput(int code, nint message, nint data)
    {
        if (code == 0)
        {
            int vk = Marshal.ReadInt32(data); // KBDLLHOOKSTRUCT.vkCode
            int flags = Marshal.ReadInt32(data, 8);
            if ((uint)vk < 256 && vk != alignKey && vk != stopKey &&
                (flags & 0x10) == 0 && (nuint)Marshal.ReadIntPtr(data, 16) != InputTag)
                RecordPhysical(vk, (flags & 0x80) == 0);
        }
        return CallNextHookEx(0, code, message, data);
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

    bool MouseHeld() => Volatile.Read(ref physicalDownAt[LeftMouse]) != 0 ||
        Volatile.Read(ref physicalDownAt[RightMouse]) != 0 || Volatile.Read(ref physicalDownAt[MiddleMouse]) != 0 ||
        Volatile.Read(ref physicalDownAt[XMouse1]) != 0 || Volatile.Read(ref physicalDownAt[XMouse2]) != 0;

    void RecordPhysical(int vk, bool down)
    {
        double now = TurnController.Now;
        Volatile.Write(ref physicalDownAt[vk], down ? now : 0);
        Volatile.Write(ref lastManualInputAt, now);
    }

    public double LastManualInputAt => Volatile.Read(ref lastManualInputAt);

    public bool ManualInputActive
    {
        get
        {
            double now = TurnController.Now;
            bool active = false;
            for (int vk = 1; vk < physicalDownAt.Length; vk++)
            {
                double since = Volatile.Read(ref physicalDownAt[vk]);
                if (since == 0 || vk == alignKey || vk == stopKey) continue;
                // Recover missed ups, for example across a secure desktop switch.
                // Give physical keyboard repeat time to refresh a key whose
                // async state was cleared by a synthetic turn release.
                double grace = vk <= XMouse2 ? 75 : 1250;
                if (now - since < grace || Down(vk)) active = true;
                else if (Interlocked.CompareExchange(ref physicalDownAt[vk], 0, since) != since)
                    active |= Volatile.Read(ref physicalDownAt[vk]) != 0;
            }
            return active;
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
    public void SetControlKeys(Key align, Key stop)
    {
        alignKey = KeyInterop.VirtualKeyFromKey(align);
        stopKey = KeyInterop.VirtualKeyFromKey(stop);
        Volatile.Write(ref physicalDownAt[alignKey], 0);
        Volatile.Write(ref physicalDownAt[stopKey], 0);
    }
    public bool CancelRequested => Down(stopKey);
    public bool ModifiersDown => Down(0x10) || Down(0x11) || Down(0x12)
        || Down(0x5B) || Down(0x5C);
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

// Reserve the alignment key only in game. MOD_NOREPEAT ignores keyboard repeat.
sealed class GameHotkey : IDisposable
{
    const int Id = 0x514C;
    [DllImport("user32", SetLastError = true)] static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32")] static extern bool UnregisterHotKey(nint window, int id);
    readonly HwndSource source;
    readonly Action<nint> trigger;
    bool registered;
    nint window;
    nint lastForeground;
    double retryAt;
    bool wasAligning, refreshAfterRelease;
    uint virtualKey = (uint)KeyInterop.VirtualKeyFromKey(Key.F8);
    public bool Conflict { get; private set; }
    public bool InGame => window != 0;

    public GameHotkey(HwndSource source, Action<nint> trigger)
    {
        this.source = source;
        this.trigger = trigger;
        source.AddHook(Receive);
    }

    public void SetKey(Key key)
    {
        Update(false);
        virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);
    }

    public bool Available(Key key)
    {
        // Settings are edited with the normal registration suspended.
        if (!RegisterHotKey(source.Handle, Id + 1, 0x4000, (uint)KeyInterop.VirtualKeyFromKey(key)))
            return false;
        UnregisterHotKey(source.Handle, Id + 1);
        return true;
    }

    public void Update(bool enabled, bool aligning = false)
    {
        // Re-arm once after OFF, even when the foreground HWND hasn't changed.
        // Don't register again while the toggle key is still physically down.
        if (wasAligning && !aligning) refreshAfterRelease = true;
        wasAligning = aligning;
        if (refreshAfterRelease && (!enabled || !GameKeys.Down((int)virtualKey)))
        {
            refreshAfterRelease = false;
            if (registered) UnregisterHotKey(source.Handle, Id);
            registered = false;
            lastForeground = window = 0;
            Conflict = false;
        }
        var foreground = enabled ? GameKeys.GetForegroundWindow() : 0;
        double now = TurnController.Now;
        if (foreground == lastForeground && (foreground == 0 || registered || now < retryAt)) return;
        lastForeground = foreground;
        retryAt = now + 250;
        var next = foreground == 0 ? 0 : GameKeys.ForegroundGame();
        if (next == window && (registered || next == 0)) return;
        if (registered) UnregisterHotKey(source.Handle, Id);
        window = next;
        registered = window != 0 && RegisterHotKey(source.Handle, Id, 0x4000, virtualKey);
        Conflict = window != 0 && !registered;
    }

    nint Receive(nint hwnd, int message, nint id, nint data, ref bool handled)
    {
        if (message == 0x0312 && id == Id && registered && ((long)data >> 16 & 0xFFFF) == virtualKey)
        {
            handled = true;
            if (window == GameKeys.ForegroundGame()) trigger(window);
        }
        return 0;
    }

    public void Dispose()
    {
        Update(false);
        source.RemoveHook(Receive);
    }
}
