using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Interop;
using MarkText.Revive.Core.IO;
using MarkText.Revive.Shell;

namespace MarkText.Revive;

/// <summary>What the command line asks for. The names are those of the original.</summary>
internal sealed record CommandLine
{
    public List<string> Paths { get; init; } = [];
    public string? DataFolder { get; set; }
    public bool IsReadOnly { get; set; }
    public bool OpensWindow { get; set; }
    public bool IsSafe { get; set; }
    public bool IsDebug { get; set; }
    public bool HasNoSpelling { get; set; }
    public bool HasNoGpu { get; set; }
    public bool WantsHelp { get; set; }
    public bool WantsVersion { get; set; }

    public static CommandLine Parse(string[] arguments)
    {
        var result = new CommandLine();
        bool onlyPaths = false;
        for (int i = 0; i < arguments.Length; i++)
        {
            string argument = arguments[i];
            if (onlyPaths || !argument.StartsWith('-') || argument == "-")
            {
                string path = Uri.TryCreate(argument, UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath : argument;
                try { result.Paths.Add(Path.GetFullPath(path)); }
                catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { }
                continue;
            }
            switch (argument)
            {
                case "--": onlyPaths = true; break;
                case "-n" or "--new-window": result.OpensWindow = true; break;
                case "--read-only": result.IsReadOnly = true; break;
                case "--safe": result.IsSafe = true; break;
                case "--debug" or "-v" or "--verbose": result.IsDebug = true; break;
                case "--disable-spellcheck": result.HasNoSpelling = true; break;
                case "--disable-gpu": result.HasNoGpu = true; break;
                case "-h" or "--help": result.WantsHelp = true; break;
                case "--version": result.WantsVersion = true; break;
                case "--user-data-dir" when i + 1 < arguments.Length: result.DataFolder = Path.GetFullPath(arguments[++i]); break;
                case var _ when argument.StartsWith("--user-data-dir=", StringComparison.Ordinal): result.DataFolder = Path.GetFullPath(argument["--user-data-dir=".Length..].Trim('"')); break;
            }
        }
        return result;
    }
}

public sealed partial class App : Application
{
    private const string Help = """
        Usage: MarkTextRevive [options] [path ...]

          -n, --new-window              Open a new window
              --read-only               Open the files for reading only
              --user-data-dir <folder>  Use another folder for settings and recovery
              --safe                    Start with default settings and without restoring files
              --disable-gpu             Draw without the graphics card
              --disable-spellcheck      Do not check spelling
          -v, --verbose, --debug        Write diagnostics to the console
              --version                 Print the version
          -h, --help                    Print this text

        """;

    private readonly CommandLine _line;
    private AppServices _services = null!;
    private bool _isReporting;

