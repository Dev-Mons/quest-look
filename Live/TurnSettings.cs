using System.Collections.Immutable;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Windows.Input;

namespace QuestLook.Live;

sealed record TurnSettings(int Tolerance = 3, Key Align = Key.F8, Key Stop = Key.F12,
    Key Left = Key.Q, Key Right = Key.E, decimal IntervalSeconds = 0,
    decimal ManualDelaySeconds = TurnSettings.DefaultManualDelay)
{
    public bool CheckUpdatesOnStartup { get; init; } = true;
    public ImmutableArray<Key> LeftExtraKeys { get; init; } = [];
    public ImmutableArray<Key> RightExtraKeys { get; init; } = [];

    public ModifierKeys AlignModifiers { get; init; }
    public ModifierKeys StopModifiers { get; init; }

    (int, Key, Key, Key, Key, decimal, decimal, bool, ModifierKeys, ModifierKeys) Values =>
        (Tolerance, Align, Stop, Left, Right, IntervalSeconds, ManualDelaySeconds, CheckUpdatesOnStartup, AlignModifiers, StopModifiers);

    static bool SameKeys(ImmutableArray<Key> a, ImmutableArray<Key> b) =>
        a.IsDefault == b.IsDefault && a.AsSpan().SequenceEqual(b.AsSpan());

    public bool Equals(TurnSettings? other) => other is not null && Values == other.Values &&
        SameKeys(LeftExtraKeys, other.LeftExtraKeys) && SameKeys(RightExtraKeys, other.RightExtraKeys);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Values);
        foreach (var keys in new[] { LeftExtraKeys, RightExtraKeys })
        {
            hash.Add(keys.IsDefault ? -1 : keys.Length);
            foreach (var key in keys.AsSpan()) hash.Add(key);
        }
        return hash.ToHashCode();
    }

    public const int Min = 1, Max = 30;
    public const decimal DefaultManualDelay = 1, MaxManualDelay = 30;
    public static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuestLook", "settings.json");
    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter<Key>(allowIntegerValues: false),
            new JsonStringEnumConverter<ModifierKeys>(allowIntegerValues: false) }
    };

    bool ControlUses(Key key) => (key == Align && AlignModifiers == 0) || (key == Stop && StopModifiers == 0);
    public bool Reserved(Key key) => ControlUses(key) || key == Left || key == Right;
    bool AllowedExtra(Key key) => Allowed(key, false) && !Reserved(key);
    bool ValidExtras(ImmutableArray<Key> keys) => !keys.IsDefault && keys.All(AllowedExtra)
        && keys.Distinct().Count() == keys.Length;

    public IEnumerable<Key> TurnKeys(bool left) => left ? LeftExtraKeys.Prepend(Left) : RightExtraKeys.Prepend(Right);
    public static string Combination(IEnumerable<Key> keys) => string.Join(" + ", keys.Select(Label));

    public static bool AllowedControl(Key key, ModifierKeys modifiers)
    {
        const ModifierKeys supported = ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt;
        if ((modifiers & ~supported) != 0 || !Allowed(key, true)) return false;
        if ((modifiers & ModifierKeys.Alt) != 0 && key is Key.F4 or Key.Space) return false;
        return key != Key.Delete || (modifiers & (ModifierKeys.Control | ModifierKeys.Alt))
            != (ModifierKeys.Control | ModifierKeys.Alt);
    }

    public static string Label(Key key, ModifierKeys modifiers) =>
        ((modifiers & ModifierKeys.Control) != 0 ? "Ctrl+" : "") +
        ((modifiers & ModifierKeys.Shift) != 0 ? "Shift+" : "") +
        ((modifiers & ModifierKeys.Alt) != 0 ? "Alt+" : "") + Label(key);

    public static bool Allowed(Key key, bool control) => key switch
    {
        Key.F12 => control,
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
        (Align, AlignModifiers) != (Stop, StopModifiers) &&
        AllowedControl(Align, AlignModifiers) && AllowedControl(Stop, StopModifiers) &&
        Left != Right && !ControlUses(Left) && !ControlUses(Right) && Allowed(Left, false) && Allowed(Right, false) &&
        ValidExtras(LeftExtraKeys) && ValidExtras(RightExtraKeys);

    public static bool ValidInterval(decimal seconds) =>
        seconds is >= 0 and <= 3600 && decimal.Round(seconds, 3) == seconds;

    public static bool ValidManualDelay(decimal seconds) =>
        seconds is >= 0 and <= MaxManualDelay && decimal.Round(seconds, 3) == seconds;

    // Read extra bindings separately so one malformed entry cannot reset other settings.
    ImmutableArray<Key> ReadExtras(JsonNode? node)
    {
        if (node is not JsonArray items) return [];
        var names = Enum.GetNames<Key>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = ImmutableArray.CreateBuilder<Key>();
        foreach (var item in items)
            if (item is JsonValue value && value.TryGetValue<string>(out var name) && names.Contains(name)
                && Enum.TryParse<Key>(name, true, out var key) && AllowedExtra(key) && !result.Contains(key))
                result.Add(key);
        return result.ToImmutable();
    }

    public static TurnSettings Load(string path)
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject data) return new();
            data.Remove(nameof(LeftExtraKeys), out var left);
            data.Remove(nameof(RightExtraKeys), out var right);
            var s = data.Deserialize<TurnSettings>(Json);
            if (s != null && !ValidManualDelay(s.ManualDelaySeconds))
                s = s with { ManualDelaySeconds = DefaultManualDelay };
            if (s?.Valid == true)
                return s with { LeftExtraKeys = s.ReadExtras(left), RightExtraKeys = s.ReadExtras(right) };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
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
