namespace MarkText.Revive.Core.Markdown;

/// <summary>Syntax switches. Names and defaults follow the "Markdown" preferences of the original application.</summary>
public sealed record MarkdownOptions
{
    public bool FrontMatter { get; init; } = true;
    public bool Footnotes { get; init; }
    public bool TexMathDollars { get; init; } = true;
    public bool TexMathGfm { get; init; }
    public bool TexMathSingleBackslash { get; init; }
    public bool TexMathDoubleBackslash { get; init; }
    public bool SuperSubScript { get; init; }
    public bool Highlight { get; init; }
    public bool InlineDiff { get; init; }
    public bool GitHubAlerts { get; init; }

    /// <summary>Pandoc's ordered lists with letters, Roman numerals and parentheses.</summary>
    public bool FancyLists { get; init; }

    /// <summary>GitLab's quotes between two lines of "&gt;&gt;&gt;".</summary>
    public bool MultilineQuotes { get; init; }
    public bool Emoji { get; init; } = true;
    public bool ExtendedAutolinks { get; init; } = true;

    /// <summary>Lets emphasis open and close next to CJK text and punctuation, as in <c>**“重点”**内容</c>.</summary>
    public bool CjkEmphasis { get; init; } = true;

    public static MarkdownOptions Default { get; } = new();

    /// <summary>Plain CommonMark and GFM, used by the conformance suites.</summary>
    public static MarkdownOptions Strict { get; } = new()
    {
        FrontMatter = false, TexMathDollars = false, Emoji = false, CjkEmphasis = false,
    };
}
