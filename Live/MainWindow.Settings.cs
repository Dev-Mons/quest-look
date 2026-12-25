using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace QuestLook.Live;

public partial class MainWindow
{
    readonly string settingsPath;
    TurnSettings settings = new(), draft = new();
    bool editing;
    Button? listening;

    void ApplySettings(TurnSettings next)
    {
        settings = next;
        hotkey?.SetKey(next.Align);
        keys.SetControlKeys(next.Align, next.Stop);
        turn.Configure(next);
        Compass.SetTolerance(next.Tolerance);
        SmallDial.SetTolerance(next.Tolerance);
        AlignLabel.Text = TurnSettings.Label(next.Align);
        StopLabel.Text = TurnSettings.Label(next.Stop);
        TurnBindings.ToolTip = new TextBlock
        {
            MaxWidth = 330, TextWrapping = TextWrapping.Wrap,
            Text = $"좌회전 {TurnSettings.Combination(next.TurnKeys(true))}\n" +
                $"우회전 {TurnSettings.Combination(next.TurnKeys(false))}\n" +
                $"정렬 키({AlignLabel.Text}) 또는 긴급 중단 키({StopLabel.Text})로 끌 수 있습니다."
        };
        intervalLabel = next.IntervalSeconds == 0 ? "실시간" : $"{next.IntervalSeconds:0.###}초 간격";
        ToleranceLabel.Text = $"정면 ±{next.Tolerance}°";
    }

    void EditSettings(object sender, RoutedEventArgs e)
    {
        if (editing) { CloseSettings(); return; }
        editing = true;
        hotkey?.Update(false);
        turn.Reset();
        Body.Visibility = Visibility.Collapsed;
        Mini.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Visible;
        SettingsButton.Foreground = (Brush)FindResource("Mint");
        ShowDraft(settings);
        Range.Focus();
    }

    void CloseSettings()
    {
        listening = null;
        editing = false;
        SettingsButton.Foreground = (Brush)FindResource("Soft");
        SettingsPage.Visibility = Visibility.Collapsed;
        Mini.Visibility = Body.Visibility = Visibility.Visible;
        SettingsButton.Focus();
    }

    void ShowDraft(TurnSettings value)
    {
        draft = value;
        CheckAtStartup.IsChecked = value.CheckUpdatesOnStartup;
        ShowExtras(LeftExtras, true);
        ShowExtras(RightExtras, false);
        Range.Value = value.Tolerance;
        Interval.Text = value.IntervalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        ManualDelay.Text = value.ManualDelaySeconds.ToString("0.###", CultureInfo.InvariantCulture);
        ShowKeys();
    }