    private App(CommandLine line) => _line = line;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int process);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int process);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string id);

    [STAThread]
    public static int Main(string[] arguments)
    {
        var line = CommandLine.Parse(arguments);
        if (line.WantsHelp || line.WantsVersion || line.IsDebug)
        {
            // A program with windows has no console of its own.
            AttachConsole(-1);
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
        }
        if (line.WantsHelp || line.WantsVersion)
        {
            Console.Write(line.WantsHelp ? Help : $"MarkText Revive {AboutDialog.Version}\n.NET {Environment.Version}\n{RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture}\n");
            return 0;
        }
        string folder = line.DataFolder ?? DefaultFolder();
        string name = "MarkTextRevive-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder.ToUpperInvariant())))[..16];
        using var mutex = new Mutex(true, @"Local\" + name, out bool isFirst);
        if (!isFirst && Hand(name, line)) return 0;
        // The installer looks for this to know that files are in use.
        using var running = new Mutex(false, @"Local\MarkTextRevive-Running");
        if (line.HasNoGpu) RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        SetCurrentProcessExplicitAppUserModelID("MarkText.Revive");
        var app = new App(line);
        app.Prepare(folder);
        if (isFirst) app.Listen(name);
        return app.Run();
    }

    private static string DefaultFolder()
    {
        // Next to the portable version lies a folder of this name, which keeps everything together.
        string portable = Path.Combine(AppContext.BaseDirectory, "marktext-user-data");
        return Directory.Exists(portable) ? portable : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MarkText Revive");
    }

    // ---- One process for all windows ---------------------------------------------------------------------------

    /// <summary>Passes the files on to the process that is already running.</summary>
    private static bool Hand(string name, CommandLine line)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            pipe.Connect(4000);
            using var reader = new StreamReader(pipe, leaveOpen: true);
            // Windows lets a program come to the front only with the consent of the one that is there.
            if (int.TryParse(reader.ReadLine(), out int process)) AllowSetForegroundWindow(process);
            using var writer = new StreamWriter(pipe) { AutoFlush = true };
            writer.WriteLine(JsonSerializer.Serialize(line));
            return reader.ReadLine() == "ok";
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { return false; }
    }

    private void Listen(string name) => Task.Run(async () =>
    {
        while (true)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                using var reader = new StreamReader(pipe, leaveOpen: true);
                await writer.WriteLineAsync(Environment.ProcessId.ToString());
                if (await reader.ReadLineAsync() is not { } text || JsonSerializer.Deserialize<CommandLine>(text) is not { } line) continue;
                await Dispatcher.InvokeAsync(() => Accept(line));
                await writer.WriteLineAsync("ok");
            }
            catch (Exception e) when (e is IOException or JsonException or ObjectDisposedException) { await Task.Delay(200); }
            catch (TaskCanceledException) { return; }
        }
    });

    private void Accept(CommandLine line)
    {
        var window = Windows.OfType<MainWindow>().FirstOrDefault(static w => w.IsActive) ?? _services.Windows.LastOrDefault();
        bool opensWindow = line.OpensWindow || line.Paths.Count > 0 && line.Paths.TrueForAll(File.Exists) && _services.Preferences.Is("openFilesInNewWindow");
        if (window is null || opensWindow)
        {
            window = new MainWindow(_services);
            window.Show();
            if (line.Paths.Count == 0) window.NewTab();
        }
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
        Open(window, line);
    }

    private static async void Open(MainWindow window, CommandLine line)
    {
        if (!line.IsReadOnly)
        {
            window.OpenPaths(line.Paths);
            return;
        }
        foreach (string path in line.Paths.Where(File.Exists)) if (await window.OpenFileAsync(path) is { } tab) tab.IsReadOnly = true;
        foreach (string path in line.Paths.Where(Directory.Exists)) window.OpenFolder(path);
    }

    // ---- Start -------------------------------------------------------------------------------------------------

    private void Prepare(string folder)
    {
        ShutdownMode = ShutdownMode.OnLastWindowClose;
        DispatcherUnhandledException += (_, e) =>
        {
            e.Handled = true;
            Report(e.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception exception) WriteLog(exception);
            TryPreserve();
        };
        Resources.MergedDictionaries.Add((ResourceDictionary)LoadComponent(new Uri("/MarkTextRevive;component/Shell/Controls.xaml", UriKind.Relative)));
        Directory.CreateDirectory(folder);
        AppServices.Current = _services = new AppServices(folder, _line.IsSafe, _line.HasNoSpelling);
        AppServices.Fill(Resources, _services.Theme);
        SessionEnding += (_, _) => TryPreserve();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var sessions = Restorable(out var tabs);
        var first = new MainWindow(_services, sessions.FirstOrDefault());
        MainWindow = first;
        if (_line.IsDebug) first.ContentRendered += (_, _) => Console.WriteLine($"Window after {(DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds:0} ms, {Environment.WorkingSet >> 20} MB");
        var cleaning = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMinutes(1), System.Windows.Threading.DispatcherPriority.ApplicationIdle, (sender, _) =>
        {
            ((System.Windows.Threading.DispatcherTimer)sender!).Stop();
            _services.CleanHistory();
        }, Dispatcher);
        cleaning.Start();
        first.Show();
        first.RestoreTabs(new Session(tabs, sessions.Count > 0 ? Math.Min(sessions[0].Active, tabs.Count - 1) : -1, first.Folders, null));
        foreach (var session in sessions.Skip(1))
        {
            var window = new MainWindow(_services, session);
            window.Show();
            window.RestoreTabs(session);
        }
        if (_line.Paths.Count > 0) Open(first, _line);
        else if (first.Tabs.Count == 0 && first.Folders.Count == 0 && _services.Preferences.String("startUpAction") == "blank") first.NewTab();
    }

    /// <summary>The windows to begin with, according to the settings. Changes that were never saved come back in any case.</summary>
    /// <param name="tabs">Tabs of the first window.</param>
    private List<Session> Restorable(out IReadOnlyList<SessionTab> tabs)
    {
        var preferences = _services.Preferences;
        var stored = _services.Sessions.Load();
        var shown = preferences.String("startUpAction") switch
        {
            "restoreAll" => stored.ToList(),
            "restoreLastWindow" => stored.TakeLast(1).ToList(),
            "openLastFolder" => stored.TakeLast(1).Select(static s => s with { Tabs = [], Active = -1 }).ToList(),
            "folder" when Directory.Exists(preferences.String("defaultDirectoryToOpen")) => [new Session([], -1, [preferences.String("defaultDirectoryToOpen")], stored.LastOrDefault()?.Window)],
            _ => stored.TakeLast(1).Select(static s => s with { Tabs = [], Active = -1, Folders = [] }).ToList(),
        };
        if (!preferences.Is("restoreEditors") || _line.IsSafe) shown = [.. shown.Select(static s => s with { Tabs = [.. s.Tabs.Where(static t => t.HasDraft)], Active = 0 })];
        var known = shown.SelectMany(static s => s.Tabs).Select(static t => t.Id).ToHashSet();
        var unsaved = stored.SelectMany(static s => s.Tabs).Where(t => t.HasDraft && !known.Contains(t.Id));
        tabs = [.. shown.FirstOrDefault()?.Tabs ?? [], .. unsaved];
        return shown;
    }

    // ---- When something goes wrong -----------------------------------------------------------------------------

    private void TryPreserve()
    {
        // This may run after anything, so whatever fails here must not keep the other documents from being saved.
        foreach (var window in _services?.Windows.ToList() ?? [])
        {
            try { window.Dispatcher.Invoke(window.Preserve, TimeSpan.FromSeconds(10)); }
            catch (Exception e) { WriteLog(e); }
        }
        try { _services?.SaveSession(); }
        catch (Exception e) { WriteLog(e); }
    }

    private void WriteLog(Exception exception)
    {
        if (_line.IsDebug) Console.WriteLine(exception);
        try
        {
            string folder = Path.Combine(_services?.DataFolder ?? DefaultFolder(), "logs");
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "error.log"), $"{DateTime.Now:s} {AboutDialog.Version}\n{exception}\n\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void Report(Exception exception)
    {
        WriteLog(exception);
        TryPreserve();
        // An error while an error is shown would never end.
        if (_isReporting) return;
        _isReporting = true;
        if (Windows.OfType<MainWindow>().FirstOrDefault(static w => w.IsVisible) is not { } window)
        {
            MessageBox.Show(exception.Message, "MarkText Revive", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        int answer = Dialogs.Ask(window, "MarkText Revive", _services["revive.crashTitle"], $"{_services["revive.crashDetail"]}\n\n{exception.GetType().Name}: {exception.Message}", [_services["revive.continue"], _services["revive.quit"]], icon: "warning");
        _isReporting = false;
        if (answer == 1) Environment.Exit(1);
    }
}
