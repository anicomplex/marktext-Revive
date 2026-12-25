using System.Text.Json;
using System.Text.Json.Serialization;
using MarkText.Revive.Core.IO;

namespace MarkText.Revive.Core.Export;

public enum ExportFormat { Html, Pdf, Image }

/// <summary>Settings for exports under a name, to be used again with one click.</summary>
public sealed record ExportPreset
{
    public string Name { get; set; } = "";
    public ExportFormat Format { get; set; }
    public ExportSettings Settings { get; set; } = new();

    /// <summary>Files that this preset has written. Any other one with the same name is not replaced without a question.</summary>
    public List<string> Written { get; set; } = [];

    public string Extension => ExtensionOf(Format);
    public static string ExtensionOf(ExportFormat format) => format switch { ExportFormat.Html => ".html", ExportFormat.Pdf => ".pdf", _ => ".png" };

    /// <summary>Where a document goes without a question, or null when there has to be one.</summary>
    public string? PathFor(string? document)
    {
        string place = Settings.Folder == ExportSettings.NextToDocument ? Path.GetDirectoryName(document) ?? "" : Settings.Folder;
        return document is null || place.Length == 0 ? null : Path.Combine(place, Path.GetFileNameWithoutExtension(document) + Extension);
    }

    public void Remember(string path)
    {
        const int Most = 200;
        Written.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        Written.Add(path);
        if (Written.Count > Most) Written.RemoveRange(0, Written.Count - Most);
    }

    public bool HasWritten(string path) => Written.Exists(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
}

/// <summary>The presets of the user in a file of the data folder.</summary>
public sealed class ExportPresets
{
    private static readonly JsonSerializerOptions s_json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };
    private readonly string _path;

    public ExportPresets(string path)
    {
        _path = path;
        try
        {
            if (File.Exists(path)) Items = [.. (JsonSerializer.Deserialize<List<ExportPreset?>>(File.ReadAllText(path), s_json) ?? []).OfType<ExportPreset>().Where(static p => p is { Name.Length: > 0, Settings: not null, Written: not null })];
        }
        catch (JsonException)
        {
            // Keep a damaged file for the user to look at.
            try { File.Copy(path, path + ".broken", overwrite: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public List<ExportPreset> Items { get; } = [];

    public ExportPreset? Find(string name) => Items.Find(p => string.Equals(p.Name, name, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Adds a preset, in the place of one with the same name when there is one.</summary>
    public void Set(ExportPreset preset)
    {
        int at = Items.FindIndex(p => string.Equals(p.Name, preset.Name, StringComparison.CurrentCultureIgnoreCase));
        if (at < 0) Items.Add(preset);
        else Items[at] = preset;
        Save();
    }

    public void Remove(ExportPreset preset)
    {
        Items.Remove(preset);
        Save();
    }

    public void Save() => TextFile.WriteAtomic(_path, JsonSerializer.SerializeToUtf8Bytes(Items, s_json));
}
