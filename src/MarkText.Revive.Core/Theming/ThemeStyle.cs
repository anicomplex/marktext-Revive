using MarkText.Revive.Core.Markdown;

namespace MarkText.Revive.Core.Theming;

/// <summary>Fonts, sizes and boxes of a theme that has more than colors. What is null is as in every other theme.</summary>
public sealed record ThemeStyle
{
    /// <summary>Whether the fonts and sizes that the user has set for the editor do not apply, as on paper.</summary>
    public bool IsFixed { get; init; }

    /// <summary>A list of font names as in CSS.</summary>
    public string? Font { get; init; }
    public double? FontSize { get; init; }
    public double? LineHeight { get; init; }

    /// <summary>Width of the text with its margins, or a negative share of the window.</summary>
    public double? Width { get; init; }
    public string? CodeFont { get; init; }
    public double? CodeSize { get; init; }
    public double? CodeLineHeight { get; init; }

    /// <summary>Looks of the six levels.</summary>
    public HeadingStyle[]? Headings { get; init; }

    public Rgba? InlineCodeText { get; init; }
    public Rgba? InlineCodeBack { get; init; }
    public Edge CodeBorder { get; init; }
    public Rgba? MarkText { get; init; }
    public Rgba? MarkBack { get; init; }
    public bool HasUnderlinedLinks { get; init; }
    public Rgba? QuoteBack { get; init; }
    public double? QuoteBar { get; init; }
    public double? RuleHeight { get; init; }
    public Rgba? TableHeaderText { get; init; }
    public Rgba? TableHeaderBack { get; init; }
    public Rgba? TableEvenBack { get; init; }
    public IReadOnlyList<FontFace> Fonts { get; init; } = [];
}

/// <param name="Size">As a multiple of the text size.</param>
/// <param name="LineHeight">As a multiple of the heading size.</param>
/// <param name="IsShrunk">Whether the box behind it ends with the text.</param>
public readonly record struct HeadingStyle(double Size, double LineHeight, int Weight, Rgba Color, string? Font = null, bool IsItalic = false, ColumnAlignment Alignment = ColumnAlignment.None, Rgba Back = default, bool IsShrunk = false, Edge Left = default, Edge Bottom = default);
