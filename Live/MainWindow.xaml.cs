using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace QuestLook.Live;

public partial class MainWindow : Window
{
    [STAThread]
    public static void Main() => new Application().Run(new MainWindow());

    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(32) };
    readonly GameKeys keys = new();
    readonly TurnController turn;
    nint lastForeground;
    bool inGame;

    bool GameActive()
    {
        nint foreground = GameKeys.GetForegroundWindow();
        if (foreground != lastForeground)
        {
            lastForeground = foreground;
            inGame = foreground != 0 && GameKeys.ForegroundGame() == foreground;
        }
        return inGame;
    }

    System.Threading.Timer? watchdog;
    ReleaseTimer? releaseTimer;
    Target? selected;
    Target? displayedOrigin;
    CaptureRun? capture;
    bool paused;
    string compactStatus = "";
    string intervalLabel = "";
    string captureHint = "";
    string? lastCriticalText;

    sealed class CaptureRun
    {
        public readonly CancellationTokenSource Cancellation = new();
        public Task Job = null!;
        public Sample? Latest;
    }

    public MainWindow() : this(TurnSettings.FilePath) { }

    internal MainWindow(string settingsPath)
    {
        this.settingsPath = settingsPath;
        turn = new(keys);
        InitializeComponent();
        Range.Maximum = TurnSettings.Max;
        Range.Minimum = TurnSettings.Min;
        ApplySettings(TurnSettings.Load(settingsPath));
        PreviewKeyDown += ReadShortcut;
        AlignButton.LostKeyboardFocus += EndListening;
        StopButton.LostKeyboardFocus += EndListening;
        LeftButton.LostKeyboardFocus += EndListening;
        RightButton.LostKeyboardFocus += EndListening;
        AddLeft.LostKeyboardFocus += EndListening;
        AddRight.LostKeyboardFocus += EndListening;
        Interval.TextChanged += (_, _) => ValidateDraft();
        ManualDelay.TextChanged += (_, _) => ValidateDraft();
        var work = SystemParameters.WorkArea;
        SettingsPage.MaxHeight = Math.Max(100, work.Height - 92);
        Left = work.Right - Width - 20;
        Top = work.Top + 20;
        timer.Tick += (_, _) =>
        {
            if (capture is { } run)
            {
                if (run.Job.IsFaulted)
                {
                    var fault = run.Job.Exception?.GetBaseException();
                    string detail = fault != null
                        ? $"{fault.GetType().Name}: {fault.Message}"
                        : "캡처 작업이 예기치 않게 종료되었습니다.";
                    Stop();
                    turn.FailCritical("캡처 치명 오류", detail, TurnController.Now);
                    paused = true;
                    Pause.Content = "인식 다시 시작";
                    Present(new("캡처 오류", SourceName.Text));
                }
                else if (Interlocked.Exchange(ref run.Latest, null) is Sample s) Present(s);
            }
            bool enabled = turn.Enabled;
            bool available = capture != null && !editing && keys.Monitoring;
            ToggleState.IsEnabled = available;
            var critical = turn.CriticalStopReason;
            string? monitorError = !keys.Monitoring ? keys.MonitorError : null;
            string action = !keys.Monitoring ? "수동 입력 감지 불가" :
                enabled && !GameActive() ? "게임 창 대기" : turn.Status;
            string state = action.EndsWith(" 누르는 중") ? action[..^" 누르는 중".Length] :
                action == "정렬 확인 중" ? "정렬 중" :
                action.Length > 0 ? action : paused ? "인식 정지" :
                !enabled ? "정렬 꺼짐" : displayedOrigin == null ? "화면 대기" :
                Direction.Text == "정면" ? "정면 유지" : intervalLabel;
            TurnStatus.Text = state;
            TurnStatus.ToolTip = critical != null ? $"{critical.Summary}: {critical.Detail}" :
                action.Length > 0 ? action : intervalLabel;
            Hint.Text = state switch
            {
                "캡처 지연" => "회전을 멈췄습니다. 새 화면이 도착하면 자동으로 재개합니다.",
                "게임 창 대기" => "캡처 중인 WoW 창을 활성화하세요.",
                "정렬 중단" => "OFF 버튼이나 게임 내 정렬 단축키로 다시 켤 수 있습니다.",
                "사용자 중단" => "Esc 또는 긴급 중단 키로 꺼졌습니다. OFF 버튼이나 정렬 단축키로 다시 켤 수 있습니다.",
                "정면 유지" => "화살표가 허용 각도 안에 있습니다. 길이 막히면 직접 이동하세요.",
                "키 입력 실패" or "캡처 치명 오류" or "내부 처리 오류" or "감시 처리 오류" =>
                    "위 오류 사유를 확인하고 해결한 뒤 OFF 버튼으로 다시 켜세요.",
                _ when state.EndsWith("해제 실패") =>
                    "해당 회전 키를 직접 한 번 눌렀다 놓은 뒤 위 오류 사유를 확인하세요.",
                _ => captureHint
            };
            if (critical != null)
            {
                string nextText = $"[{critical.OccurredAt:yyyy-MM-dd HH:mm:ss}] {critical.Summary}: {critical.Detail}";
                if (lastCriticalText != nextText) CopyCriticalButton.Content = "복사";
                CriticalBanner.Visibility = Visibility.Visible;
                CriticalTitle.Text = $"오류로 중단됨 · {critical.Summary} ({critical.OccurredAt:HH:mm:ss})";
                CriticalDetail.Text = critical.Detail;
                lastCriticalText = nextText;
            }
            else if (monitorError != null)
            {
                string nextText = $"수동 입력 감지 불가: {monitorError}";
                if (lastCriticalText != nextText) CopyCriticalButton.Content = "복사";
                CriticalBanner.Visibility = Visibility.Visible;
                CriticalTitle.Text = "수동 입력 감지 불가";
                CriticalDetail.Text = monitorError;
                lastCriticalText = nextText;
            }
            else
            {
                CriticalBanner.Visibility = Visibility.Collapsed;
                lastCriticalText = null;
            }
            TurnStatus.Foreground = (Brush)FindResource(critical != null && !enabled ? "Critical" : enabled ? "Mint" : "Soft");
            if (critical != null && !enabled)
            {
                SmallText.Text = $"OFF · 오류: {critical.Summary}";
                SmallText.Foreground = (Brush)FindResource("Critical");
                Compact.ToolTip = $"{critical.Summary} ({critical.OccurredAt:HH:mm:ss})\n{critical.Detail}";
            }
            else
            {
                SmallText.Text = (enabled ? "ON · " : "OFF · ") + (action.Length > 0 ? state : compactStatus);
                SmallText.Foreground = (Brush)FindResource("Soft");
                Compact.ToolTip = action.Length > 0 ? action : null;
            }
            ToggleState.Content = enabled ? "ON" : "OFF";
            ToggleState.Foreground = (Brush)FindResource(enabled ? "Mint" : "Soft");
        };
        SourceInitialized += (_, _) =>
        {
            keys.AlignPressed += (foreground, version) => Dispatcher.BeginInvoke(() =>
            {
                if (foreground != 0 && capture != null && !editing && keys.Monitoring &&
                    GameKeys.ForegroundGame() == foreground)
                    turn.Toggle(foreground, TurnController.Now, version);
            });
            keys.StopPressed += () => ThreadPool.QueueUserWorkItem(_ => turn.CancelIfRequested());
            keys.StartMonitoring();
            releaseTimer = new(turn);
            watchdog = new System.Threading.Timer(_ => WatchdogTick());
            watchdog.Change(5, Timeout.Infinite);
            AppDomain.CurrentDomain.ProcessExit += EmergencyRelease;
            AppDomain.CurrentDomain.UnhandledException += EmergencyRelease;
        };
        CurrentVersion.Text = $"현재 버전 {AutoUpdater.Current}";
        Loaded += async (_, _) =>
        {
            timer.Start();
            Start();
            if (settings.CheckUpdatesOnStartup && !startupChecked)
            {
                startupChecked = true;
                await CheckForUpdates(true);
            }
        };
        Closing += (_, e) =>
        {
            // Keep the dispatcher alive until the download streams and temp folder are closed.
            if (installing)
            {
                e.Cancel = true;
                closeAfterCleanup = true;
                IsEnabled = false;
                timer.Stop();
                Stop();
                updateLifetime.Cancel();
                return;
            }
            updateLifetime.Cancel();
            timer.Stop();
            Stop();
            releaseTimer?.Dispose();
            Interlocked.Exchange(ref watchdog, null)?.Dispose();
            turn.Reset(); // Retry any failed releases after stopping the watchdog.
            keys.Dispose();
            AppDomain.CurrentDomain.ProcessExit -= EmergencyRelease;
            AppDomain.CurrentDomain.UnhandledException -= EmergencyRelease;
        };
    }

    readonly CancellationTokenSource updateLifetime = new();
    bool startupChecked, installing, closeAfterCleanup;
    AppRelease? pendingRelease;

    void UpdateBusy(bool busy)
    {
        CheckButton.IsEnabled = BannerInstall.IsEnabled = SettingsInstall.IsEnabled = !busy;
    }

    internal void ShowRelease(AppRelease? release)
    {
        pendingRelease = release != null && release.Version > AutoUpdater.Current ? release : null;
        UpdateStatus.Text = release == null ? "게시된 안정 릴리스가 없습니다." :
            pendingRelease == null ? "최신 버전입니다." : $"새 버전 {release.Version}을 사용할 수 있습니다.";
        SettingsInstall.Visibility = UpdateBanner.Visibility =
            pendingRelease == null ? Visibility.Collapsed : Visibility.Visible;
        if (pendingRelease != null)
            UpdateTitle.Text = $"업데이트 가능 · {AutoUpdater.Current} → {pendingRelease.Version}";
    }

    internal async Task CheckForUpdates(bool automatic, System.Net.Http.HttpClient? client = null)
    {
        UpdateBusy(true);
        UpdateStatus.Text = "업데이트 확인 중…";
        try
        {
            var release = await AutoUpdater.CheckAsync(updateLifetime.Token, client);
            if (!updateLifetime.IsCancellationRequested) ShowRelease(release);
        }
        catch (OperationCanceledException) when (!updateLifetime.IsCancellationRequested)
        {
            UpdateStatus.Text = automatic ? "" : "업데이트 확인 시간이 초과되었습니다. 잠시 후 다시 시도하세요.";
        }
        catch (Exception ex)
        {
            UpdateStatus.Text = automatic ? "" : $"업데이트 확인 실패. 네트워크와 GitHub 요청 제한을 확인하세요. {ex.Message}";
        }
        finally { UpdateBusy(false); }
    }

    async void ManualCheck(object sender, RoutedEventArgs e) => await CheckForUpdates(false);

    void DismissUpdate(object sender, RoutedEventArgs e)
    {
        if (!installing) UpdateBanner.Visibility = Visibility.Collapsed;
    }

    void SetInstalling(bool value)
    {
        installing = value;
        DismissUpdateButton.IsEnabled = LogButton.IsEnabled = ChoosePointButton.IsEnabled = !value;
        UpdateBusy(value);
    }

    async void InstallUpdate(object sender, RoutedEventArgs e) =>
        await InstallAsync((release, temp, token) => AutoUpdater.PrepareAsync(release, temp, token));

    internal async Task InstallAsync(Func<AppRelease, string, CancellationToken, Task<string>> prepare)
    {
        if (installing || pendingRelease is not { } release) return;
        SetInstalling(true);
        UpdateTitle.Text = UpdateStatus.Text = "업데이트 다운로드 및 검증 중…";
        string? temp = null;
        bool resumeCapture = false;
        try
        {
            string install = AppContext.BaseDirectory;
            AutoUpdater.CheckInstallFolder(install);
            temp = System.IO.Directory.CreateTempSubdirectory("QuestLook-").FullName;
            var token = updateLifetime.Token;
            var stage = await Task.Run(() => prepare(release, temp, token), token);
            token.ThrowIfCancellationRequested();
            resumeCapture = capture != null;
            Stop(); // Cancels capture, calls turn.Reset().
            if (turn.Status.EndsWith("해제 실패"))
                throw new InvalidOperationException("회전 키 해제에 실패했습니다. 키를 직접 눌렀다 놓아 주세요.");
            using var helper = AutoUpdater.Launch(temp, stage, install, Environment.ProcessId);
            temp = null; // The helper owns cleanup after this point.
            installing = false;
            if (Application.Current is { } app) app.Shutdown();
            else Close();
        }
        catch (Exception ex)
        {
            if (updateLifetime.IsCancellationRequested) return;
            if (resumeCapture) Start();
            string error = ex is UnauthorizedAccessException ? "설치 폴더에 쓰기 권한이 없습니다." :
                ex is OperationCanceledException ? "다운로드 시간이 초과되었습니다." : ex.Message;
            UpdateTitle.Text = UpdateStatus.Text = $"업데이트 실패 · {error}";
            UpdateBanner.Visibility = Visibility.Visible;
        }
        finally
        {
            SetInstalling(false);
            if (temp != null)
            {
                try { System.IO.Directory.Delete(temp, true); }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Trace.TraceWarning($"업데이트 임시 폴더 정리 실패: {ex.Message}");
                }
            }
            if (closeAfterCleanup && !Dispatcher.HasShutdownStarted)
                _ = Dispatcher.InvokeAsync(Close);
        }
    }

    void EmergencyRelease(object? sender, EventArgs e)
    {
        turn.Reset();
        turn.Tick(TurnController.Now);
    }

    void WatchdogTick()
    {
        try { turn.Tick(TurnController.Now); }
        catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
        {
            System.Diagnostics.Trace.TraceError($"Watchdog tick error: {ex}");
            turn.FailCritical("감시 처리 오류", $"Tick 예외 ({ex.GetType().Name}): {ex.Message}", TurnController.Now);
        }
        finally
        {
            // Rearm only after the current tick has finished.
            try { Volatile.Read(ref watchdog)?.Change(5, Timeout.Infinite); }
            catch (ObjectDisposedException) { } // Window closed during this tick.
        }
    }

    void Start()
    {
        paused = false;
        Pause.Content = "인식 일시 정지";
        Auto.Foreground = (Brush)FindResource(selected == null ? "Mint" : "Soft");
        var source = selected;
        var run = new CaptureRun();
        var token = run.Cancellation.Token;
        Present(new("연결 중", source?.Name ?? "WoW 자동 감지"));
        run.Job = Task.Factory.StartNew(() =>
        {
            Capture.Run(source, s =>
            {
                try { turn.Observe(s, TurnController.Now, token); }
                catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
                {
                    System.Diagnostics.Trace.TraceError($"Turn observe error: {ex}");
                    turn.FailCritical("내부 처리 오류", $"Observe 예외 ({ex.GetType().Name}): {ex.Message}", TurnController.Now);
                }
                Interlocked.Exchange(ref run.Latest, s);
            }, token);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        capture = run;
    }

    void Stop()
    {
        var run = capture;
        capture = null;
        run?.Cancellation.Cancel();
        turn.Reset();
        if (run == null) return;
        // A driver call may still be winding down. Keep its token alive and
        // let the capture thread close its own resources.
        _ = run.Job.ContinueWith(completed =>
        {
            if (completed.Exception is { } error) System.Diagnostics.Trace.TraceError($"Capture worker: {error}");
            run.Cancellation.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    internal void Present(Sample s)
    {
        displayedOrigin = s.Origin;
        var r = s.Hit?.Reading;
        Status.Text = s.Status;
        Dot.Fill = (Brush)FindResource(r.HasValue ? "Mint" : "Soft");
        SourceName.Text = s.Source;
        Raw.Source = s.Preview;
        Rate.Text = s.Fps > 0 ? $"{s.Fps} FPS" : "— FPS";
        Score.Text = r is Reading value ? $"{value.Match * 100:F1}%" : "—";
        Delay.Text = s.Milliseconds > 0 ? $"{s.Milliseconds:F1} ms" : "—";
        SmallAngle.Text = Angle.Text = r?.Degrees is int a ? $"{a:+0;-0;0}°" : "—";
        var direction = r?.DirectionFor(settings.Tolerance);
        Direction.Text = direction ?? (paused ? "정지" : "대기");
        SmallText.Text = compactStatus = direction ?? s.Status;
        Compass.Set(r?.Degrees);
        SmallDial.Set(r?.Degrees);
        captureHint = s.Status switch
        {
            "게임 실행 대기" => "WoW가 실행되면 자동으로 연결합니다. 다른 화면은 화살표 위치를 직접 지정하세요.",
            "게임 최소화됨" => "게임 창을 복원하면 인식이 다시 시작됩니다.",
            "일시 정지" => "화면 캡처가 중지되었습니다.",
            "캡처 불가" or "프레임 대기" => "자동으로 다시 연결합니다. 계속되면 테두리 없는 창 모드나 화면 위치 지정을 이용하세요.",
            "캡처 오류" when paused => "인식 다시 시작을 눌러 다시 연결하세요.",
            "캡처 오류" => "캡처 오류가 발생했습니다. 자동으로 다시 연결합니다.",
            _ when selected?.Manual == true => "지정한 화면 위치를 읽고 있습니다. 화살표가 가려지거나 이동하면 다시 지정하세요.",
            "화살표 탐색 중" => "상단 중앙에서 금색 화살표를 찾고 있습니다. 보이지 않으면 위치를 직접 지정하세요.",
            _ => "12시 방향이 정면입니다. 왼쪽은 −, 오른쪽은 +입니다."
        };
    }

    void SaveLog(object sender, RoutedEventArgs e)
    {
        if (installing) return;
        var entries = turn.History();
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"QuestLook-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
            Filter = "텍스트 파일|*.txt"
        };
        if (dialog.ShowDialog(this) != true) return;
        try { System.IO.File.WriteAllLines(dialog.FileName, entries); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "기록을 저장할 수 없습니다. 저장 위치를 확인하세요.", "Quest Look");
        }
    }

    void ToggleAlignment(object sender, RoutedEventArgs e)
    {
        if (editing || capture == null || !keys.Monitoring) return;
        // Binding to the displayed game does not bypass the foreground input check.
        turn.Toggle(GameKeys.CapturedGame(displayedOrigin), TurnController.Now);
    }

    void DismissCritical(object sender, RoutedEventArgs e) => turn.ClearCriticalStop();

    void CopyCritical(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(lastCriticalText)) return;
        try
        {
            Clipboard.SetText(lastCriticalText);
            CopyCriticalButton.Content = "복사됨";
        }
        catch (ExternalException) { }
    }

    void TogglePause(object sender, RoutedEventArgs e)
    {
        if (paused) { Start(); return; }
        Stop();
        paused = true;
        Pause.Content = "인식 다시 시작";
        Present(new("일시 정지", SourceName.Text));
    }

    void ChooseAuto(object sender, RoutedEventArgs e)
    {
        Stop();
        selected = null;
        Start();
    }

    void ChoosePoint(object sender, RoutedEventArgs e)
    {
        if (installing) return;
        bool wasPaused = paused;
        Stop();
        Hide();
        var picker = new PointPicker();
        bool picked = picker.ShowDialog() == true;
        if (picked)
        {
            var p = picker.Point;
            selected = new(0, $"화면 위치  {p.X}, {p.Y}", p.X, p.Y);
            var dip = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
            var point = dip.Transform(new Point(p.X, p.Y));
            if (new Rect(Left - 96, Top - 72, ActualWidth + 192, ActualHeight + 144).Contains(point))
                Left = point.X > SystemParameters.WorkArea.Width / 2 ?
                    SystemParameters.WorkArea.Left + 16 : SystemParameters.WorkArea.Right - Width - 16;
        }
        Show();
        if (picked || !wasPaused) Start();
    }

    void TogglePin(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        Pin.Foreground = (Brush)FindResource(Topmost ? "Mint" : "Soft");
        Pin.ToolTip = Topmost ? "항상 위 해제" : "항상 위 켜기";
    }

    void ToggleMini(object sender, RoutedEventArgs e)
    {
        if (editing) return;
        bool small = Body.Visibility == Visibility.Visible;
        double right = Left + Width;
        Width = small ? 272 : 388;
        Body.Visibility = small ? Visibility.Collapsed : Visibility.Visible;
        SettingsButton.Visibility = small ? Visibility.Collapsed : Visibility.Visible;
        LogButton.Visibility = SettingsButton.Visibility;
        Compact.Visibility = small ? Visibility.Visible : Visibility.Collapsed;
        Mini.ToolTip = small ? "기본 모드" : "미니 모드";
        Mini.Content = small ? "\uE922" : "\uE923";
        UpdateLayout();
        Left = right - Width;
        if (!small && Left < SystemParameters.WorkArea.Right && right > 0)
        {
            Left = Math.Max(0, Left);
            Top = Math.Max(0, Math.Min(Top, SystemParameters.WorkArea.Bottom - ActualHeight));
        }
    }

    void DragBar(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) ToggleMini(sender, e);
        else DragMove();
    }
    void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void ExitApp(object sender, RoutedEventArgs e) => Close();
}

sealed class PointPicker : Window
{
    [DllImport("user32")] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    public System.Drawing.Point Point { get; private set; }

    public PointPicker()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Background = new SolidColorBrush(Color.FromArgb(32, 0, 10, 20));
        Cursor = Cursors.Cross;
        var prompt = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(12, 20, 32)), CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = "금색 퀘스트 화살표를 클릭하세요     ·     Esc 취소",
                Foreground = Brushes.White, FontSize = 17, Margin = new Thickness(20, 12, 20, 12) }
        };
        Content = prompt;
        Loaded += (_, _) => SetWindowPos(new WindowInteropHelper(this).Handle, -1,
            Capture.GetSystemMetrics(76), Capture.GetSystemMetrics(77),
            Capture.GetSystemMetrics(78), Capture.GetSystemMetrics(79), 0x0040);
        KeyDown += (_, e) => { if (e.Key == Key.Escape) DialogResult = false; };
        MouseRightButtonDown += (_, _) => DialogResult = false;
        MouseLeftButtonDown += (_, _) =>
        {
            if (!Capture.GetCursorPos(out var point)) return;
            Point = point;
            DialogResult = true;
        };
    }
}
