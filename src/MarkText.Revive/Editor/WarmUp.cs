using System.Windows.Threading;

namespace MarkText.Revive.Editor;

/// <summary>
/// Lays out a small document that nobody sees, once the window is there. The first text of every kind makes .NET compile
/// code and WPF read fonts, which otherwise happens while the user waits for the first paste.
/// </summary>
internal static class WarmUp
{
    private const string Sample = """
        # Heading 标题

        Some *text* with **bold**, `code`, ~~more~~, a [link](https://example.com), a note[^1] and $x_1^2 + \sqrt{a+b}$ :smile:. 中文内容，“标点”。

        - [ ] open 列表
          - nested **bold**
        1. first

        | Name | Value | 说明 |
        | ---- | ----: | :--: |
        | one  | `1`   | **甲** |

        ```js
        const a = "text"; // comment 注释
        function b(c) { return c + 1 }
        ```

        > A quote
        >
        > - with a list

        ---

        $$
        \int_{0}^{1} \frac{x^2}{y} \, dx = \sum_{i=1}^{n} \begin{pmatrix} a & b \\ c & d \end{pmatrix}
        $$

        <b>html</b>

        [^1]: Note

        """;

    private static bool s_isStarted;

    /// <summary>Becomes true at the end, whether it went well or not.</summary>
    public static bool IsFinished { get; private set; }

    public static void Start(Theme theme, Preferences preferences, double pixelsPerDip)
    {
        if (s_isStarted) return;
        s_isStarted = true;
        var (syntax, settings) = (preferences.Markdown, preferences.Editor);
        var thread = new Thread(() =>
        {
            try
            {
                var session = new EditorSession(new MarkdownDocument(new TextDocument(Rope.Empty), syntax) { SynchronousBudget = int.MaxValue }, settings);
                var view = new EditorView(session, new Palette(theme, preferences, 1, pixelsPerDip)) { Services = new EditorServices() };
                view.SetPageWidth(700);
                foreach (string text in (string[])[Sample, string.Concat(Enumerable.Repeat("A long line of text 很长的一行。", 1200))])
                {
                    session.SelectAll();
                    session.Paste(text);
                    foreach (var page in view.Pages(1000))
                    {
                        using var dc = new DrawingGroup().Open();
                        foreach (var part in page) view.DrawPart(dc, part);
                    }
                }
            }
            catch (Exception)
            {
                // Nothing depends on this. What fails here is reported when it happens in a document.
            }
            IsFinished = true;
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        })
        {
            IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Warm-up",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }
}
