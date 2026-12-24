using System.Text.RegularExpressions;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Core.Search;

public sealed record SearchQuery(string Pattern, bool CaseSensitive = false, bool WholeWord = false, bool IsRegex = false);

public readonly record struct SearchMatch(int Start, int Length)
{
    public int End => Start + Length;
}

/// <summary>Finds text. Plain patterns use the vectorized ordinal search, everything else a regular expression with a time limit.</summary>
public sealed class TextSearch
{
    private readonly SearchQuery _query;
    private readonly Regex? _regex;

    public TextSearch(SearchQuery query)
    {
        _query = query;
        if (!query.IsRegex) return;
        var options = RegexOptions.Multiline | RegexOptions.CultureInvariant;
        if (!query.CaseSensitive) options |= RegexOptions.IgnoreCase;
        try { _regex = new Regex(query.WholeWord ? $@"\b(?:{query.Pattern})\b" : query.Pattern, options, TimeSpan.FromSeconds(5)); }
        catch (ArgumentException e) { Error = e.Message; }
    }

    /// <summary>Why the pattern is no valid regular expression, or null.</summary>
    public string? Error { get; }

    public List<SearchMatch> FindAll(string text, CancellationToken cancellation = default, int limit = int.MaxValue)
    {
        var result = new List<SearchMatch>();
        if (_query.Pattern.Length == 0 || Error is not null) return result;
        if (_regex is not null)
        {
            try
            {
                for (var match = _regex.Match(text); match.Success && result.Count < limit; match = match.NextMatch())
                {
                    if ((result.Count & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                    if (match.Length > 0) result.Add(new SearchMatch(match.Index, match.Length));
                }
            }
            catch (RegexMatchTimeoutException) { }
            return result;
        }
        var comparison = _query.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        int length = _query.Pattern.Length;
        for (int at = text.IndexOf(_query.Pattern, comparison); at >= 0 && result.Count < limit;)
        {
            if ((result.Count & 1023) == 0) cancellation.ThrowIfCancellationRequested();
            bool matches = !_query.WholeWord || !JoinsWord(text, at) && !JoinsWord(text, at + length);
            if (matches) result.Add(new SearchMatch(at, length));
            int next = matches ? at + length : at + 1;
            at = next > text.Length ? -1 : text.IndexOf(_query.Pattern, next, comparison);
        }
        return result;
    }

    private static bool JoinsWord(string text, int at) => at > 0 && at < text.Length && IsWord(text[at - 1]) && IsWord(text[at]);
    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>The text to write in place of a match, with "$1" and the like filled in for regular expressions.</summary>
    public string Replacement(string text, SearchMatch match, string replacement)
    {
        if (_regex is null) return replacement;
        var found = _regex.Match(text, match.Start);
        return found.Success && found.Index == match.Start ? found.Result(replacement.Replace("$&", "$0", StringComparison.Ordinal)) : replacement;
    }

    public List<(int Start, int End, string Text)> ReplaceAll(string text, IReadOnlyList<SearchMatch> matches, string replacement)
    {
        var edits = new List<(int, int, string)>(matches.Count);
        foreach (var match in matches) edits.Add((match.Start, match.End, Replacement(text, match, replacement)));
        return edits;
    }

    /// <summary>Index of the first match that starts at or behind an offset, wrapping around at the end.</summary>
    public static int IndexFrom(IReadOnlyList<SearchMatch> matches, int offset)
    {
        int low = 0, high = matches.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (matches[middle].Start < offset) low = middle + 1;
            else high = middle;
        }
        return matches.Count == 0 ? -1 : low % matches.Count;
    }

    /// <summary>Moves matches along with an edit and drops those it touched, until a new search has finished.</summary>
    public static List<SearchMatch> Map(IReadOnlyList<SearchMatch> matches, TextChange change)
    {
        var result = new List<SearchMatch>(matches.Count);
        foreach (var match in matches)
        {
            if (match.End <= change.Offset) result.Add(match);
            else if (match.Start >= change.Offset + change.RemovedLength) result.Add(match with { Start = match.Start + change.Delta });
        }
        return result;
    }
}
