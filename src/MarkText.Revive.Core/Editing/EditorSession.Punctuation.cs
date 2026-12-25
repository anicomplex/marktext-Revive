using System.Text.RegularExpressions;
using MarkText.Revive.Core.Markdown;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Core.Editing;

/// <summary>
/// Typographic signs in place of typed ones. They come in a step of their own, so undoing once brings back what was typed.
/// Nothing is replaced in code, formulas, HTML and addresses, nor in lines that are syntax as a whole.
/// </summary>
public sealed partial class EditorSession
{
    private static readonly Regex s_openTag = new(@"<[A-Za-z/!?][^>]*$", RegexOptions.CultureInvariant);
    private static readonly Regex s_openAddress = new(@"\]\([^)]*$|^\s*\[[^\]]+\]:|(?:https?://|www\.)\S*$", RegexOptions.CultureInvariant);

    /// <summary>Where a dash was just written that another "-" makes longer.</summary>
    private (int Version, int Caret) _smartDash = (-1, -1);

    private readonly record struct SmartSign(int Start, string Text, string? Closer = null);

    /// <summary>What takes the place of the character just typed before the caret.</summary>
    /// <param name="followsDash">The caret was behind a dash that was written for two typed ones.</param>
    private SmartSign? SmartSignFor(int caret, char typed, bool followsDash)
    {
        if (!Settings.SmartPunctuation || _sourceMode || typed is not ('"' or '\'' or '-' or '.')) return null;
        var unit = Locate(caret);
        if (unit.Unit.Kind is not (UnitKind.Text or UnitKind.TableRow) || unit.Unit.Leaf.Kind == BlockKind.LinkDefinition) return null;
        var (source, origin, _) = CaretText(unit, caret);
        int index = source.FromSource(caret - origin);
        if (index == 0) return null;
        string before = source.Text[..(index - 1)];
        if (before.EndsWith('\\') || IsLiteral(source.Text, before, index - 1)) return null;
        if (typed is '"' or '\'')
        {
            var (open, close) = typed == '"' ? ('“', '”') : ('‘', '’');
            if (!OpensQuote(before, open, close)) return new SmartSign(caret - 1, close.ToString());
            char next = caret < Text.Length ? Text[caret] : '\n';
            bool isPair = Settings.AutoPairQuote && (char.IsWhiteSpace(next) || next > '\u2E80' || char.IsPunctuation(next));
            return new SmartSign(caret - 1, open.ToString(), isPair ? close.ToString() : null);
        }
        if (typed == '.') return before.EndsWith("..", StringComparison.Ordinal) && !before.EndsWith("...", StringComparison.Ordinal) ? new SmartSign(caret - 3, IsWideBefore(before, 2) ? "……" : "…") : null;
        // Two dashes in Chinese are as long as they get.
        if (followsDash) return before.EndsWith("——", StringComparison.Ordinal) ? new SmartSign(caret - 1, "") : new SmartSign(caret - 2, "—");
        if (!before.EndsWith('-') || before.EndsWith("--", StringComparison.Ordinal) || before.EndsWith("<!-", StringComparison.Ordinal)) return null;
        // Lines without a word are rules, underlines of headings or the second line of a table.
        string line = before[(before.LastIndexOf('\n') + 1)..^1];
        return line.AsSpan().ContainsAnyExcept(" \t-|:") ? new SmartSign(caret - 2, IsWideBefore(before, 1) ? "——" : "–") : null;

        static bool IsWideBefore(string text, int count) => text.Length > count && text[^(count + 1)] is >= '\u2E80' and < '\uD800' or >= '\uFF00' and <= '\uFFEF';
    }

    private static bool OpensQuote(string before, char open, char close)
    {
        int at = before.Length - 1;
        // **"bold"**: what counts is the text around the markers.
        while (at >= 0 && before[at] is '*' or '_' or '~' or '=') at--;
        if (at < 0) return true;
        char previous = before[at];
        if (char.IsWhiteSpace(previous) || "([{</（【《〈「『〔".Contains(previous)) return true;
        if (previous is '“' or '‘') return previous != open;
        // Chinese has no spaces, and a dash can stand on both sides.
        if (previous is >= '\u2E80' or '–' or '—') return before.LastIndexOf(open) <= before.LastIndexOf(close);
        return false;
    }

    private bool IsLiteral(string text, string before, int index)
    {
        if (s_openTag.IsMatch(before) || s_openAddress.IsMatch(before) || before.AsSpan().Count('`') % 2 == 1) return true;
        return Covers(InlineParser.Parse(text, Markdown.Options, Markdown.Links));

        bool Covers(InlineNode[] nodes)
        {
            foreach (var node in nodes)
            {
                if (node.Start > index || node.End <= index) continue;
                if (node.Kind is InlineKind.Code or InlineKind.Math or InlineKind.DisplayMath or InlineKind.Html or InlineKind.AutoLink or InlineKind.BareLink) return true;
                if (node.Kind is InlineKind.Link or InlineKind.Image && (index < node.ContentStart || index >= node.ContentEnd)) return true;
                return Covers(node.Children);
            }
            return false;
        }
    }

    private void ApplySmartSign(SmartSign sign, int caret, char typed) => Edit(EditKind.Other, () =>
    {
        Document.Replace(sign.Start, caret - sign.Start, sign.Text);
        int end = sign.Start + sign.Text.Length;
        if (sign.Closer is not null) InsertCloser(end, sign.Closer);
        else if (typed == '-') _smartDash = (Document.Version, end);
        return Selection.At(end);
    });
}
