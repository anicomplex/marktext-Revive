using MarkText.Revive.Core.Mathematics;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Core.Markdown;

/// <summary>
/// Numbers of the equations of a document. They run from its start to its end, so a formula has to know what is above it.
/// Every block remembers its count, which makes the sum cheap after an edit.
/// </summary>
public static class EquationNumbers
{
    private static readonly string[] s_openings = [@"\begin{equation}", @"\begin{align}", @"\begin{alignat}", @"\begin{gather}"];

    /// <summary>Whether a formula could have numbers. Says no for almost all of them without parsing any.</summary>
    public static bool MayBeIn(string source) => source.Contains(@"\begin{", StringComparison.Ordinal) && Array.Exists(s_openings, o => source.Contains(o, StringComparison.Ordinal));

    public static int CountOf(string source) => MayBeIn(source) ? Formula.Parse(source, isDisplay: true).NumberCount : 0;

    /// <summary>Number of the first equation of a formula.</summary>
    /// <param name="block">Block of the document that contains the formula.</param>
    public static int FirstOf(MarkdownDocument document, TopBlock block, string source)
    {
        int number = 1, start = 0;
        foreach (var other in document.Blocks)
        {
            if (ReferenceEquals(other, block)) break;
            number += In(document.Text, start, other, document.Options);
            start += other.Length;
        }
        bool isFound = false;
        Visit(document.Text, start, block, document.Options, formula =>
        {
            isFound |= formula.AsSpan().Trim().SequenceEqual(source.AsSpan().Trim());
            if (!isFound) number += CountOf(formula);
        });
        return number;
    }

    /// <summary>How many numbers a block takes, if it was ever counted.</summary>
    public static int KnownIn(TopBlock block) => block.Equations ?? 0;

    public static int In(Rope text, int start, TopBlock block, MarkdownOptions options)
    {
        if (block.Equations is { } known) return known;
        int count = 0;
        Visit(text, start, block, options, formula => count += CountOf(formula));
        block.Equations = count;
        return count;
    }

    /// <summary>Goes through the display formulas in the order in which readers see them.</summary>
    private static void Visit(Rope text, int start, TopBlock block, MarkdownOptions options, Action<string> found)
    {
        if (block.IsPending || block.Kind is BlockKind.CodeBlock or BlockKind.FrontMatter or BlockKind.HtmlBlock or BlockKind.Blank) return;
        string source = text.ToString(start, block.Length);
        if (!MayBeIn(source)) return;
        HtmlRenderer.Render(Rope.From(source), [block], options, new HtmlRenderOptions
        {
            Math = (formula, isDisplay) =>
            {
                if (isDisplay) found(formula);
                return string.Empty;
            },
        });
    }
}
