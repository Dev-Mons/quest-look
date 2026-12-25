using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCvSharp;

namespace QuestLook.Live;

record Target(nint Handle, string Name, int X = 0, int Y = 0)
{
    public bool Manual => Handle == 0;
    internal static readonly string[] GameNames = ["Wow", "WowClassic", "WowT", "WowB", "WowClassicT", "WowClassicB"];

    public static Target? Game()
    {
        foreach (string name in GameNames)
        {
            var processes = Process.GetProcessesByName(name);
            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        if (process.MainWindowHandle is var hwnd && hwnd != 0)
                            return new(hwnd, "World of Warcraft");
                    }
                    catch (InvalidOperationException) { } // Window closed during enumeration.
                }
            }
            finally
            {
                foreach (var process in processes) process.Dispose();
            }
        }
        return null;
    }
}

record Sample(string Status, string Source, Detection? Hit = null, BitmapSource? Preview = null,
              int Fps = 0, double Milliseconds = 0, Target? Origin = null, double CapturedAt = 0);

static class Capture
{
    [DllImport("WindowCapture")] static extern nint OpenWindowCapture(nint hwnd, int width, int height);
    [DllImport("WindowCapture")] static extern int ReadTimedFrame(nint c, nint dest, int stride, double u, double v, out long stamp);
    [DllImport("WindowCapture")] static extern void CloseWindowCapture(nint c);
    [DllImport("user32")] static extern bool IsWindow(nint hwnd);
    [DllImport("user32")] static extern bool IsIconic(nint hwnd);
    [DllImport("user32")] internal static extern bool GetCursorPos(out System.Drawing.Point point);
    [DllImport("user32")] internal static extern int GetSystemMetrics(int index);
    [DllImport("user32")] static extern nint GetDC(nint hwnd);
    [DllImport("user32")] static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] static extern nint CreateCompatibleBitmap(nint dc, int w, int h);
    [DllImport("gdi32")] static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32")] static extern bool DeleteObject(nint obj);
    [DllImport("gdi32")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] static extern bool BitBlt(nint dc, int x, int y, int w, int h, nint source, int sx, int sy, int op);
    [DllImport("gdi32")] static extern int GetDIBits(nint dc, nint bitmap, int first, int lines, nint buffer, ref Header info, int usage);
    [StructLayout(LayoutKind.Sequential)]
    struct Header
    {
        public int Size, Width, Height;
        public short Planes, Bits;
        public int Compression, Bytes, Xppm, Yppm, Used, Important;
    }

    static bool Desktop(Mat dest, Target point)
    {
        int w = dest.Width, h = dest.Height;
        var dc = GetDC(0);
        if (dc == 0) return false;
        var memory = CreateCompatibleDC(dc);
        var bitmap = CreateCompatibleBitmap(dc, w, h);
        try
        {
            if (memory == 0 || bitmap == 0) return false;
            var previous = SelectObject(memory, bitmap);
            bool ok = BitBlt(memory, 0, 0, w, h, dc, point.X - w/2, point.Y - h/2, 0x00CC0020);
            SelectObject(memory, previous);
            var info = new Header {Size = 40, Width = w, Height = -h, Planes = 1, Bits = 32};
            return ok && GetDIBits(memory, bitmap, 0, h, dest.Data, ref info, 0) == h;
        }
        finally
        {
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(0, dc);
        }
    }

    static BitmapSource? Preview(Mat frame, Detection? hit)
    {
        int width = frame.Width, height = frame.Height;
        if (width <= 0 || height <= 0 || frame.Type() != MatType.CV_8UC4) return null;
        Rect rect = new(0, 0, width, height);
        if (hit?.Bounds is Rect b && b.Width > 0 && b.Height > 0 &&
            b.X >= 0 && b.Y >= 0 && b.Width <= width - b.X && b.Height <= height - b.Y)
        {
            int h = Math.Min(height, Math.Max(b.Height, b.Width) * 2);
            int w = Math.Min(width, h * 2);
            rect = new(Math.Clamp(b.X + (b.Width - w) / 2, 0, width - w),
                       Math.Clamp(b.Y + (b.Height - h) / 2, 0, height - h), w, h);
        }
        using var crop = new Mat(frame, rect);
        using var copy = crop.Clone();
        var result = BitmapSource.Create(rect.Width, rect.Height, 96, 96, PixelFormats.Bgr32,
            null, copy.Data, rect.Width * rect.Height * 4, rect.Width * 4);
        result.Freeze();
        return result;
    }

    internal static double FrameTime(long stamp, double readAt)
    {
        double reported = stamp / 10000d;
        return stamp <= 0 || Math.Abs(readAt - reported) > 500 ? readAt : Math.Min(readAt, reported);
    }

    static bool Recoverable(Exception ex) => ex is not
        (OutOfMemoryException or StackOverflowException or AccessViolationException);

    // This worker owns the capture resources for their entire lifetime. Only
    // immutable snapshots pass to the UI. Old frames never queue on the dispatcher.
    public static void Run(Target? selected, Action<Sample> emit, CancellationToken token)
    {
        Tracker? tracker = null;
        while (!token.IsCancellationRequested)
        {
            var name = selected?.Name ?? "WoW 자동 감지";
            int retryDelay = 250;
            nint capture = 0;
            try
            {
                Target? target = selected ?? Target.Game();
                if (target == null)
                {
                    emit(new("게임 실행 대기", name));
                    token.WaitHandle.WaitOne(1000);
                    continue;
                }
                name = target.Name;
                tracker ??= new Tracker();
                using var frame = new Mat(target.Manual ? 144 : 256, target.Manual ? 192 : 448, MatType.CV_8UC4);
                if (!target.Manual)
                {
                    capture = OpenWindowCapture(target.Handle, frame.Width, frame.Height);
                    if (capture == 0) throw new InvalidOperationException("창 캡처 불가");
                }
                var last = Stopwatch.StartNew();
                var counter = Stopwatch.StartNew();
                int processed = 0, fps = 0;
                long cycleStart = Stopwatch.GetTimestamp();
                while (!token.IsCancellationRequested)
                {
                    long start = Stopwatch.GetTimestamp();
                    if (!target.Manual && !IsWindow(target.Handle))
                        throw new InvalidOperationException("게임 창 닫힘");
                    if (!target.Manual && IsIconic(target.Handle))
                    {
                        emit(new("게임 최소화됨", name));
                        token.WaitHandle.WaitOne(300);
                        continue;
                    }
                    long stamp = 0;
                    int result = target.Manual ? (Desktop(frame, target) ? 1 : -1) :
                        ReadTimedFrame(capture, frame.Data, (int)frame.Step(), 980d/1920, 182d/1008, out stamp);
                    double readAt = TurnController.Now;
                    if (token.IsCancellationRequested) break;
                    if (result < 0) throw new InvalidOperationException("캡처 중단");
                    if (result == 0)
                    {
                        if (last.ElapsedMilliseconds > 800)
                        {
                            emit(new("프레임 대기", name));
                            if (last.ElapsedMilliseconds > 4000) break;
                            token.WaitHandle.WaitOne(50);
                        }
                        else token.WaitHandle.WaitOne(4);
                        continue;
                    }
                    last.Restart();
                    var hit = tracker.Find(frame);
                    double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    processed++;
                    if (counter.ElapsedMilliseconds >= 1000)
                    {
                        fps = (int)Math.Round(processed / counter.Elapsed.TotalSeconds);
                        counter.Restart();
                        processed = 0;
                    }
                    double capturedAt = FrameTime(stamp, readAt);
                    emit(new(hit == null ? "화살표 탐색 중" : "인식 중", name, hit, Preview(frame, hit),
                        fps, ms, target, capturedAt));
                    // GPU polling already consumed part (or all) of this frame period.
                    int remaining = 16 - (int)Stopwatch.GetElapsedTime(cycleStart).TotalMilliseconds;
                    if (remaining > 0) token.WaitHandle.WaitOne(remaining);
                    cycleStart = Stopwatch.GetTimestamp();
                }
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                if (token.IsCancellationRequested) break;
                Trace.TraceError($"Capture ({name}): {ex}");
                var unavailable = ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException;
                try { emit(new(unavailable ? "캡처 불가" : "캡처 오류", name)); }
                catch (Exception reportingError) when (Recoverable(reportingError))
                {
                    Trace.TraceError($"Reporting capture failure: {reportingError}");
                }
                retryDelay = 1000;
            }
            finally
            {
                if (capture != 0)
                {
                    try { CloseWindowCapture(capture); }
                    catch (Exception ex) when (Recoverable(ex)) { Trace.TraceError($"Closing capture: {ex}"); }
                }
            }
            if (!token.IsCancellationRequested) token.WaitHandle.WaitOne(retryDelay);
        }
    }
}