    void RangeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        int degrees = (int)Math.Round(e.NewValue);
        RangeLabel.Text = $"±{degrees}°";
        RangeInfo.Text = $"−{degrees}°부터 +{degrees}°까지는 회전하지 않습니다.";
    }

    void ShowKeys(Button? active = null)
    {
        listening = active;
        AlignButton.Content = active == AlignButton ? "키를 누르세요" : TurnSettings.Label(draft.Align);
        StopButton.Content = active == StopButton ? "키를 누르세요" : TurnSettings.Label(draft.Stop);
        LeftButton.Content = active == LeftButton ? "키를 누르세요" : TurnSettings.Label(draft.Left);
        RightButton.Content = active == RightButton ? "키를 누르세요" : TurnSettings.Label(draft.Right);
        AddLeft.Content = active == AddLeft ? "키를 누르세요" : "+ 키 추가";
        AddRight.Content = active == AddRight ? "키를 누르세요" : "+ 키 추가";
        ValidateDraft();
    }

    void ShowExtras(WrapPanel panel, bool left)
    {
        panel.Children.Clear();
        foreach (var key in left ? draft.LeftExtraKeys : draft.RightExtraKeys)
        {
            string label = TurnSettings.Label(key);
            var remove = new Button
            {
                Content = $"  {label}  ×  ", Height = 30, MinWidth = 48,
                Margin = new Thickness(0, 0, 6, 6), ToolTip = $"{label} 삭제"
            };
            AutomationProperties.SetName(remove, $"{label} 삭제");
            remove.Click += (_, _) =>
            {
                draft = left ? draft with { LeftExtraKeys = draft.LeftExtraKeys.Remove(key) }
                    : draft with { RightExtraKeys = draft.RightExtraKeys.Remove(key) };
                int index = panel.Children.IndexOf(remove);
                panel.Children.RemoveAt(index);
                ShowKeys();
                var next = panel.Children.Count > 0 ? panel.Children[Math.Min(index, panel.Children.Count - 1)]
                    : left ? AddLeft : AddRight;
                next.Focus();
            };
            panel.Children.Add(remove);
        }
    }

    void ValidateDraft()
    {
        bool validInterval = decimal.TryParse(Interval.Text.Trim(), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out decimal seconds) && TurnSettings.ValidInterval(seconds);
        if (validInterval) draft = draft with { IntervalSeconds = seconds };
        bool validManualDelay = decimal.TryParse(ManualDelay.Text.Trim(), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out decimal delay) && TurnSettings.ValidManualDelay(delay);
        if (validManualDelay) draft = draft with { ManualDelaySeconds = delay };
        Validation.Text = !validInterval ? "0~3600초 사이의 숫자를 소수점 세 자리까지 입력하세요."
            : !validManualDelay ? $"수동 입력 후 재개 시간은 0~{TurnSettings.MaxManualDelay}초로 입력하세요. 소수점 세 자리까지 쓸 수 있습니다."
            : !draft.Valid ? "네 가지 동작에 서로 다른 키를 지정하세요."
            : listening != null ? "키 하나를 누르세요. Esc로 취소할 수 있습니다." : "";
        SaveButton.IsEnabled = listening == null && validInterval && validManualDelay && draft.Valid;
    }

    void SetInterval(object sender, RoutedEventArgs e) => Interval.Text = (string)((Button)sender).Tag;
    void SetManualDelay(object sender, RoutedEventArgs e) => ManualDelay.Text = (string)((Button)sender).Tag;

    void ListenForKey(object sender, RoutedEventArgs e) =>
        ShowKeys(listening == sender ? null : (Button)sender);

    void EndListening(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (listening == sender) ShowKeys();
    }

    void ReadShortcut(object sender, KeyEventArgs e)
    {
        if (!editing) return;
        Key key = e.Key switch { Key.System => e.SystemKey, Key.ImeProcessed => e.ImeProcessedKey, _ => e.Key };
        if (key == Key.Escape)
        {
            if (listening != null) ShowKeys();
            else CloseSettings();
            e.Handled = true;
            return;
        }
        if (listening == null || key == Key.Tab) return;
        if (key == Key.F4 && Keyboard.Modifiers == ModifierKeys.Alt) return;
        e.Handled = true;
        if (e.IsRepeat) return;
        bool stop = listening == StopButton;
        if (Keyboard.Modifiers != ModifierKeys.None || !TurnSettings.Allowed(key, stop))
        {
            Validation.Text = key == Key.F12 ? "F12는 중단 키로만 사용할 수 있습니다."
                : "보조 키 없이 문자, 숫자, 방향키, 기능 키 등을 하나만 누르세요.";
            return;
        }
        if (listening == AddLeft || listening == AddRight)
        {
            bool left = listening == AddLeft;
            if (draft.Reserved(key))
            {
                Validation.Text = "정렬, 긴급 중단, 기본 회전 키는 추가 키로 사용할 수 없습니다.";
                return;
            }
            if ((left ? draft.LeftExtraKeys : draft.RightExtraKeys).Contains(key))
            {
                Validation.Text = "이 방향에 이미 추가한 키입니다. 다른 키를 누르세요.";
                return;
            }
            draft = left ? draft with { LeftExtraKeys = draft.LeftExtraKeys.Add(key) }
                : draft with { RightExtraKeys = draft.RightExtraKeys.Add(key) };
            ShowExtras(left ? LeftExtras : RightExtras, left);
            ShowKeys();
            return;
        }
        if (draft.LeftExtraKeys.Contains(key) || draft.RightExtraKeys.Contains(key))
        {
            Validation.Text = "회전 추가 키로 사용 중입니다. 추가 키 목록에서 먼저 삭제하세요.";
            return;
        }
        draft = stop ? draft with { Stop = key } :
            listening == LeftButton ? draft with { Left = key } :
            listening == RightButton ? draft with { Right = key } : draft with { Align = key };
        ShowKeys();
    }

    void Defaults(object sender, RoutedEventArgs e) => ShowDraft(new());
    void DiscardSettings(object sender, RoutedEventArgs e) => CloseSettings();

    void SaveSettings(object sender, RoutedEventArgs e)
    {
        var next = draft with { Tolerance = (int)Math.Round(Range.Value), CheckUpdatesOnStartup = CheckAtStartup.IsChecked == true };
        if (!SaveButton.IsEnabled || !next.Valid || listening != null) return;
        if (hotkey?.Available(next.Align) != true)
        {
            Validation.Text = $"{TurnSettings.Label(next.Align)} 키를 등록하지 못했습니다. 다른 키를 지정하세요.";
            return;
        }
        try { next.Save(settingsPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Validation.Text = "설정을 저장할 수 없습니다. 폴더 쓰기 권한을 확인하세요.";
            return;
        }
        ApplySettings(next);
        CloseSettings();
    }
}
