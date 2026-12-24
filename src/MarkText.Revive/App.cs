using System.Windows.Media.Imaging;
using MarkText.Revive.Editor;
namespace MarkText.Revive;
public sealed class App : Application
{
    [STAThread]
    public static void Main(string[] args)
    {
        var app = new App();
        var preferences = new Preferences();
        if (args.Length > 1) preferences.Set("theme", args[1]);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var file = MarkText.Revive.Core.IO.TextFile.Load(args[0]);
        var session = new EditorSession(new MarkdownDocument(new TextDocument(file.Text), preferences.Markdown));
        var view = new EditorView(session, new Palette(Theme.Get(preferences.String("theme")), preferences, 1, 1)) { Services = new EditorServices(), BaseFolder = Path.GetDirectoryName(Path.GetFullPath(args[0])) };
        var window = new Window { Title = "MarkText Revive", Width = 1000, Height = 900, Left = 0, Top = 0, Content = view };
        window.ContentRendered += (_, _) => { Console.WriteLine($"shown {watch.ElapsedMilliseconds} ms"); view.Focus(); };
        app.DispatcherUnhandledException += (_, e) => { Console.WriteLine(e.Exception); Environment.Exit(1); };
        app.Run(window);
    }
}
