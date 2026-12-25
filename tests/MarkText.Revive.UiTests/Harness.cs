using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MarkText.Revive.Core.Editing;
using MarkText.Revive.Core.Markdown;
using MarkText.Revive.Core.Settings;
using MarkText.Revive.Core.Text;
using MarkText.Revive.Core.Theming;
using MarkText.Revive.Editor;

namespace MarkText.Revive.UiTests;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class UiTestAttribute : Attribute;

internal sealed class CheckFailedException(string message) : Exception(message);

/// <summary>An editor in a window, with the keyboard and the mouse replaced by method calls.</summary>
internal sealed class Bench : IDisposable
{
    // Opening a window takes long on a build server, so all tests share one.
    private static Window? s_window;
    private readonly Window _window;

    public Bench(string markdown, Action<Preferences>? configure = null, double width = 900, double height = 700, double scale = 1)
    {
        Preferences = new Preferences();
        configure?.Invoke(Preferences);
        Session = new EditorSession(new MarkdownDocument(new TextDocument(Rope.From(markdown)), Preferences.Markdown, Post), Preferences.Editor);
        View = new EditorView(Session, new Palette(Theme.Get(Preferences.String("theme")), Preferences, 1, scale)) { Services = new EditorServices() };
        _window = s_window ??= new Window { Left = 0, Top = 0, ShowActivated = true, WindowStyle = WindowStyle.None };
        (_window.Width, _window.Height, _window.Content) = (width, height, View);
        if (!_window.IsVisible) _window.Show();
        _window.UpdateLayout();
        View.ForceCaret();
        View.Focus();
        Settle();
    }

    public Preferences Preferences { get; }
    public EditorSession Session { get; }
    public EditorView View { get; }
    public Window Window => _window;
    public string Text => Session.Text.ToString();

    private void Post(Action action) => _window?.Dispatcher.InvokeAsync(action, DispatcherPriority.Background);

    /// <summary>Lets layout, rendering and background work finish.</summary>
    public void Settle()
    {
        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
        View.EnsureValid();
    }

    public void WaitFor(Func<bool> condition, string what, int timeout = 10_000)
    {
        long start = Environment.TickCount64;
        while (!condition())
        {
            if (Environment.TickCount64 - start > timeout) throw new CheckFailedException($"Timed out waiting for {what}");
            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            Thread.Sleep(5);
        }
        Settle();
    }

    public void Type(string text)
    {
        foreach (char c in text)
        {
            if (c == '\n') View.HandleKey(Key.Enter, false, false);
            else View.Execute(s => s.TypeText(c.ToString()));
        }
        Settle();
    }

    public void Press(Key key, bool control = false, bool shift = false, int times = 1)
    {
        for (int i = 0; i < times; i++) Check.That(View.HandleKey(key, control, shift), $"{key} was not handled");
        Settle();
    }

    public void MoveTo(string marker, int delta = 0)
    {
        int at = Text.IndexOf(marker, StringComparison.Ordinal);
        Check.That(at >= 0, $"“{marker}” not found");
        View.Execute(s => s.MoveTo(at + delta));
        Settle();
    }

    /// <summary>The document with the selection drawn in, as the core tests write it.</summary>
    public string Marked
    {
        get
        {
            var (anchor, active) = (Session.Selection.Anchor, Session.Selection.Active);
            string text = Text;
            if (anchor == active) return text.Insert(active, "¦");
            return anchor < active ? text.Insert(active, "¦").Insert(anchor, "‹") : text.Insert(anchor, "›").Insert(active, "¦");
        }
    }

    public RenderTargetBitmap Render()
    {
        Settle();
        var bitmap = new RenderTargetBitmap((int)View.ActualWidth, (int)View.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(View);
        return bitmap;
    }

    public void Shot(string name)
    {
        if (Program.ShotFolder is not { } folder) return;
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Render()));
        using var stream = File.Create(Path.Combine(folder, name + ".png"));
        encoder.Save(stream);
    }

    public void Dispose() => _window.Content = null;
}

internal static class Check
{
    public static void That(bool condition, string message)
    {
        if (!condition) throw new CheckFailedException(message);
    }

    public static void Equal<T>(T expected, T actual, string what = "value")
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new CheckFailedException($"{what}: expected “{expected}”, got “{actual}”");
    }

    public static void Near(double expected, double actual, double tolerance, string what = "value")
    {
        if (Math.Abs(expected - actual) > tolerance) throw new CheckFailedException($"{what}: expected {expected:0.##} ± {tolerance:0.##}, got {actual:0.##}");
    }
}

internal static class Program
{
    public static string? ShotFolder { get; private set; }

    /// <summary>Arguments: part of a test name to run only matching tests, "--shots folder" to save pictures.</summary>
    [STAThread]
    public static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        string? filter = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--shots") Directory.CreateDirectory(ShotFolder = args[++i]);
            else filter = args[i];
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        int failed = 0, passed = 0;
        var tests = Assembly.GetExecutingAssembly().GetTypes().SelectMany(static t => t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            .Where(static m => m.GetCustomAttribute<UiTestAttribute>() is not null);
        Exception? unhandled = null;
        app.DispatcherUnhandledException += (_, e) =>
        {
            unhandled = e.Exception;
            e.Handled = true;
        };
        foreach (var test in tests)
        {
            string name = $"{test.DeclaringType!.Name}.{test.Name}";
            if (filter is not null && !name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            long start = Environment.TickCount64;
            unhandled = null;
            Exception? error = null;
            try { test.Invoke(null, null); }
            catch (TargetInvocationException e) { error = e.InnerException; }
            error ??= unhandled;
            if (error is null) passed++;
            else failed++;
            Console.WriteLine($"{(error is null ? "ok  " : "FAIL")} {name} ({Environment.TickCount64 - start} ms)");
            if (error is CheckFailedException) Console.WriteLine("     " + error.Message);
            else if (error is not null) Console.WriteLine(string.Join('\n', error.ToString().Split('\n').Where(static (line, i) => i == 0 || line.Contains(" in ", StringComparison.Ordinal) || line.Contains("--->", StringComparison.Ordinal)).Take(8)));
        }
        Console.WriteLine($"{passed} passed, {failed} failed");
        using (var process = System.Diagnostics.Process.GetCurrentProcess()) Console.WriteLine($"At most {process.PeakWorkingSet64 >> 20} MB in memory");
        return failed == 0 ? 0 : 1;
    }
}
