using System.Globalization;
using System.Text;
using System.Text.Json;
using MarkText.Revive.Editor;
using MarkText.Revive.Shell;

namespace MarkText.Revive.Benchmarks;

/// <summary>One line of the report.</summary>
internal sealed record Result(string Area, string Case, int Characters, string Metric, double Value, string Unit, double? Goal = null);

internal static class Program
{
    private const string Help = """
        Usage: MarkTextReviveBenchmarks [options]

          --quick              Smaller sizes and fewer rounds, about one minute
          --only <areas>       Some of: startup,first,paste,open,typing,scroll,search,tabs,session (comma separated)
          --kinds <kinds>      Some of the kinds of text: text,chinese,mixed,markdown,table,list,code,math,line
          --output <folder>    Where to write the report (default: benchmark-results next to the current folder)
          --app <path>         Program to start for the startup measurement
          --corpus <folder>    Only write the texts as files, for measuring other programs

        Close other programs and do not touch the computer while it runs.
        """;

    private static readonly List<Result> s_results = [];
    private static bool s_quick;
    private static readonly DateTime s_started = DateTime.Now;
    private static HashSet<string>? s_kinds;
    private static MainWindow s_window = null!;
    private static AppServices s_services = null!;

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        string output = Path.GetFullPath("benchmark-results"), program = Path.Combine(AppContext.BaseDirectory, "MarkTextRevive.exe");
        HashSet<string>? only = null;
        string? corpus = null, first = null;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--quick": s_quick = true; break;
                case "--only": only = [.. args[++i].Split(',')]; break;
                case "--kinds": s_kinds = [.. args[++i].Split(',')]; break;
                case "--output": output = Path.GetFullPath(args[++i]); break;
                case "--app": program = Path.GetFullPath(args[++i]); break;
                case "--first": first = args[++i]; break;
                case "--corpus": corpus = Path.GetFullPath(args[++i]); break;
                default: Console.WriteLine(Help); return 2;
            }
        }
        if (corpus is not null) return WriteCorpus(corpus);

        string data = Directory.CreateTempSubdirectory("revive-benchmark-").FullName;
        try
        {
            var machine = Machine.Current();
            if (first is null) Console.WriteLine($"{machine.System}\n{machine.Processor}, {machine.Cores} threads, {machine.MemoryGb} GB, {machine.Graphics}, {machine.Runtime}\n");
            if (first is null && Wants("startup")) Startup(program, data);
            if (first is null && Wants("first")) FirstPastes();
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
            app.Resources.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(new Uri("/MarkTextRevive;component/Shell/Controls.xaml", UriKind.Relative)));
            File.WriteAllText(Path.Combine(data, "preferences.json"), "{\"followSystemTheme\":false,\"autoSave\":false}");
            s_services = AppServices.Current = new AppServices(data);
            AppServices.Fill(app.Resources, s_services.Theme);
            s_window = new MainWindow(s_services) { Left = 0, Top = 0, Width = 1250, Height = 850 };
            s_window.Show();
            Idle();
            if (first is not null) return PasteOnce(first);
            // The first of everything compiles code and loads fonts. That belongs to the start, which is measured on its own.
            foreach (string kind in Corpus.Kinds) Close(Paste(kind, Corpus.Create(kind, 20_000), isRecorded: false));
            // The results are written after every area, so that a run that has to be stopped is not lost.
            foreach (var (area, run) in new (string, Action)[]
            {
                ("paste", Pasting), ("open", () => Opening(data)), ("typing", Typing), ("scroll", Scrolling), ("search", Searching), ("tabs", Tabs), ("session", LongSession)
            })
            {
                if (!Wants(area)) continue;
                run();
                Write(output, machine);
            }
            Write(output, machine);
            return 0;
        }
        finally
        {
            try { Directory.Delete(data, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        bool Wants(string area) => only?.Contains(area) != false;
    }

    private static int WriteCorpus(string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (string kind in Corpus.Kinds)
            foreach (int size in (int[])[10_000, 100_000, 1_000_000]) File.WriteAllText(Path.Combine(folder, $"{kind}-{size}.md"), Corpus.Create(kind, size));
        return 0;
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------

    private static EditorView View => s_window.View!;

    private static IEnumerable<string> Kinds(params string[] some) => (some.Length > 0 ? some : Corpus.Kinds).Where(static k => s_kinds?.Contains(k) != false);

    private static void Flush(DispatcherPriority priority) => Dispatcher.CurrentDispatcher.Invoke(static () => { }, priority);

    /// <summary>Until nothing is left to do, neither here nor in the background.</summary>
    private static void Idle()
    {
        Flush(DispatcherPriority.ApplicationIdle);
        while (s_window.ActiveTab?.Session?.Markdown.IsParsing == true)
        {
            Thread.Sleep(1);
            Flush(DispatcherPriority.ApplicationIdle);
        }
        Flush(DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Until the changed window was handed to the render thread, which shows it with the next refresh of the screen.</summary>
    private static void Drawn() => Flush(DispatcherPriority.Loaded);

    private static void Close(DocumentTab tab)
    {
        // Closing asks what to do with changes, which are of no interest here.
        tab.Session!.Document.MarkSaved();
        s_window.CloseTab(tab);
        Idle();
    }

    private static double Megabytes()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return Environment.WorkingSet / 1048576.0;
    }

    private static void Add(string area, string name, int characters, string metric, double value, string unit, double? goal = null)
    {
        s_results.Add(new Result(area, name, characters, metric, value, unit, goal));
        Console.WriteLine($"{area,-9}{name,-10}{(characters > 0 ? Size(characters) : ""),6}  {metric,-34}{value,10:0.0} {unit}{(goal is { } g ? $"   (goal {g:0} {unit}: {(value <= g ? "met" : "MISSED")})" : "")}");
    }

    private static string Size(int characters) => characters >= 1_000_000 ? characters / 1_000_000 + "M" : characters / 1000 + "k";

    // ---- What is measured --------------------------------------------------------------------------------------

    private static void Startup(string program, string data)
    {
        if (!File.Exists(program))
        {
            Console.WriteLine($"startup: {program} not found, skipped");
            return;
        }
        var shown = new List<double>();
        var memory = new List<double>();
        for (int i = 0; i < (s_quick ? 3 : 7); i++)
        {
            var info = new ProcessStartInfo(program) { RedirectStandardOutput = true, UseShellExecute = false };
            foreach (string argument in (string[])["--debug", "--user-data-dir", Path.Combine(data, "start")]) info.ArgumentList.Add(argument);
            using var process = Process.Start(info)!;
            string? line;
            while ((line = process.StandardOutput.ReadLine()) is not null && !line.StartsWith("Window after ", StringComparison.Ordinal)) { }
            if (line is null) return;
            double time = double.Parse(line.Split(' ')[2], CultureInfo.InvariantCulture);
            Thread.Sleep(s_quick ? 1500 : 4000);
            process.Refresh();
            // The first run writes caches of fonts and may be delayed by a virus scanner. Only the others can be repeated.
            if (i == 0) Add("startup", "first", 0, "process start to window", time, "ms");
            else shown.Add(time);
            memory.Add(process.WorkingSet64 / 1048576.0);
            process.CloseMainWindow();
            if (!process.WaitForExit(5000)) process.Kill();
        }
        Add("startup", "repeated", 0, "process start to window", Samples.Of(shown).Median, "ms", 1000);
        Add("startup", "idle", 0, "working set, empty document", Samples.Of(memory).Median, "MB", 150);
    }

    /// <summary>
    /// Every text in a program that has just been started, which is how the original is measured. This includes compiling
    /// code and loading fonts. The very first program reads the fonts from the disk, later ones find them in memory, so
    /// the short texts, where this matters most, are pasted three times.
    /// </summary>
    private static void FirstPastes()
    {
        foreach (int size in s_quick ? (int[])[10_000] : [10_000, 100_000, 1_000_000])
        {
            foreach (string kind in Kinds())
            {
                var (visible, longest, warm) = StartAndPaste(kind, size);
                Add("first", kind, size, "visible", visible, "ms");
                Add("first", kind, size, "longest time without reaction", longest, "ms");
                if (size > 10_000) continue;
                Add("first", kind, size, "warm-up took", warm, "ms");
                Add("first", kind, size, "visible, started again", Math.Max(StartAndPaste(kind, size).Visible, StartAndPaste(kind, size).Visible), "ms");
            }
        }
    }

    private static (double Visible, double Longest, double Warm) StartAndPaste(string kind, int size)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardOutput = true, UseShellExecute = false };
        info.ArgumentList.Add("--first");
        info.ArgumentList.Add(FormattableString.Invariant($"{kind},{size}"));
        using var process = Process.Start(info)!;
        string[] numbers = process.StandardOutput.ReadToEnd().Trim().Split(' ');
        process.WaitForExit();
        if (process.ExitCode != 0 || numbers.Length != 3) throw new InvalidOperationException($"No result for the first paste of {kind}");
        return (Of(0), Of(1), Of(2));

        double Of(int index) => double.Parse(numbers[index], CultureInfo.InvariantCulture);
    }

    private static int PasteOnce(string what)
    {
        string[] parts = what.Split(',');
        string text = Corpus.Create(parts[0], int.Parse(parts[1], CultureInfo.InvariantCulture));
        Clipboard.SetText(text);
        s_window.NewTab();
        // Long enough for everything that the start left for later, as with the original.
        double warm = -1;
        for (var watch = Stopwatch.StartNew(); watch.ElapsedMilliseconds < 1500; Thread.Sleep(5))
        {
            Idle();
            if (warm < 0 && WarmUp.IsFinished) warm = watch.Elapsed.TotalMilliseconds;
        }
        using var meter = new Meter();
        s_window.Commands["edit.paste"].Run();
        Drawn();
        double visible = meter.Elapsed;
        Idle();
        Console.WriteLine(FormattableString.Invariant($"{visible:0.0} {meter.Longest:0.0} {warm:0.0}"));
        return s_window.ActiveTab!.Session!.Text.Length < text.Length - 2 ? 1 : 0;
    }

    private static DocumentTab Paste(string kind, string text, bool isRecorded = true)
    {
        var tab = s_window.NewTab();
        Idle();
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                break;
            }
            catch (System.Runtime.InteropServices.COMException) when (attempt < 20) { Thread.Sleep(50); }
        }
        double before = isRecorded ? Megabytes() : 0;
        double inserted, visible, complete, cpu, longest;
        using (var meter = new Meter())
        {
            s_window.Commands["edit.paste"].Run();
            inserted = meter.Elapsed;
            Drawn();
            visible = meter.Elapsed;
            Idle();
            (complete, cpu, longest) = (meter.Elapsed, meter.Cpu, meter.Longest);
        }
        if (!isRecorded) return tab;
        if (tab.Session!.Text.Length < text.Length - 2) throw new InvalidOperationException($"Only {tab.Session.Text.Length} of {text.Length} characters arrived");
        int size = text.Length > 900_000 ? 1_000_000 : text.Length > 90_000 ? 100_000 : 10_000;
        Add("paste", kind, size, "text in the document", inserted, "ms");
        Add("paste", kind, size, "visible", visible, "ms", size switch { 10_000 => 50, 100_000 => 200, _ => 1000 });
        Add("paste", kind, size, "everything done", complete, "ms");
        Add("paste", kind, size, "longest time without reaction", longest, "ms");
        Add("paste", kind, size, "processor time", cpu, "ms");
        Add("paste", kind, size, "more memory", Megabytes() - before, "MB");
        return tab;
    }

    private static void Pasting()
    {
        foreach (int size in (int[])[10_000, 100_000, 1_000_000])
        {
            foreach (string kind in Kinds())
            {
                var tab = Paste(kind, Corpus.Create(kind, size));
                using (var meter = new Meter())
                {
                    s_window.Commands["edit.undo"].Run();
                    Drawn();
                    Add("paste", kind, size, "undo", meter.Elapsed, "ms");
                }
                Idle();
                Close(tab);
            }
        }
    }

    private static void Opening(string data)
    {
        foreach (var (kind, size, goal) in new[] { ("markdown", 1_000_000, 1000.0), ("mixed", 1_000_000, 1000.0), ("markdown", 10_000_000, double.NaN), ("text", 10_000_000, double.NaN) })
        {
            if (!Kinds().Contains(kind)) continue;
            string path = Path.Combine(data, $"{kind}-{size}.md");
            File.WriteAllText(path, Corpus.Create(kind, size));
            double visible, longest;
            DocumentTab tab;
            using (var meter = new Meter())
            {
                var opening = s_window.OpenFileAsync(path);
                while (!opening.IsCompleted) Flush(DispatcherPriority.Background);
                tab = opening.Result!;
                while (tab.View is null || !tab.IsLoaded) Flush(DispatcherPriority.Background);
                Drawn();
                visible = meter.Elapsed;
                Add("open", kind, size, "visible and editable", visible, "ms", double.IsNaN(goal) ? null : goal);
                Idle();
                Add("open", kind, size, "everything done", meter.Elapsed, "ms");
                longest = meter.Longest;
            }
            Add("open", kind, size, "longest time without reaction", longest, "ms");
            Add("open", kind, size, "working set", Megabytes(), "MB");
            View.Execute(static s => s.TypeText("x"));
            using (var meter = new Meter())
            {
                var saving = s_window.SaveAsync(tab);
                while (!saving.IsCompleted) Flush(DispatcherPriority.Background);
                Add("save", kind, size, "written", meter.Elapsed, "ms");
                Add("save", kind, size, "longest time without reaction", meter.Longest, "ms");
            }
            Close(tab);
        }
    }

    private static Samples Keys(int count, string? text = null)
    {
        var times = new List<double>();
        text ??= "Some words, 中文字符 and **more** text. ";
        for (int i = 0; i < count; i++)
        {
            string key = text[i % text.Length].ToString();
            long start = Stopwatch.GetTimestamp();
            View.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, View, key)) { RoutedEvent = UIElement.TextInputEvent });
            Drawn();
            times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            // What is left over comes between two keys, as it would while somebody writes.
            Flush(DispatcherPriority.ApplicationIdle);
        }
        return Samples.Of(times);
    }

    private static void Report(string area, string kind, int size, string metric, Samples samples, double? goal = null)
    {
        Add(area, kind, size, metric + ", median", samples.Median, "ms");
        Add(area, kind, size, metric + ", 95 %", samples.P95, "ms", goal);
        Add(area, kind, size, metric + ", longest", samples.Longest, "ms");
    }

    private static void Typing()
    {
        int count = s_quick ? 60 : 300;
        foreach (var (kind, size) in new[] { ("empty", 0), ("mixed", 100_000), ("markdown", 1_000_000), ("chinese", 1_000_000), ("table", 100_000), ("code", 100_000), ("line", 100_000), ("line", 1_000_000), ("text", 10_000_000) })
        {
            if (s_kinds is not null && !s_kinds.Contains(kind)) continue;
            var tab = s_window.NewTab(size == 0 ? "" : Corpus.Create(kind, size));
            Idle();
            View.Execute(static s => s.MoveTo(s.Text.Length / 2));
            Idle();
            Keys(10);
            Report("typing", kind, size, "key to picture", Keys(count), 16);
            Close(tab);
        }
    }

    private static void Scrolling()
    {
        foreach (var (kind, size) in new[] { ("mixed", 1_000_000), ("markdown", 1_000_000), ("table", 1_000_000), ("code", 1_000_000), ("math", 100_000) })
        {
            if (!Kinds().Contains(kind)) continue;
            var tab = s_window.NewTab(Corpus.Create(kind, size));
            Idle();
            var work = new List<double>();
            var frames = new List<double>();
            long last = 0;
            bool isDone = false;
            TimeSpan lastTime = default;
            void OnFrame(object? sender, EventArgs e)
            {
                // WPF may ask several times for the same frame.
                var time = ((RenderingEventArgs)e).RenderingTime;
                if (time == lastTime) return;
                lastTime = time;
                long now = Stopwatch.GetTimestamp();
                if (last != 0) frames.Add(Stopwatch.GetElapsedTime(last, now).TotalMilliseconds);
                last = now;
                View.ScrollTo(View.VerticalOffset + 97);
                View.EnsureValid();
                work.Add(Stopwatch.GetElapsedTime(now).TotalMilliseconds);
                if (work.Count >= (s_quick ? 120 : 400)) isDone = true;
            }
            CompositionTarget.Rendering += OnFrame;
            while (!isDone) Flush(DispatcherPriority.Background);
            CompositionTarget.Rendering -= OnFrame;
            Report("scroll", kind, size, "work per frame", Samples.Of(work), 16.7);
            Report("scroll", kind, size, "time between frames", Samples.Of(frames));
            Close(tab);
        }
    }

    private static void Searching()
    {
        var tab = s_window.NewTab(Corpus.Create("mixed", s_quick ? 1_000_000 : 10_000_000));
        int size = s_quick ? 1_000_000 : 10_000_000;
        Idle();
        using (var meter = new Meter())
        {
            var matches = new Core.Search.TextSearch(new Core.Search.SearchQuery("important")).FindAll(tab.Session!.Text.ToString());
            Add("search", "mixed", size, $"all {matches.Count} matches", meter.Elapsed, "ms");
        }
        Close(tab);
    }

    private static void Tabs()
    {
        var first = s_window.NewTab(Corpus.Create("markdown", 1_000_000));
        var second = s_window.NewTab(Corpus.Create("chinese", 1_000_000));
        Idle();
        var times = new List<double>();
        for (int i = 0; i < 20; i++)
        {
            long start = Stopwatch.GetTimestamp();
            s_window.Activate(i % 2 == 0 ? first : second);
            Drawn();
            times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            Idle();
        }
        Report("tabs", "switch", 1_000_000, "between two documents", Samples.Of(times), 100);
        Close(first);
        Close(second);
    }

    /// <summary>Hours of work in minutes: writing, pasting, undoing and scrolling must not become slower or need more and more memory.</summary>
    private static void LongSession()
    {
        var tab = s_window.NewTab(Corpus.Create("mixed", 100_000));
        Idle();
        View.Execute(static s => s.MoveTo(s.Text.Length));
        Keys(20);
        double memory = Megabytes();
        Samples? before = null;
        int rounds = s_quick ? 10 : 60;
        string pasted = Corpus.Create("markdown", 20_000);
        for (int i = 0; i < rounds; i++)
        {
            var now = Keys(100);
            before ??= now;
            View.Execute(s => s.Paste(pasted));
            Idle();
            for (int j = 0; j < 20; j++)
            {
                View.ScrollBy(-400);
                Drawn();
            }
            s_window.Commands["edit.undo"].Run();
            Idle();
            View.Execute(static s => s.MoveTo(s.Text.Length));
            Idle();
        }
        Report("session", "start", 100_000, "key to picture", before!);
        // All keys went into one paragraph, which is long by now. Only a short one can be compared with the start.
        Report("session", "end", 100_000, "key to picture in the long paragraph", Keys(100), 16);
        View.Execute(static s => s.Enter());
        Keys(20);
        Report("session", "end", 100_000, "key to picture", Keys(100), 16);
        Add("session", "end", 100_000, "more memory", Megabytes() - memory, "MB");
        Close(tab);
    }

    // ---- Report ------------------------------------------------------------------------------------------------

    private static void Write(string folder, Machine machine)
    {
        Directory.CreateDirectory(folder);
        string name = $"{s_started:yyyy-MM-dd-HHmm}-{(machine.IsWindows ? "windows" : "wine")}{(s_quick ? "-quick" : "")}";
        File.WriteAllText(Path.Combine(folder, name + ".json"), JsonSerializer.Serialize(new { Version = AboutDialog.Version, Date = DateTime.UtcNow, Machine = machine, IsQuick = s_quick, Results = s_results }, new JsonSerializerOptions { WriteIndented = true }));
        var text = new StringBuilder($"# MarkText Revive {AboutDialog.Version}, {DateTime.Now:yyyy-MM-dd HH:mm}\n\n");
        text.Append($"- System: {machine.System}\n- Processor: {machine.Processor}, {machine.Cores} threads\n- Memory: {machine.MemoryGb} GB\n- Graphics: {machine.Graphics}\n- Runtime: {machine.Runtime}\n");
        if (!machine.IsWindows) text.Append("\n**These numbers were not measured on Windows and say nothing certain about it.**\n");
        foreach (var area in s_results.GroupBy(static r => r.Area))
        {
            text.Append($"\n## {area.Key}\n\n| Case | Characters | Metric | Value | Goal |\n| --- | ---: | --- | ---: | --- |\n");
            foreach (var r in area) text.Append($"| {r.Case} | {(r.Characters > 0 ? r.Characters.ToString("N0") : "")} | {r.Metric} | {r.Value:0.0} {r.Unit} | {(r.Goal is { } goal ? $"≤ {goal:0.#} {r.Unit}: {(r.Value <= goal ? "met" : "**missed**")}" : "")} |\n");
        }
        File.WriteAllText(Path.Combine(folder, name + ".md"), text.ToString());
        Console.WriteLine($"\nWritten: {Path.Combine(folder, name)}.md");
    }
}
