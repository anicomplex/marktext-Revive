namespace MarkText.Revive.Core.Diagrams.Vega;

/// <summary>
/// Limits the work for one chart. A document can come from anywhere, and a few lines are enough to ask for billions of
/// records or for a text that doubles its length with every step.
/// </summary>
internal static class Effort
{
    /// <summary>About one unit for each value or character that is read or made. Large charts of real data take a few million.</summary>
    private const long Most = 50_000_000;

    private const int LongestText = 1_000_000;

    // A chart is drawn on one thread from its start to its end.
    [ThreadStatic] private static long s_spent;

    public static void Begin() => s_spent = 0;

    public static void Spend(long units)
    {
        s_spent += units;
        if (s_spent > Most) throw new NotSupportedException("The chart needs too much work to be drawn.");
    }

    /// <summary>Counts a text that an expression has made.</summary>
    public static string Made(string text)
    {
        if (text.Length > LongestText) throw new NotSupportedException("An expression makes a text that is too long.");
        Spend(text.Length);
        return text;
    }
}
