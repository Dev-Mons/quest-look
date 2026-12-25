using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;

namespace QuestLook.Live;

sealed record TurnSettings(int Tolerance = 3, Key Align = Key.F8, Key Stop = Key.F12,
    Key Left = Key.Q, Key Right = Key.E, decimal IntervalSeconds = 0,
    decimal ManualDelaySeconds = TurnSettings.DefaultManualDelay)
{
    public const int Min = 1, Max = 30;
    public const decimal DefaultManualDelay = 1, MaxManualDelay = 30;
    public static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuestLook", "settings.json");
    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter<Key>(allowIntegerValues: false) }
    };

    public static bool Allowed(Key key, bool stop) => key switch
    {
        Key.F12 => stop,
        >= Key.F1 and <= Key.F11 or >= Key.D0 and <= Key.D9 or >= Key.A and <= Key.Z
            or >= Key.NumPad0 and <= Key.NumPad9 or Key.Home or Key.End or Key.Insert
            or Key.Delete or Key.PageUp or Key.PageDown or Key.Space or Key.Left or Key.Right
            or Key.Up or Key.Down or Key.Add or Key.Subtract or Key.Divide or Key.Multiply
            or Key.OemComma or Key.OemPeriod or Key.OemMinus or Key.OemPlus
            or Key.OemOpenBrackets or Key.OemCloseBrackets or Key.OemSemicolon
            or Key.OemQuotes or Key.OemQuestion or Key.OemPipe or Key.OemTilde => true,
        _ => false
    };

    public static string Label(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => (key - Key.D0).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => $"Num {key - Key.NumPad0}",
        Key.PageUp => "PgUp",
        Key.PageDown => "PgDn",
        Key.Left => "←", Key.Right => "→", Key.Up => "↑", Key.Down => "↓",
        Key.Add => "Num +", Key.Subtract => "Num -", Key.Divide => "Num /", Key.Multiply => "Num *",
        Key.OemComma => ",", Key.OemPeriod => ".", Key.OemMinus => "-", Key.OemPlus => "=",
        Key.OemOpenBrackets => "[", Key.OemCloseBrackets => "]", Key.OemSemicolon => ";",
        Key.OemQuotes => "'", Key.OemQuestion => "/", Key.OemPipe => "\\", Key.OemTilde => "`",
        _ => key.ToString()
    };

    [JsonIgnore]
    public bool Valid => Tolerance is >= Min and <= Max &&
        ValidInterval(IntervalSeconds) && ValidManualDelay(ManualDelaySeconds) &&
        new[] { Align, Stop, Left, Right }.Distinct().Count() == 4 &&
        Allowed(Align, false) && Allowed(Stop, true) && Allowed(Left, false) && Allowed(Right, false);

    public static bool ValidInterval(decimal seconds) =>
        seconds is >= 0 and <= 3600 && decimal.Round(seconds, 3) == seconds;

    public static bool ValidManualDelay(decimal seconds) =>
        seconds is >= 0 and <= MaxManualDelay && decimal.Round(seconds, 3) == seconds;

    public static TurnSettings Load(string path)
    {
        try
        {
            var s = JsonSerializer.Deserialize<TurnSettings>(File.ReadAllText(path), Json);
            if (s != null && !ValidManualDelay(s.ManualDelaySeconds))
                s = s with { ManualDelaySeconds = DefaultManualDelay };
            if (s?.Valid == true) return s;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    public void Save(string path)
    {
        if (!Valid) throw new InvalidOperationException("Invalid turn settings");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, path, true);
    }
}
