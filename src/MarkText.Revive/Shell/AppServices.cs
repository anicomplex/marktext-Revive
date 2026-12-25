using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MarkText.Revive.Core.IO;
using MarkText.Revive.Editor;
using Microsoft.Win32;

namespace MarkText.Revive.Shell;

/// <summary>What all windows of the application share: settings, translations, the theme and the lists on disk.</summary>
internal sealed class AppServices
{
    private readonly DispatcherTimer _sessionTimer;
    private bool _followsSystem;

    /// <param name="isSafe">Start with the defaults and leave the files of the user alone.</param>
    public AppServices(string dataFolder, bool isSafe = false, bool hasNoSpelling = false)
    {
        DataFolder = dataFolder;
        Spelling.IsForbidden = hasNoSpelling;
        string? preferences = isSafe ? null : Path.Combine(dataFolder, "preferences.json"), keybindings = isSafe ? null : Path.Combine(dataFolder, "keybindings.json");
        bool isFirstRun = preferences is not null && !File.Exists(preferences);
        Preferences = new Preferences(preferences);
        Keybindings = new Keybindings(keybindings);
        if (isFirstRun) ImportOriginal();
        Texts = new Localization(Preferences.String("language"));
        Sessions = new SessionStore(dataFolder);
        History = new HistoryStore(Path.Combine(dataFolder, "history"));
        Recent = new RecentList(Path.Combine(dataFolder, "recent.json"));
        Editor = new EditorServices { Text = key => Texts[key] };
        Presets = new Core.Export.ExportPresets(Path.Combine(dataFolder, "export-presets.json"));
        Themes = new ThemeFolder(Path.Combine(dataFolder, "themes"));
        Theme = Theme.Get("light");
        Spelling.Changed += RefreshSpelling;
        ApplyPreferences(null);
        Preferences.Changed += ApplyPreferences;
        _sessionTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => SaveSession(), Dispatcher.CurrentDispatcher) { IsEnabled = false };
    }

    public static AppServices Current { get; set; } = null!;

    public string DataFolder { get; }
    public Preferences Preferences { get; }
    public Keybindings Keybindings { get; }
    public Localization Texts { get; private set; }
    public SessionStore Sessions { get; }
    public HistoryStore History { get; }
    public RecentList Recent { get; }
    public ThemeFolder Themes { get; }
    public Core.Export.ExportPresets Presets { get; }
    public EditorServices Editor { get; }
    public Theme Theme { get; private set; }
    public List<MainWindow> Windows { get; } = [];
    public SpellChecker Spelling { get; } = new();

    /// <summary>Raised after the colors changed, for what does not follow the resources by itself.</summary>
    public event Action? ThemeChanged;
    public event Action? LanguageChanged;

    public string this[string key] => Texts[key];

    /// <summary>Takes over the settings of the Electron version the first time this one runs.</summary>
    private void ImportOriginal()
    {
        string original = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "marktext");
        if (string.Equals(original, DataFolder, StringComparison.OrdinalIgnoreCase)) return;
        bool isKnown = Preferences.ImportFrom(Path.Combine(original, "preferences.json"));
        Preferences.ImportFrom(Path.Combine(original, "dataCenter.json"), "imageFolderPath", "currentUploader");
        Keybindings.ImportFrom(Path.Combine(original, "keybindings.json"));
        if (!isKnown) Preferences.Set("language", Localization.SystemLanguage());
        Preferences.Save();
    }

    private static bool IsSystemDark()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is 0;
    }

    private void ApplyPreferences(string? key)
    {
        if (key is null or "language" && Texts is not null && Texts.Language != Preferences.String("language"))
        {
            Texts = new Localization(Preferences.String("language"));
            LanguageChanged?.Invoke();
        }
        if (key is null or "loadRemoteImages") Editor.Images.LoadsRemote = Preferences.Is("loadRemoteImages");
        if (key is null or "plantumlServer") Editor.Diagrams.PlantUmlServer = Preferences.String("plantumlServer");
        if (key is null or "theme" or "followSystemTheme" or "lightModeTheme" or "darkModeTheme" or "customCss") ApplyTheme();
        if (key is null or "spellcheckerNoUnderline" or "spellcheckerEnabled")
        {
            Editor.Misspellings = Preferences.Is("spellcheckerEnabled") && !Spelling.IsForbidden && !Preferences.Is("spellcheckerNoUnderline") ? Spelling.Check : null;
            RefreshSpelling(true);
        }
        if (key is null or "spellcheckerEnabled" or "spellcheckerLanguage") Spelling.Configure(Preferences.Is("spellcheckerEnabled"), Preferences.String("spellcheckerLanguage"));
        bool follows = Preferences.Is("followSystemTheme");
        if (follows == _followsSystem) return;
        _followsSystem = follows;
        if (follows) SystemEvents.UserPreferenceChanged += OnSystemChanged;
        else SystemEvents.UserPreferenceChanged -= OnSystemChanged;
    }

    private void RefreshSpelling(bool forget)
    {
        foreach (var tab in Windows.SelectMany(static w => w.Tabs)) tab.View?.RefreshSpelling(forget);
    }

    private void OnSystemChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General) Application.Current?.Dispatcher.BeginInvoke(ApplyTheme);
    }

    private void ApplyTheme()
    {
        string id = Preferences.Is("followSystemTheme") ? Preferences.String(IsSystemDark() ? "darkModeTheme" : "lightModeTheme") : Preferences.String("theme");
        Theme = ThemeOf(id);
        _themeTime = Themes.TimeOf(id);
        if (Application.Current is { } app) Fill(app.Resources, Theme);
        ThemeChanged?.Invoke();
    }

    private DateTime _themeTime;

    /// <summary>A theme by its name. One that is gone, or cannot be read, is replaced by the standard one.</summary>
    /// <param name="isPaper">Whether it is for an export, where neither the changes of the user nor rules for the screen apply.</param>
    public Theme ThemeOf(string id, bool isPaper = false)
    {
        string custom = isPaper ? "" : Preferences.String("customCss");
        if (!id.StartsWith(Theme.TyporaPrefix, StringComparison.Ordinal)) return Theme.Get(id, custom);
        try
        {
            if (Themes.FileOf(id) is { } file)
            {
                var theme = Theme.FromTypora(id, file, custom, isPaper);
                return isPaper ? theme.With(theme.Style! with { IsFixed = true }) : theme;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return Theme.Get("light", custom);
    }

    /// <summary>Reads the theme again when its file has changed, so that its author sees what a change does.</summary>
    public void CheckTheme()
    {
        if (Theme.Id.StartsWith(Theme.TyporaPrefix, StringComparison.Ordinal) && Themes.TimeOf(Theme.Id) != _themeTime) ApplyTheme();
    }

    /// <summary>Makes the colors of a theme available to the control templates under the names of the style sheets.</summary>
    public static void Fill(ResourceDictionary resources, Theme theme)
    {
        // Menus and tooltips are windows of their own and inherit nothing.
        resources["UiFont"] = Fonts.Interface;
        foreach (string name in (string[])["editorBgColor", "editorColor", "editorColor04", "editorColor10", "editorColor30", "editorColor50", "editorColor60", "editorColor80", "themeColor", "themeColor20", "floatBgColor", "floatHoverColor",
            "floatBorderColor", "floatFontColor", "itemBgColor", "inputBgColor", "iconColor", "sideBarBgColor", "sideBarColor", "sideBarIconColor", "sideBarTitleColor", "sideBarTextColor", "sideBarItemHoverBgColor", "buttonBgColor",
            "buttonBgColorHover", "buttonFontColor", "deleteColor", "highlightThemeColor", "tableBorderColor", "maskColor"]) Set(name, theme[name]);
        var over = theme["floatBgColor"].Over(theme.Background);
        Set("floatBgColor", over);
        // A window with Mica has its own values for these two.
        Set("frameBgColor", theme.Background);
        Set("frameSideBgColor", theme["sideBarBgColor"]);
        Set("hover", theme["editorColor"].WithAlpha(0.08));
        Set("line", theme["editorColor"].WithAlpha(0.1));
        Set("buttonLine", theme["editorColor"].WithAlpha(0.18));
        Set("onThemeColor", theme["themeColor"].Luminance > 0.62 ? new Rgba(20, 20, 20) : new Rgba(255, 255, 255));

        void Set(string name, Rgba color)
        {
            var brush = new SolidColorBrush(Color.FromArgb(color.A, color.R, color.G, color.B));
            brush.Freeze();
            resources[name] = brush;
        }
    }

    // ---- History -----------------------------------------------------------------------------------------------

    public Task CleanHistory()
    {
        var (days, most) = (Preferences.Int("historyDays"), Math.Max(10L, Preferences.Int("historyMegabytes")) << 20);
        return History.Enqueue(() => History.Clean(DateTime.UtcNow, days, most));
    }

    // ---- Session -----------------------------------------------------------------------------------------------

    /// <summary>Writes the open tabs a moment later, so that a series of changes costs one write.</summary>
    public void SessionChanged()
    {
        if (!_sessionTimer.IsEnabled) _sessionTimer.Start();
    }

    public void SaveSession(MainWindow? closing = null)
    {
        _sessionTimer.Stop();
        // The last window that closes is the state to come back to.
        var windows = Windows.Where(w => w != closing || Windows.Count == 1).Select(static w => w.Describe()).ToList();
        try { Sessions.Save(windows); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Windows.FirstOrDefault()?.Notify(this["sideBar.tree.sessionSaveFailed"], isError: true); }
    }

    public static BitmapFrame AppIcon => field ??= BitmapFrame.Create(new Uri("pack://application:,,,/MarkTextRevive;component/icon.ico"));
}
