using System.Text.Json;
using MarkText.Revive.Core.IO;
using MarkText.Revive.Core.Markdown;

namespace MarkText.Revive.Core.Settings;

[Flags]
public enum KeyModifiers { None = 0, Alt = 1, Ctrl = 2, Shift = 4, Win = 8 }

/// <summary>A shortcut in the notation of the original application, such as "Ctrl+Shift+P".</summary>
public readonly record struct Shortcut(KeyModifiers Modifiers, string Key)
{
    public bool IsEmpty => string.IsNullOrEmpty(Key);

    public static Shortcut Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return default;
        var modifiers = KeyModifiers.None;
        string key = string.Empty;
        foreach (string part in text.Replace("++", "+Plus", StringComparison.Ordinal).Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl" or "control" or "cmdorctrl" or "commandorcontrol": modifiers |= KeyModifiers.Ctrl; break;
                case "shift": modifiers |= KeyModifiers.Shift; break;
                case "alt" or "option": modifiers |= KeyModifiers.Alt; break;
                case "super" or "meta" or "command" or "cmd" or "win": modifiers |= KeyModifiers.Win; break;
                default: key = part.Length == 1 ? part.ToUpperInvariant() : char.ToUpperInvariant(part[0]) + part[1..]; break;
            }
        }
        return key.Length == 0 ? default : new Shortcut(modifiers, key);
    }

    public override string ToString()
    {
        if (IsEmpty) return string.Empty;
        string prefix = string.Empty;
        if (Modifiers.HasFlag(KeyModifiers.Ctrl)) prefix += "Ctrl+";
        if (Modifiers.HasFlag(KeyModifiers.Alt)) prefix += "Alt+";
        if (Modifiers.HasFlag(KeyModifiers.Shift)) prefix += "Shift+";
        if (Modifiers.HasFlag(KeyModifiers.Win)) prefix += "Super+";
        return prefix + Key;
    }

    /// <summary>For menus, where "Ctrl+Plus" reads better as "Ctrl++".</summary>
    public string Display => ToString().Replace("Plus", "+", StringComparison.Ordinal);
}

/// <summary>Shortcuts by command, with the defaults of the original application for Windows.</summary>
public sealed class Keybindings
{
    private static readonly Dictionary<string, Shortcut> s_defaults = Defaults();

    private readonly Dictionary<string, Shortcut> _custom = [];
    private Dictionary<Shortcut, string> _commands = [];
    private readonly string? _path;

    public Keybindings(string? path = null)
    {
        _path = path;
        if (path is not null && File.Exists(path)) Load(path);
        Rebuild();
    }

    public event Action? Changed;

    private static Dictionary<string, Shortcut> Defaults()
    {
        using var reader = new StreamReader(InlineText.Resource("keybindings.txt"));
        var result = new Dictionary<string, Shortcut>();
        while (reader.ReadLine() is { } line)
        {
            int tab = line.IndexOf('\t');
            if (tab > 0) result[line[..tab]] = Shortcut.Parse(line[(tab + 1)..]);
        }
        return result;
    }

    public static IEnumerable<string> Commands => s_defaults.Keys;
    public static Shortcut DefaultOf(string command) => s_defaults.GetValueOrDefault(command);

    public Shortcut this[string command] => _custom.TryGetValue(command, out var shortcut) ? shortcut : s_defaults.GetValueOrDefault(command);

    public string? CommandFor(Shortcut shortcut) => _commands.GetValueOrDefault(shortcut);

    private void Load(string path)
    {
        try
        {
            foreach (var pair in JsonSerializer.Deserialize<Dictionary<string, string?>>(File.ReadAllText(path)) ?? [])
                if (s_defaults.ContainsKey(pair.Key)) _custom[pair.Key] = Shortcut.Parse(pair.Value);
        }
        catch (JsonException) { }
    }

    public bool ImportFrom(string originalPath)
    {
        if (!File.Exists(originalPath)) return false;
        Load(originalPath);
        Apply();
        return true;
    }

    public void Set(string command, Shortcut shortcut)
    {
        if (s_defaults.GetValueOrDefault(command) == shortcut) _custom.Remove(command);
        else _custom[command] = shortcut;
        Apply();
    }

    public void Reset()
    {
        _custom.Clear();
        Apply();
    }

    private void Apply()
    {
        Rebuild();
        if (_path is not null)
        {
            var values = _custom.ToDictionary(static p => p.Key, static p => p.Value.ToString());
            try { TextFile.WriteAtomic(_path, JsonSerializer.SerializeToUtf8Bytes(values, new JsonSerializerOptions { WriteIndented = true })); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        Changed?.Invoke();
    }

    private void Rebuild()
    {
        var commands = new Dictionary<Shortcut, string>();
        // A shortcut the user assigned wins over a default that uses the same keys.
        foreach (var pair in _custom) if (!pair.Value.IsEmpty) commands.TryAdd(pair.Value, pair.Key);
        foreach (var pair in s_defaults) if (!pair.Value.IsEmpty && !_custom.ContainsKey(pair.Key)) commands.TryAdd(pair.Value, pair.Key);
        _commands = commands;
    }
}
