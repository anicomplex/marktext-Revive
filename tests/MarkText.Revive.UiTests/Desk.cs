using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MarkText.Revive.Core.IO;
using MarkText.Revive.Shell;

namespace MarkText.Revive.UiTests;

/// <summary>The whole application with a data folder of its own.</summary>
internal sealed partial class Desk : IDisposable
{
    public Desk(Action<AppServices>? configure = null, string? folder = null, string? data = null)
    {
        Folder = folder ?? Directory.CreateTempSubdirectory("revive-test-").FullName;
        Data = data ?? Path.Combine(Folder, ".data");
        Directory.CreateDirectory(Data);
        if (Application.Current.Resources.MergedDictionaries.Count == 0) Application.Current.Resources.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(new Uri("/MarkTextRevive;component/Shell/Controls.xaml", UriKind.Relative)));
        // The settings of an original version on this computer must not get into the tests.
        if (!File.Exists(Path.Combine(Data, "preferences.json"))) File.WriteAllText(Path.Combine(Data, "preferences.json"), "{\"followSystemTheme\":false}");
        Services = AppServices.Current = new AppServices(Data);
        configure?.Invoke(Services);
        AppServices.Fill(Application.Current.Resources, Services.Theme);
        Window = new MainWindow(Services) { Left = 0, Top = 0, Width = 1200, Height = 800 };
        Window.Show();
        Settle();
    }

    public string Folder { get; }
    public string Data { get; }
    public AppServices Services { get; }
    public MainWindow Window { get; }

    public string Write(string name, string text)
    {
        string path = Path.Combine(Folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    public DocumentTab Open(string name, string text) => Open(Write(name, text));

    public DocumentTab Open(string path)
    {
        var task = Window.OpenFileAsync(path);
        Wait(() => task.IsCompleted && Window.ActiveTab?.IsLoaded == true, "opening " + path);
        Settle();
        return task.Result ?? throw new CheckFailedException("could not open " + path);
    }

    public void Run(string command)
    {
        Check.That(Window.Commands.TryGetValue(command, out var found), "no command " + command);
        Check.That(found!.IsEnabled, command + " is not available");
        found.Run();
        Settle();
    }

    public static void Settle() => Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);

    public static void Wait(Func<bool> condition, string what, int timeout = 15_000)
    {
        long start = Environment.TickCount64;
        while (!condition())
        {
            if (Environment.TickCount64 - start > timeout) throw new CheckFailedException($"Timed out waiting for {what}");
            Settle();
            Thread.Sleep(5);
        }
        Settle();
    }

    public static void Pause(int milliseconds)
    {
        long start = Environment.TickCount64;
        Wait(() => Environment.TickCount64 - start > milliseconds, "the time to pass");
    }

    /// <summary>Opens a dialog that does not return until it is closed, looks at it from inside of its loop and closes it.</summary>
    public static void InDialog(Action show, Action<Window> look)
    {
        Exception? error = null;
        var before = Application.Current.Windows.OfType<Window>().ToHashSet();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        bool wasSeen = false;
        timer.Tick += (_, _) =>
        {
            if (Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible && !before.Contains(w)) is not { } dialog) return;
            timer.Stop();
            wasSeen = true;
            try { look(dialog); }
            catch (Exception e) { error = e; }
            finally { dialog.Close(); }
        };
        timer.Start();
        show();
        timer.Stop();
        Check.That(wasSeen, "the dialog did not appear");
        if (error is not null) throw error;
    }

    public static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) yield return found;
            foreach (var inner in Find<T>(child)) yield return inner;
        }
    }

    /// <summary>The context menus that are open, which live in windows of their own.</summary>
    public static List<ContextMenu> OpenMenus() =>
        [.. PresentationSource.CurrentSources.OfType<HwndSource>().Select(static s => s.RootVisual).OfType<FrameworkElement>().SelectMany(static r => Find<ContextMenu>(r)).Distinct()];

    [GeneratedRegex(@"^[a-z][A-Za-z]*(\.[A-Za-z0-9-]+)+$")] private static partial Regex KeyPattern();

    /// <summary>Fails when a text is shown whose translation is missing.</summary>
    public static void CheckTexts(DependencyObject root, string where)
    {
        foreach (var block in Find<TextBlock>(root)) Check.That(!KeyPattern().IsMatch(block.Text) || block.Text.EndsWith(".md", StringComparison.Ordinal) || block.Text.EndsWith(".txt", StringComparison.Ordinal), $"{where} shows the key {block.Text}");
    }

    // ---- Pictures ----------------------------------------------------------------------------------------------

    [LibraryImport("user32.dll")] private static partial nint GetDC(nint window);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint window, nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleBitmap(nint dc, int width, int height);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint dc, nint item);
    [LibraryImport("gdi32.dll")] private static partial int BitBlt(nint to, int x, int y, int width, int height, nint from, int fromX, int fromY, int operation);
    [LibraryImport("gdi32.dll")] private static partial int DeleteObject(nint item);
    [LibraryImport("gdi32.dll")] private static partial int DeleteDC(nint dc);

    /// <summary>Saves what is on the screen, with menus and floating windows.</summary>
    public static void Shot(string name, int width = 1240, int height = 860)
    {
        if (Program.ShotFolder is not { } folder) return;
        Pause(350);
        nint screen = GetDC(0), memory = CreateCompatibleDC(screen), bitmap = CreateCompatibleBitmap(screen, width, height);
        nint old = SelectObject(memory, bitmap);
        BitBlt(memory, 0, 0, width, height, screen, 0, 0, 0x40CC0020);
        SelectObject(memory, old);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions())));
        using (var stream = File.Create(Path.Combine(folder, name + ".png"))) encoder.Save(stream);
        DeleteObject(bitmap);
        DeleteDC(memory);
        ReleaseDC(0, screen);
    }

    public void Dispose()
    {
        // What a test left unsaved would raise the question whether to save it.
        foreach (var window in Services.Windows.ToList())
        {
            foreach (var tab in window.Tabs) tab.Session?.Document.MarkSaved();
            window.Close();
        }
        Settle();
        try { if (Folder.Contains("revive-test-", StringComparison.Ordinal)) Directory.Delete(Folder, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
