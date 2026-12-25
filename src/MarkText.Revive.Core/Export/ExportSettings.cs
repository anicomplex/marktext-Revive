using System.Text.Json;

namespace MarkText.Revive.Core.Export;

/// <summary>Choices of the export dialog. They are kept for the next time, under the names the original uses.</summary>
public sealed record ExportSettings
{
    /// <summary>Name of the theme that stands for the one the editor has.</summary>
    public const string EditorTheme = "editor";

    public string HtmlTitle { get; set; } = "";
    public string PageSize { get; set; } = "A4";
    public double PageSizeWidth { get; set; } = 210;
    public double PageSizeHeight { get; set; } = 297;
    public bool IsLandscape { get; set; }
    public double PageMarginTop { get; set; } = 20;
    public double PageMarginRight { get; set; } = 15;
    public double PageMarginBottom { get; set; } = 20;
    public double PageMarginLeft { get; set; } = 15;
    public bool FontSettingsOverwrite { get; set; }
    public string FontFamily { get; set; } = "Default";
    public double FontSize { get; set; } = 14;
    public double LineHeight { get; set; } = 1.5;
    public bool AutoNumberingHeadings { get; set; }
    public bool ShowFrontMatter { get; set; }
    public string Theme { get; set; } = "default";
    public int HeaderType { get; set; }
    public string HeaderTextLeft { get; set; } = "";
    public string HeaderTextCenter { get; set; } = "";
    public string HeaderTextRight { get; set; } = "";
    public int FooterType { get; set; }
    public string FooterTextLeft { get; set; } = "";
    public string FooterTextCenter { get; set; } = "";
    public string FooterTextRight { get; set; } = "";
    public bool HeaderFooterCustomize { get; set; }
    public bool HeaderFooterStyled { get; set; } = true;
    public double HeaderFooterFontSize { get; set; } = 12;
    public string TocTitle { get; set; } = "";
    public bool TocIncludeTopHeading { get; set; } = true;

    private static readonly JsonSerializerOptions s_json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    public static readonly (string Name, double Width, double Height)[] PageSizes =
        [("A3", 297, 420), ("A4", 210, 297), ("A5", 148, 210), ("Legal", 215.9, 355.6), ("Letter", 215.9, 279.4), ("Tabloid", 279.4, 431.8)];

    /// <summary>Width and height of a page in millimetres, the way it is turned.</summary>
    public (double Width, double Height) PageInMillimetres
    {
        get
        {
            var (width, height) = (Math.Clamp(PageSizeWidth, 50, 5000), Math.Clamp(PageSizeHeight, 50, 5000));
            foreach (var size in PageSizes) if (size.Name == PageSize) (width, height) = (size.Width, size.Height);
            return IsLandscape ? (height, width) : (width, height);
        }
    }

    public static ExportSettings Load(string path)
    {
        try { return JsonSerializer.Deserialize<ExportSettings>(File.ReadAllText(path), s_json) ?? new ExportSettings(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new ExportSettings(); }
    }

    public void Save(string path)
    {
        // The choices are a convenience. An export must not fail because of them.
        try { File.WriteAllText(path, JsonSerializer.Serialize(this, s_json)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
