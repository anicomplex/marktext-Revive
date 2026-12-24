using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows.Controls;
using MarkText.Revive.Editor;

namespace MarkText.Revive.Shell;

/// <summary>The spelling checker of Windows, with the dictionaries that are installed there. It lives on a thread of its own.</summary>
internal sealed class SpellChecker
{
    private const int MostCached = 20_000;
    private readonly BlockingCollection<Action> _work = [];
    private readonly ConcurrentDictionary<string, IReadOnlyList<(int, int)>?> _results = new();
    private ISpellCheckerFactory? _factory;
    private ISpellChecker? _checker;
    private bool _isStarted, _isNotifying;
    private int _generation;

    /// <summary>Results arrived. The argument says whether earlier ones are no longer true.</summary>
    public event Action<bool>? Changed;

    public bool IsEnabled { get; private set; }

    /// <summary>The command line can turn the checker off whatever the settings say.</summary>
    public bool IsForbidden { get; set; }

    public static string NameOf(string language)
    {
        try { return System.Globalization.CultureInfo.GetCultureInfo(language).NativeName; }
        catch (System.Globalization.CultureNotFoundException) { return language; }
    }

    public void Configure(bool isEnabled, string language)
    {
        IsEnabled = isEnabled &= !IsForbidden;
        _generation++;
        _results.Clear();
        if (isEnabled || _isStarted) Post(() =>
        {
            _checker = null;
            if (!isEnabled) return;
            _factory ??= CreateFactory();
            try { if (_factory is not null && _factory.IsSupported(language) != 0) _checker = _factory.CreateSpellChecker(language); }
            catch (COMException) { }
        });
        Changed?.Invoke(true);
    }

    private static ISpellCheckerFactory? CreateFactory()
    {
        try { return Type.GetTypeFromCLSID(new Guid("7AB36653-1796-484B-BDFA-E74F1DB7C1DC")) is { } type ? Activator.CreateInstance(type) as ISpellCheckerFactory : null; }
        catch (Exception e) when (e is COMException or InvalidCastException or FileNotFoundException) { return null; }
    }

    private void Post(Action action)
    {
        if (!_isStarted)
        {
            _isStarted = true;
            var thread = new Thread(() =>
            {
                foreach (var next in _work.GetConsumingEnumerable())
                {
                    // A broken dictionary must not end the application.
                    try { next(); }
                    catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException) { }
                }
            }) { IsBackground = true, Name = "Spelling", Priority = ThreadPriority.BelowNormal };
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }
        _work.Add(action);
    }

    private T? Ask<T>(Func<T?> question)
    {
        var answer = new TaskCompletionSource<T?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try { answer.SetResult(question()); }
            catch (COMException) { answer.TrySetResult(default); }
        });
        return answer.Task.Wait(TimeSpan.FromSeconds(3)) ? answer.Task.Result : default;
    }

    public IReadOnlyList<(int Start, int Length)>? Check(string text)
    {
        if (_results.TryGetValue(text, out var known)) return known;
        if (_results.Count > MostCached) _results.Clear();
        _results[text] = null;
        int generation = _generation;
        var dispatcher = Application.Current.Dispatcher;
        Post(() =>
        {
            if (generation != _generation) return;
            var found = new List<(int, int)>();
            if (_checker is not null)
                for (var errors = _checker.Check(text); errors.Next(out var error) == 0 && error is not null;) found.Add(((int)error.StartIndex, (int)error.Length));
            _results[text] = found;
            if (_isNotifying) return;
            _isNotifying = true;
            dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
            {
                _isNotifying = false;
                Changed?.Invoke(false);
            });
        });
        return null;
    }

    public List<string> Languages() => Ask(() => (_factory ??= CreateFactory()) is { } factory ? Read(factory.SupportedLanguages) : []) ?? [];
    public List<string> Suggest(string word) => Ask(() => _checker is null ? [] : Read(_checker.Suggest(word))) ?? [];

    private void Learn(Action<ISpellChecker> action)
    {
        Post(() =>
        {
            if (_checker is not null) action(_checker);
        });
        _generation++;
        _results.Clear();
        Changed?.Invoke(true);
    }

    public void Add(string word) => Learn(c => c.Add(word));
    public void Ignore(string word) => Learn(c => c.Ignore(word));

    private static List<string> Read(IEnumString strings)
    {
        var result = new List<string>();
        var buffer = new string[1];
        while (strings.Next(1, buffer, IntPtr.Zero) == 0) result.Add(buffer[0]);
        return result;
    }

    /// <summary>Suggestions for the word at an offset, to put at the top of the context menu.</summary>
    public IEnumerable<Control> MenuItems(MainWindow window, EditorView view, int offset)
    {
        if (!IsEnabled || view.Session.IsReadOnly || view.MisspellingAt(offset) is not { } wrong) yield break;
        foreach (string suggestion in Suggest(wrong.Word).Take(6))
        {
            var item = Ui.MenuItem(suggestion, () => view.Execute(s => s.ReplaceRange(wrong.Start, wrong.End, suggestion)));
            item.FontWeight = FontWeights.SemiBold;
            yield return item;
        }
        yield return Ui.MenuItem(window.Services["contextMenu.addToDictionary"], () => Add(wrong.Word), "plus");
        yield return Ui.MenuItem(window.Services["revive.ignoreWord"], () => Ignore(wrong.Word));
        yield return new Separator { Style = (Style)window.FindResource(MenuItem.SeparatorStyleKey) };
    }

    [ComImport, Guid("8E018A9D-2415-4677-BF08-794EA61F94BB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellCheckerFactory
    {
        IEnumString SupportedLanguages { get; }
        int IsSupported([MarshalAs(UnmanagedType.LPWStr)] string language);
        ISpellChecker CreateSpellChecker([MarshalAs(UnmanagedType.LPWStr)] string language);
    }

    [ComImport, Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellChecker
    {
        string LanguageTag { [return: MarshalAs(UnmanagedType.LPWStr)] get; }
        IEnumSpellingError Check([MarshalAs(UnmanagedType.LPWStr)] string text);
        IEnumString Suggest([MarshalAs(UnmanagedType.LPWStr)] string word);
        void Add([MarshalAs(UnmanagedType.LPWStr)] string word);
        void Ignore([MarshalAs(UnmanagedType.LPWStr)] string word);
    }

    [ComImport, Guid("803E3BD4-2828-4410-8290-418D1D73C762"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumSpellingError
    {
        [PreserveSig] int Next(out ISpellingError? error);
    }

    [ComImport, Guid("B7C82D61-FBE8-4B47-9B27-6C0D2E0DE0A3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellingError
    {
        uint StartIndex { get; }
        uint Length { get; }
    }
}
