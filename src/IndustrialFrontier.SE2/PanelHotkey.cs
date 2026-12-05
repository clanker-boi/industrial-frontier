using System.Globalization;
using System.Text.Json.Nodes;

namespace IndustrialFrontier.SE2;

/// <summary>How a game control relates to the panel chord (R00.5 phase 4).</summary>
public enum HotkeyConflict
{
    /// <summary>The control does not use the chord's key, or needs an input the chord does not press.</summary>
    None,
    /// <summary>The control is the chord's key alone, with no modifier. Logged, not treated as a conflict.</summary>
    SharesKey,
    /// <summary>The control is the chord itself, or the key with a subset of its modifiers.</summary>
    Conflict
}

/// <summary>
/// The keyboard chord that opens the Industrial Frontier panel (owner decision Q8): Ctrl+Shift+I by default,
/// rebindable in settings.json ("hotkey": { "togglePanel": "Ctrl+Alt+P" }), and Ctrl+Shift+Home when the
/// configured chord conflicts with a game control. Engine-free: key names are the game's KeyboardInputs field
/// names ("I", "Home", "F5", "D7"), and the plugin maps them to its input ids.
/// </summary>
public sealed record PanelHotkey(bool Control, bool Shift, bool Alt, string Key)
{
    public const string SectionName = "hotkey";
    public const string SettingName = "togglePanel";
    public const string ControlName = "Control";
    public const string ShiftName = "Shift";
    public const string AltName = "Alt";

    public static PanelHotkey Default { get; } = new(true, true, false, "I");
    public static PanelHotkey Fallback { get; } = new(true, true, false, "Home");

    private static readonly string[] NamedKeys = ["Home", "End", "Insert", "Delete", "PageUp", "PageDown"];

    /// <summary>The input names the chord presses: its modifiers, then its key.</summary>
    public IReadOnlyList<string> InputNames
    {
        get
        {
            var names = new List<string>(4);
            if (Control) names.Add(ControlName);
            if (Shift) names.Add(ShiftName);
            if (Alt) names.Add(AltName);
            names.Add(Key);
            return names;
        }
    }

    /// <summary>"Ctrl+Shift+I". Digit keys show as the digit.</summary>
    public override string ToString()
    {
        var parts = new List<string>(4);
        if (Control) parts.Add("Ctrl");
        if (Shift) parts.Add("Shift");
        if (Alt) parts.Add("Alt");
        parts.Add(Key.Length == 2 && Key[0] == 'D' && char.IsAsciiDigit(Key[1]) ? Key[1..] : Key);
        return string.Join('+', parts);
    }

    /// <summary>
    /// Parses "Ctrl+Shift+I" (case-insensitive, spaces allowed). Exactly one key, each modifier at most once, and
    /// Ctrl or Alt is required so plain typing can never open the panel. Keys: A-Z, 0-9, F1-F24, Home, End,
    /// Insert, Delete, PageUp, PageDown.
    /// </summary>
    public static bool TryParse(string? text, out PanelHotkey hotkey)
    {
        hotkey = Default;
        if (string.IsNullOrWhiteSpace(text) || text.Length > 64) return false;
        bool control = false, shift = false, alt = false;
        string? key = null;
        foreach (var raw in text.Split('+'))
        {
            var part = raw.Trim();
            if (part.Length == 0) return false;
            switch (part.ToUpperInvariant())
            {
                case "CTRL" or "CONTROL":
                    if (control) return false;
                    control = true;
                    break;
                case "SHIFT":
                    if (shift) return false;
                    shift = true;
                    break;
                case "ALT":
                    if (alt) return false;
                    alt = true;
                    break;
                default:
                    if (key is not null || NormalizeKey(part) is not { } normalized) return false;
                    key = normalized;
                    break;
            }
        }
        if (key is null || !(control || alt)) return false;
        hotkey = new(control, shift, alt, key);
        return true;
    }

    private static string? NormalizeKey(string part)
    {
        if (part.Length == 1 && char.IsAsciiLetter(part[0])) return part.ToUpperInvariant();
        if (part.Length == 1 && char.IsAsciiDigit(part[0])) return "D" + part;
        if ((part[0] is 'F' or 'f') && int.TryParse(part.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var n) &&
            n is >= 1 and <= 24 && part[1] != '0')
            return "F" + n.ToString(CultureInfo.InvariantCulture);
        return NamedKeys.FirstOrDefault(k => k.Equals(part, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The configured chord from the settings section. Missing gives the default; an unparsable value
    /// gives the default and sets <paramref name="invalid"/> so the plugin can log it once.</summary>
    public static PanelHotkey FromSection(JsonObject? section, out bool custom, out bool invalid)
    {
        custom = invalid = false;
        if (section?[SettingName] is not JsonValue value) return Default;
        if (!value.TryGetValue<string>(out var text) || !TryParse(text, out var parsed))
        {
            invalid = true;
            return Default;
        }
        custom = parsed != Default;
        return parsed;
    }

    public JsonObject ToSection() => new() { [SettingName] = ToString() };

    /// <summary>True while exactly the chord's modifiers and its key are down. <paramref name="isDown"/> takes an
    /// input name from <see cref="InputNames"/> or a modifier name.</summary>
    public bool IsDown(Func<string, bool> isDown)
    {
        ArgumentNullException.ThrowIfNull(isDown);
        return isDown(Key) && isDown(ControlName) == Control && isDown(ShiftName) == Shift && isDown(AltName) == Alt;
    }

    /// <summary>
    /// Classifies one game control by the names of the inputs it needs. A null name, or a name prefixed with
    /// another device ("Mouse::Left"), is an input the chord never presses. "Keyboard::" prefixes are ignored.
    /// </summary>
    public HotkeyConflict Classify(IEnumerable<string?> controlInputs)
    {
        ArgumentNullException.ThrowIfNull(controlInputs);
        var ours = InputNames;
        var names = new List<string>();
        foreach (var input in controlInputs)
        {
            if (input is null) return HotkeyConflict.None;
            var name = input.StartsWith("Keyboard::", StringComparison.Ordinal) ? input["Keyboard::".Length..] : input;
            if (name.Contains("::", StringComparison.Ordinal) || !ours.Contains(name)) return HotkeyConflict.None;
            names.Add(name);
        }
        if (!names.Contains(Key)) return HotkeyConflict.None;
        return names.Distinct().Count() == 1 ? HotkeyConflict.SharesKey : HotkeyConflict.Conflict;
    }

    /// <summary>The chord to use and why: the configured one unless a game control conflicts with it, then
    /// Ctrl+Shift+Home. If both conflict, the configured chord is kept and the reason says so.</summary>
    public static (PanelHotkey Chosen, string Reason) Choose(PanelHotkey configured, Func<PanelHotkey, bool> conflicts)
    {
        ArgumentNullException.ThrowIfNull(configured);
        ArgumentNullException.ThrowIfNull(conflicts);
        if (!conflicts(configured)) return (configured, $"{configured} is free.");
        if (configured != Fallback && !conflicts(Fallback))
            return (Fallback, $"{configured} conflicts with a game control, so the panel uses {Fallback}.");
        return (configured, $"{configured} conflicts with a game control and so does {Fallback}; keeping {configured}.");
    }
}

/// <summary>Turns the per-frame "chord is down" state into one toggle per press.</summary>
public sealed class PanelHotkeyEdge
{
    private bool wasDown;

    /// <summary>True only on the frame the chord goes from up to down.</summary>
    public bool Update(bool chordDown)
    {
        var pressed = chordDown && !wasDown;
        wasDown = chordDown;
        return pressed;
    }
}
