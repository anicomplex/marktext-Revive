using System.Text.RegularExpressions;
using MarkText.Revive.Core.Mathematics;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Core.Markdown;

/// <summary>What the numbering needs to know about the formulas of a block.</summary>
internal sealed record EquationInfo(int Count, EquationLabel[] Labels)
{
    public static EquationInfo None { get; } = new(0, []);

    public bool HasSameLabels(EquationInfo other) => Labels.AsSpan().SequenceEqual(other.Labels);
}

/// <summary>
/// Numbers of equations, which run through the whole document. Every block remembers how many it takes, so that an edit
/// only parses the formulas around it again.
/// </summary>
public static class EquationNumbers
{
    private static readonly string[] s_openings = [@"\begin{equation}", @"\begin{align}", @"\begin{alignat}", @"\begin{gather}"];

    /// <summary>Whether a formula could have numbers. Says no for almost all of them without parsing any.</summary>
    public static bool MayBeIn(string source) => source.Contains(@"\begin{", StringComparison.Ordinal) && Array.Exists(s_openings, o => source.Contains(o, StringComparison.Ordinal))
        || source.Contains(@"\label", StringComparison.Ordinal);

    public static int CountOf(string source) => MayBeIn(source) ? Formula.Parse(source, isDisplay: true).NumberCount : 0;

    /// <summary>Number of the first equation of a formula.</summary>
    /// <param name="block">Block of the document that contains the formula.</param>
    public static int FirstOf(MarkdownDocument document, TopBlock block, string source)
    {
        int number = 1, start = 0;
        foreach (var other in document.Blocks)
        {
            if (ReferenceEquals(other, block)) break;
            number += In(document.Text, start, other, document.Options).Count;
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

    /// <summary>What is known about a block, if it was ever looked at.</summary>
    internal static EquationInfo KnownIn(TopBlock block) => block.Equations ?? EquationInfo.None;

    internal static EquationInfo In(Rope text, int start, TopBlock block, MarkdownOptions options)
    {
        if (block.Equations is { } known) return known;
        int count = 0;
        List<EquationLabel>? labels = null;
        Visit(text, start, block, options, source =>
        {
            if (!MayBeIn(source)) return;
            var formula = Formula.Parse(source, isDisplay: true);
            foreach (var label in formula.Labels) (labels ??= []).Add(label with { Index = label.Index + count });
            count += formula.NumberCount;
        });
        return block.Equations = count == 0 && labels is null ? EquationInfo.None : new EquationInfo(count, [.. labels ?? []]);
    }

    /// <summary>Whether an edit gives other formulas new numbers, or references new targets.</summary>
    public static bool HaveChanged(Rope text, BlocksChangedEventArgs e, MarkdownOptions options)
    {
        var before = e.Removed.Select(KnownIn).Where(static i => i != EquationInfo.None).ToList();
        var after = new List<EquationInfo>();
        int start = e.Start;
        foreach (var block in e.Added)
        {
            if (In(text, start, block, options) is var info && info != EquationInfo.None) after.Add(info);
            start += block.Length;
        }
        return before.Sum(static i => i.Count) != after.Sum(static i => i.Count) || !before.SelectMany(static i => i.Labels).SequenceEqual(after.SelectMany(static i => i.Labels));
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

/// <summary>What the references of a document point to.</summary>
public sealed partial class EquationLabels
{
    private readonly Dictionary<string, (MathNode Shown, string Text, int Block)> _targets = new(StringComparer.Ordinal);
    private readonly Rope _text;
    private readonly IReadOnlyList<TopBlock> _blocks;

    public EquationLabels(Rope text, IReadOnlyList<TopBlock> blocks, MarkdownOptions options)
    {
        (_text, _blocks) = (text, blocks);
        int number = 1, start = 0;
        for (int i = 0; i < blocks.Count; i++)
        {
            var info = EquationNumbers.In(text, start, blocks[i], options);
            foreach (var label in info.Labels)
            {
                // As in LaTeX, the first of two equal labels counts.
                if (label.Tag is not null) _targets.TryAdd(label.Name, (label.Tag, label.TagText!, i));
                else _targets.TryAdd(label.Name, (NumberNode.Plain(number + label.Index), (number + label.Index).ToString(System.Globalization.CultureInfo.InvariantCulture), i));
            }
            number += info.Count;
            start += blocks[i].Length;
        }
    }

    [GeneratedRegex(@"\\(?:eq)?ref\s*\{([^{}]*)\}")] private static partial Regex Reference();

    /// <summary>The labels that a formula refers to.</summary>
    public static string[] ReferencesIn(string source) =>
        source.Contains(@"ref", StringComparison.Ordinal) ? [.. Reference().Matches(source).Select(static m => m.Groups[1].Value.Trim())] : [];

    internal MathNode? Find(string label) => _targets.TryGetValue(label, out var target) ? target.Shown : null;

    public bool Has(string label) => _targets.ContainsKey(label);

    /// <summary>Changes whenever a formula has to be drawn anew because of its references.</summary>
    public string KeyOf(IEnumerable<string> references) => string.Join('\n', references.Select(r => _targets.TryGetValue(r, out var target) ? target.Text : null));

    /// <summary>Where the formula with a label is in the document.</summary>
    public int? OffsetOf(string label)
    {
        if (!_targets.TryGetValue(label, out var target)) return null;
        int start = 0;
        for (int i = 0; i < target.Block; i++) start += _blocks[i].Length;
        string source = _text.ToString(start, _blocks[target.Block].Length);
        var match = Regex.Match(source, @"\\label\s*\{\s*" + Regex.Escape(label) + @"\s*\}");
        return start + (match.Success ? match.Index : 0);
    }
}
