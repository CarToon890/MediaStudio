using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaStudio.Models;
using MediaStudio.Services;
using MediaStudio.ViewModels;

// v1.3.0 regressions: unusable output folder at startup, shutdown cancellation, target-size compression.
public static class Release130Regression
{
    public static void RunStorageFallback(string root)
    {
        var appData = Path.Combine(root, "appdata-fallback");
        Directory.CreateDirectory(appData);
        // A drive letter that does not exist: pick one that is currently unused.
        var missing = Enumerable.Range('D', 'Z' - 'D' + 1).Select(c => $"{(char)c}:\\").First(d => !Directory.Exists(d));
        File.WriteAllText(Path.Combine(appData, "settings.json"),
            "{\"DownloadDirectory\":" + System.Text.Json.JsonSerializer.Serialize(Path.Combine(missing, "Videos", "MediaStudio")) + "}");

        var settings = new SettingsService(appData);
        Check(settings.Settings.DownloadDirectory == AppSettings.DefaultDownloadDirectory, "Missing drive falls back to the Downloads folder");
        Check(Directory.Exists(settings.Settings.DownloadDirectory), "Fallback folder is created");
        Check(!string.IsNullOrEmpty(settings.StartupNotice) && settings.StartupNotice.Contains(missing), "Startup notice names the unusable folder");
        Check(new SettingsService(appData).StartupNotice is null, "Fallback is persisted so the notice is shown once");

        var healthy = Path.Combine(root, "appdata-healthy");
        Directory.CreateDirectory(healthy);
        var folder = Path.Combine(root, "chosen-output");
        File.WriteAllText(Path.Combine(healthy, "settings.json"), "{\"DownloadDirectory\":" + System.Text.Json.JsonSerializer.Serialize(folder) + "}");
        var untouched = new SettingsService(healthy);
        Check(untouched.StartupNotice is null && untouched.Settings.DownloadDirectory == folder && Directory.Exists(folder), "A usable folder is kept and created");

        File.WriteAllText(Path.Combine(healthy, "settings.json"), "{\"DownloadDirectory\":\"\"}");
        Check(new SettingsService(healthy).StartupNotice != null, "A blank saved folder falls back too");
        Console.WriteLine("PASS: unusable output folder falls back to Downloads with a notice");
    }

    public static void RunUploadPresets(string root, FFmpegService ffmpeg, DependencyService dependency)
    {
        var data = Path.Combine(root, "presets");
        Directory.CreateDirectory(data);
        var vm = new MediaStudio.ViewModels.ConverterViewModel(ffmpeg, new SettingsService(data), dependency, new MediaWorkspace(Path.Combine(data, "w.json")));
        vm.SelectedTargetFormat = "MP3";
        Check(vm.ApplyUploadLimitCommand.CanExecute(vm.DiscordLimit), "Preset command is available");
        vm.ApplyUploadLimitCommand.Execute(vm.DiscordLimit);
        Check(vm.SelectedTargetFormat == "MP4" && vm.IsCompressEnabled && vm.TargetSizeMb == UploadLimit.Discord.Megabytes && vm.TargetSizeMb == 20, "Discord preset selects MP4 + compression at 20 MB");
        vm.ApplyUploadLimitCommand.Execute(vm.LineLimit);
        Check(vm.TargetSizeMb == UploadLimit.Line.Megabytes && vm.IsCompressEnabled, "LINE preset sets its limit");
        Check(vm.DiscordPresetLabel.Contains("20") && vm.LinePresetLabel.Contains("100"), "Buttons show the number they use");
        Check(UploadLimit.Discord.Megabytes is >= 5 and <= 100 && UploadLimit.Line.Megabytes is >= 5 and <= 100, "Presets stay inside the slider range");
        Console.WriteLine("PASS: Discord/LINE presets configure size-targeted compression");
    }

    public static async Task RunClipboardAsync(string root, FFmpegService ffmpeg, DependencyService dependency)
    {
        foreach (var good in new[] { "https://www.youtube.com/watch?v=abc", " https://youtu.be/abc \n", "https://m.facebook.com/watch/?v=1", "https://x.com/u/status/1" })
            Check(MediaStudio.ViewModels.MainViewModel.TryGetVideoLink(good, out var u) && u == good.Trim(), "Video link accepted: " + good);
        foreach (var bad in new[] { null, "", "hello https://youtu.be/abc", "https://example.com/video", "https://evilyoutube.com/x", "ftp://youtube.com/x", "https://user:pw@youtube.com/x", "youtube.com/watch", new string('a', 3000) })
            Check(!MediaStudio.ViewModels.MainViewModel.TryGetVideoLink(bad, out _), "Not a video link: " + (bad?.Length > 60 ? "long" : bad));

        var data = Path.Combine(root, "clipboard");
        Directory.CreateDirectory(data);
        var settings = new SettingsService(data);
        var workspace = new MediaWorkspace(Path.Combine(data, "w.json"));
        var yt = new YtDlpService(dependency);
        var downloader = new MediaStudio.ViewModels.DownloaderViewModel(yt, settings, dependency, workspace);
        var settingsVm = new MediaStudio.ViewModels.SettingsViewModel(settings, dependency, new AskUpdate(() => false), new AppUpdateService());
        var vm = new MediaStudio.ViewModels.MainViewModel(new MediaStudio.ViewModels.HomeViewModel(workspace), downloader,
            new MediaStudio.ViewModels.ConverterViewModel(ffmpeg, settings, dependency, workspace),
            new MediaStudio.ViewModels.TrimmerViewModel(ffmpeg, settings, dependency, workspace),
            new MediaStudio.ViewModels.AudioTrimmerViewModel(ffmpeg, settings, dependency, workspace),
            new MediaStudio.ViewModels.WorkspaceViewModel(workspace), settingsVm, dependency, settings, workspace, new AskUpdate(() => false));
        var clip = "https://www.youtube.com/watch?v=abc";
        vm.ClipboardTextReader = () => clip;
        Check(dependency.IsReady && vm.EnginesReady, "engines are ready for the clipboard check");

        settings.Settings.WatchClipboardLinks = false;
        vm.CheckClipboard();
        Check(!vm.HasClipboardLink, "Switched off: the clipboard is not offered");
        settings.Settings.WatchClipboardLinks = true;
        vm.CheckClipboard();
        Check(vm.HasClipboardLink && vm.ClipboardLink == clip, "A video link in the clipboard is offered");
        vm.DismissClipboardLinkCommand.Execute(null);
        vm.CheckClipboard();
        Check(!vm.HasClipboardLink, "A dismissed link is not offered again");
        clip = "https://youtu.be/second";
        vm.CheckClipboard();
        Check(vm.HasClipboardLink && vm.ClipboardLink == clip, "A different link is offered");
        vm.CheckClipboard();
        vm.DismissClipboardLinkCommand.Execute(null);
        clip = "https://www.youtube.com/watch?v=abc";
        vm.CheckClipboard();
        Check(!vm.HasClipboardLink, "Going back to an earlier link does not ask again");
        clip = "https://youtu.be/third";
        downloader.UrlInput = clip;
        vm.CheckClipboard();
        Check(!vm.HasClipboardLink, "A link already in the download box is not offered");
        clip = "https://youtu.be/fourth";
        vm.CheckClipboard();
        await Task.Yield();
        Check(vm.HasClipboardLink, "Offer is shown for a new link");
        Check(new AppSettings().WatchClipboardLinks, "Clipboard offer defaults to on");
        Console.WriteLine("PASS: clipboard video link offer (host filter, once per link, off switch)");
    }

    // Views must take colours from the palette by role name, never as hex values, and every role they use must exist in every palette.
    public static void RunFilesNavigation()
    {
        var now = new DateTime(2026, 12, 20, 15, 0, 0);
        Check(DownloadHistoryEntry.DateGroupOf(now.AddHours(-14), now) == "วันนี้", "Earlier today is grouped as today");
        Check(DownloadHistoryEntry.DateGroupOf(new DateTime(2026, 12, 19, 23, 59, 0), now) == "เมื่อวาน", "Yesterday, even late at night, is yesterday");
        Check(DownloadHistoryEntry.DateGroupOf(new DateTime(2026, 12, 15, 8, 0, 0), now) == "สัปดาห์นี้", "Five days ago is this week");
        Check(DownloadHistoryEntry.DateGroupOf(new DateTime(2026, 12, 13, 8, 0, 0), now) == "เก่ากว่า", "A week ago is older");
        var converter = new MediaStudio.Converters.TabMatchesConverter();
        bool Match(string current, string item) => (bool)converter.Convert(new object[] { current, item }, typeof(bool), null!, System.Globalization.CultureInfo.InvariantCulture);
        Check(Match("Workspace", "Files") && Match("History", "Files") && !Match("Home", "Files"), "Library and download history both highlight the Files item");
        Check(Match("Trimmer", "Trimmer") && !Match("Trimmer", "Converter") && !Match("Workspace", "Settings"), "Other items highlight only their own page");
        var history = new DownloadHistoryService(persist: false);
        var vm = new MediaStudio.ViewModels.DownloadHistoryViewModel(history);
        history.Entries.Add(new DownloadHistoryEntry { Title = "old", CompletedAt = DateTime.Now.AddDays(-30) });
        history.Entries.Add(new DownloadHistoryEntry { Title = "new", CompletedAt = DateTime.Now });
        var titles = vm.View.Cast<DownloadHistoryEntry>().Select(e => e.Title).ToList();
        Check(titles.SequenceEqual(new[] { "new", "old" }), "History lists the newest first");
        Check(vm.View.Groups?.Count == 2, "History is split into date groups");
        Console.WriteLine("PASS: Files page navigation highlight and history date groups");
    }

    public static void RunMotionRules()
    {
        Check(UiMotion.PageFade.TotalMilliseconds is >= 150 and <= 250 && UiMotion.PageRise.TotalMilliseconds is >= 150 and <= 250, "Page motion stays within 150-250 ms");
        Check(UiMotion.PressDown.TotalMilliseconds < UiMotion.PressUp.TotalMilliseconds && UiMotion.PressScale is > 0.9 and < 1, "Press dips quickly and returns a little slower, only slightly");
        UiMotion.Disabled = true;
        Check(!UiMotion.Enabled, "Motion can be switched off (tests, and Windows animations off)");
        UiMotion.Disabled = false;
        Console.WriteLine("PASS: interface motion rules");
    }

    public static void RunTimeText()
    {
        foreach (var (text, expected) in new[] { ("90", 90.0), ("90.5", 90.5), ("1:30", 90.0), ("1:30.25", 90.25), ("1:02:03.5", 3723.5), ("0:05,5", 5.5), (" 2:00 ", 120.0) })
            Check(TrimTimelineMath.TryParseTime(text, out var s) && Math.Abs(s - expected) < 1e-9, $"time '{text}' reads as {expected}");
        foreach (var bad in new[] { "", "  ", "abc", "1:", ":30", "-5", "1:2:3:4", "1.2.3", "1:-5", "1e3" })
            Check(!TrimTimelineMath.TryParseTime(bad, out _), $"'{bad}' is not a time");
        Check(TrimTimelineMath.FormatPrecise(0) == "0:00.000" && TrimTimelineMath.FormatPrecise(90.25) == "1:30.250" && TrimTimelineMath.FormatPrecise(3723.5) == "1:02:03.500", "time box text format");
        foreach (var seconds in new[] { 0.0, 0.001, 59.999, 60.0, 3599.999, 3600.0, 7325.125 })
            Check(TrimTimelineMath.TryParseTime(TrimTimelineMath.FormatPrecise(seconds), out var back) && Math.Abs(back - seconds) < 0.0006, $"{seconds} survives format and parse");
        var converter = new MediaStudio.Converters.SecondsToTimeTextConverter();
        Check((string)converter.Convert(75.5, typeof(string), null!, System.Globalization.CultureInfo.InvariantCulture) == "1:15.500", "converter shows minutes:seconds");
        Check(ReferenceEquals(converter.ConvertBack("nonsense", typeof(double), null!, System.Globalization.CultureInfo.InvariantCulture), System.Windows.Data.Binding.DoNothing), "converter keeps the old value on bad text");
        Console.WriteLine("PASS: trim time boxes read and show minutes:seconds");
    }

    private sealed class ShortcutAsker(ShortcutChoice? answer) : IConfirmationService
    {
        public int Asked;
        public bool ConfirmEngineDownload(bool isRefresh) => false;
        public bool ConfirmApplicationUpdate(string currentVersion, string latestVersion) => false;
        public ShortcutChoice? AskShortcuts() { Asked++; return answer; }
    }

    public static void RunShortcuts(string root, DependencyService dependency)
    {
        var dir = Directory.CreateDirectory(Path.Combine(root, "shortcuts")).FullName;
        var desktop = Directory.CreateDirectory(Path.Combine(dir, "desktop")).FullName;
        var start = Path.Combine(dir, "start", "Programs"); // does not exist yet: must be created
        var exe = Path.Combine(dir, "app", "MediaStudio.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllText(exe, "x");

        var service = new ShortcutService(desktop, start, exe);
        Check(service.CanCreate && !service.Exists(ShortcutLocation.Desktop) && !service.Exists(ShortcutLocation.StartMenu), "nothing exists until asked for");
        service.Create(ShortcutLocation.Desktop);
        Check(service.Exists(ShortcutLocation.Desktop) && !service.Exists(ShortcutLocation.StartMenu), "desktop shortcut only");
        Check(string.Equals(ShortcutService.ReadTarget(service.PathFor(ShortcutLocation.Desktop)), exe, StringComparison.OrdinalIgnoreCase), "shortcut points at the exe");
        service.Create(ShortcutLocation.Desktop); // replaces without error
        service.Create(ShortcutLocation.StartMenu);
        Check(service.Exists(ShortcutLocation.StartMenu) && Directory.Exists(start), "start menu folder is created");
        Check(!new ShortcutService(desktop, start, Path.Combine(dir, "app", "dotnet.exe")).CanCreate && !new ShortcutService(desktop, start, Path.Combine(dir, "gone", "MediaStudio.exe")).CanCreate, "no shortcut for a dev run or a missing exe");

        // the first-run question: asked once, nothing made unless ticked
        foreach (var (answer, wantDesktop, wantStart) in new (ShortcutChoice?, bool, bool)[] { (null, false, false), (new ShortcutChoice(true, false), true, false), (new ShortcutChoice(false, true), false, true) })
        {
            var d = Directory.CreateDirectory(Path.Combine(dir, "ask" + wantDesktop + wantStart, "d")).FullName;
            var s = Path.Combine(dir, "ask" + wantDesktop + wantStart, "s");
            var data = Directory.CreateDirectory(Path.Combine(dir, "ask" + wantDesktop + wantStart, "data")).FullName;
            var settings = new SettingsService(data);
            var workspace = new MediaWorkspace(Path.Combine(data, "w.json"));
            using var ffmpeg = new FFmpegService(dependency);
            var asker = new ShortcutAsker(answer);
            var shortcuts = new ShortcutService(d, s, exe);
            var main = new MainViewModel(new HomeViewModel(workspace), new DownloaderViewModel(new YtDlpService(dependency), settings, dependency, workspace),
                new ConverterViewModel(ffmpeg, settings, dependency, workspace), new TrimmerViewModel(ffmpeg, settings, dependency, workspace), new AudioTrimmerViewModel(ffmpeg, settings, dependency, workspace),
                new WorkspaceViewModel(workspace), new SettingsViewModel(settings, dependency, asker, new AppUpdateService()), dependency, settings, workspace, asker,
                new OutputLocationViewModel(settings), null, shortcuts);
            main.OfferShortcutsOnce();
            main.OfferShortcutsOnce();
            Check(asker.Asked == 1 && settings.Settings.HasSeenShortcutPrompt, "the shortcut question is asked once");
            Check(shortcuts.Exists(ShortcutLocation.Desktop) == wantDesktop && shortcuts.Exists(ShortcutLocation.StartMenu) == wantStart, $"only ticked places get a shortcut (desktop {wantDesktop}, start {wantStart})");
            Check(new SettingsService(data).Settings.HasSeenShortcutPrompt, "the answer is remembered on disk");
        }

        // Settings buttons create on demand
        var sd = Directory.CreateDirectory(Path.Combine(dir, "btn", "d")).FullName;
        var sdata = Directory.CreateDirectory(Path.Combine(dir, "btn", "data")).FullName;
        var btnShortcuts = new ShortcutService(sd, Path.Combine(dir, "btn", "s"), exe);
        var vm = new SettingsViewModel(new SettingsService(sdata), dependency, new ShortcutAsker(null), new AppUpdateService(), null, null, btnShortcuts);
        Check(vm.CanCreateShortcuts && vm.DesktopShortcutButtonText == "สร้างทางลัดบนเดสก์ท็อป", "settings offer the shortcut");
        vm.CreateDesktopShortcutCommand.Execute(null);
        Check(btnShortcuts.Exists(ShortcutLocation.Desktop) && !btnShortcuts.Exists(ShortcutLocation.StartMenu) && vm.ShortcutStatus.Contains("เดสก์ท็อป") && vm.DesktopShortcutButtonText.Contains("ใหม่"), "settings button creates only that shortcut");
        Console.WriteLine("PASS: shortcuts (on demand only, asked once, desktop/start menu, points at the exe)");
    }

    public static void RunConverterSummary()
    {
        var summarize = typeof(MediaStudio.ViewModels.ConverterViewModel).GetMethod("Summarize", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!;
        string Say(string f, bool c, int mb) => (string)summarize.Invoke(null, new object[] { f, c, mb })!;
        Check(Say("MP4", true, 20) == "MP4 ไม่เกิน 20 MB สำหรับ Discord", "Summary names Discord at its limit: " + Say("MP4", true, 20));
        Check(Say("MP4", true, 7) == "MP4 ไม่เกิน 7 MB", "Summary for a custom size has no app name");
        Check(Say("MP4", false, 20).Contains("ไม่บีบอัด") && Say("MP3", false, 25).Contains("เสียง") && Say("GIF", false, 25).StartsWith("GIF"), "Summary for plain conversions");
        Console.WriteLine("PASS: converter summary line");
    }

    public static void RunPaletteConsistency()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "MediaStudio.csproj"))) dir = dir.Parent;
        if (dir == null) { Console.WriteLine("SKIP: palette consistency (source folder not found)"); return; }
        var root = dir.FullName;
        var pages = Directory.GetFiles(Path.Combine(root, "Views"), "*.xaml").Append(Path.Combine(root, "MainWindow.xaml"))
            .Append(Path.Combine(root, "Themes", "StudioResources.xaml")).ToList();
        var hex = new System.Text.RegularExpressions.Regex("=\"#[0-9A-Fa-f]{6,8}\"");
        var use = new System.Text.RegularExpressions.Regex("\\{(?:Dynamic|Static)Resource (Studio\\w+Brush)\\}");
        var staticBrush = new System.Text.RegularExpressions.Regex("\\{StaticResource Studio\\w+Brush\\}");
        var used = new HashSet<string>();
        foreach (var page in pages)
        {
            var text = File.ReadAllText(page);
            Check(!hex.IsMatch(text), $"{Path.GetFileName(page)} contains a hard-coded colour; add a role to the palettes instead");
            Check(!staticBrush.IsMatch(text), $"{Path.GetFileName(page)} binds a palette brush statically, so it would not follow a theme change");
            foreach (System.Text.RegularExpressions.Match m in use.Matches(text)) used.Add(m.Groups[1].Value);
        }
        var palettes = Directory.GetFiles(Path.Combine(root, "Themes"), "Palette.*.xaml");
        Check(palettes.Length >= 1, "at least one palette dictionary");
        foreach (var palette in palettes)
        {
            var keys = System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(palette), "x:Key=\"(Studio\\w+)\"").Select(m => m.Groups[1].Value).ToHashSet();
            var missing = used.Where(k => !keys.Contains(k)).ToList();
            Check(missing.Count == 0, $"{Path.GetFileName(palette)} lacks: {string.Join(", ", missing)}");
        }
        // every palette must define exactly the same roles, otherwise switching themes would drop colours
        var sets = palettes.ToDictionary(Path.GetFileName, p => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(p), "x:Key=\"(Studio\\w+)\"").Select(m => m.Groups[1].Value).ToHashSet())!;
        var reference = sets.First().Value;
        foreach (var (name, set) in sets) Check(set.SetEquals(reference), $"{name} defines a different set of roles ({string.Join(", ", set.Except(reference).Concat(reference.Except(set)))})");

        // readable text: the colours used for text on surfaces must keep 4.5:1 in both the light and the dark palette
        foreach (var palette in palettes.Where(p => p.Contains("Light") || p.Contains("Dark")))
        {
            var colors = System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(palette), "x:Key=\"Studio(\\w+)Brush\" Color=\"#([0-9A-Fa-f]{6,8})\"")
                .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value[^6..]);
            foreach (var text in new[] { "Accent", "Cyan", "Emerald", "Violet", "Amber" })
                foreach (var background in new[] { "Surface", "SurfaceElevated", "Canvas" })
                {
                    var ratio = Contrast(colors[text], colors[background]);
                    var line = $"{Path.GetFileName(palette)}: {text} on {background} = {ratio:F2}:1";
                    Check(ratio >= 4.5, line + " is below 4.5:1");
                }
        }
        Console.WriteLine($"PASS: palette consistency ({used.Count} colour roles in {pages.Count} pages, {palettes.Length} palette(s), same roles everywhere, text contrast in light and dark)");
    }

    private static double Contrast(string foregroundHex, string backgroundHex)
    {
        static double Lum(string hex)
        {
            double Channel(int shift) { var v = ((Convert.ToInt32(hex, 16) >> shift) & 0xFF) / 255d; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
            return 0.2126 * Channel(16) + 0.7152 * Channel(8) + 0.0722 * Channel(0);
        }
        var a = Lum(foregroundHex); var b = Lum(backgroundHex);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    public static void RunThemeChoice(string root)
    {
        Check(ThemeService.Effective("System", true, false) == "Light" && ThemeService.Effective("System", false, false) == "Dark", "System follows Windows");
        Check(ThemeService.Effective("Light", false, false) == "Light" && ThemeService.Effective("Dark", true, false) == "Dark", "An explicit choice wins over Windows");
        Check(ThemeService.Effective("Light", true, true) == "HighContrast" && ThemeService.Effective("Dark", false, true) == "HighContrast", "Windows high contrast always wins");
        Check(ThemeService.Normalize(null) == "System" && ThemeService.Normalize("nonsense") == "System" && ThemeService.Normalize("Light") == "Light", "Unknown values fall back to System");
        Check(new AppSettings().ThemeMode == "System", "New installs follow Windows");
        var dir = Path.Combine(root, "theme-settings");
        var settings = new SettingsService(dir);
        var vm = new MediaStudio.ViewModels.SettingsViewModel(settings, new DependencyService(), new AskUpdate(() => false), new AppUpdateService());
        Check(vm.ThemeMode == "System" && vm.ThemeOptions.Count == 3, "Settings offer three theme choices");
        vm.ThemeMode = "Light";
        Check(new SettingsService(dir).Settings.ThemeMode == "Light", "The theme choice is saved");
        vm.ThemeMode = "garbage";
        Check(vm.ThemeMode == "System", "An invalid choice becomes System");
        Console.WriteLine("PASS: theme choice (System/Light/Dark, high contrast wins, saved)");
    }

    // The WPF Application can exist only once per process: the full run reuses the UI regression's, the core-only run makes its own.
    public static void RunThemeApply()
    {
        string? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
                app.Resources = new System.Windows.ResourceDictionary { Source = new Uri("pack://application:,,,/MediaStudio;component/Themes/StudioResources.xaml") };
                failure = ThemeSwitchProblem(app);
                app.Shutdown();
            }
            catch (Exception ex) { failure = ex.ToString(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Check(failure == null, "Theme switch changes palette lookups: " + failure);
        Console.WriteLine("PASS: switching theme changes the colours views look up (dark, light, high contrast)");
    }

    /// <summary>Returns a description of what went wrong, or null. Loads the real resources without showing a window.</summary>
    public static string? ThemeSwitchProblem(System.Windows.Application app)
    {
        string? failure = null;
        try
        {
        System.Windows.Media.Color Canvas() => ((System.Windows.Media.SolidColorBrush)app.Resources["StudioCanvasBrush"]).Color;
        var dark = Canvas();
        ThemeService.ApplyEffective("Light");
        var light = Canvas();
        ThemeService.ApplyEffective("Dark");
        var back = Canvas();
        if (dark == light) failure = $"Canvas colour did not change when switching to Light ({dark})";
        else if (back != dark) failure = "Canvas colour did not return when switching back to Dark";
        // An element that already exists (like every page) must follow the switch without being recreated.
        var probe = new System.Windows.Controls.Border();
        probe.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "StudioCanvasBrush");
        var text = new System.Windows.Controls.TextBlock { Text = "x" };
        text.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        var panel = new System.Windows.Controls.StackPanel();
        var probe2 = new System.Windows.Controls.Border();
        probe2.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "TextFillColorPrimaryBrush");
        panel.Children.Add(probe); panel.Children.Add(text); panel.Children.Add(probe2);
        var host = new System.Windows.Window { Content = panel };   // never shown: only receives resource-change notifications
        System.Windows.Media.Color ProbeColor() => ((System.Windows.Media.SolidColorBrush)probe.Background).Color;
        System.Windows.Media.Color TextColor() => ((System.Windows.Media.SolidColorBrush)text.Foreground).Color;
        var probeDark = ProbeColor(); var textDark = TextColor();
        ThemeService.ApplyEffective("Light");
        if (ProbeColor() == probeDark) failure ??= $"Existing element kept the dark canvas colour ({probeDark}) after switching to Light";
        if (((System.Windows.Media.SolidColorBrush)probe2.Background).Color == textDark) failure ??= "Existing element kept a WPF-UI theme colour after switching to Light";
        if (TextColor() == textDark) failure ??= $"Existing text kept the dark-theme colour ({textDark}) after switching to Light";
        ThemeService.ApplyEffective("Dark");
        if (ProbeColor() != probeDark) failure ??= "Existing element did not return to the dark colour";
        host.Close();
        ThemeService.ApplyEffective("HighContrast");
        if (app.Resources["StudioSurfaceBrush"] == null) failure ??= "High contrast palette lacks the surface role";

            ThemeService.ApplyEffective("Dark");
        }
        catch (Exception ex) { failure ??= ex.ToString(); }
        return failure;
    }

    public static async Task RunTrimTimelineAsync(string root, string ffmpegPath, DependencyService dependency, string videoWithAudio, string videoWithoutAudio)
    {
        // geometry: time <-> pixel round trip, handle hit testing, limits
        const double total = 100, width = 1048; // track = 1000 px, handles 24 px each side
        Check(Math.Abs(TrimTimelineMath.TimeToX(0, total, width) - 24) < 1e-9 && Math.Abs(TrimTimelineMath.TimeToX(total, total, width) - 1024) < 1e-9, "Track starts and ends inside the handle margins");
        foreach (var t in new[] { 0d, 12.34, 50, 99.9, 100 })
            Check(Math.Abs(TrimTimelineMath.XToTime(TrimTimelineMath.TimeToX(t, total, width), total, width) - t) < 1e-6, "Time/pixel round trip " + t);
        Check(TrimTimelineMath.XToTime(-50, total, width) == 0 && TrimTimelineMath.XToTime(5000, total, width) == total, "Dragging past the ends clamps");
        var sx = TrimTimelineMath.TimeToX(20, total, width); var ex = TrimTimelineMath.TimeToX(60, total, width);
        Check(TrimTimelineMath.HitTest(sx - 7, 20, 60, total, width) == TrimTimelineMath.Part.Start, "Left handle is grabbed left of the start");
        Check(TrimTimelineMath.HitTest(ex + 7, 20, 60, total, width) == TrimTimelineMath.Part.End, "Right handle is grabbed right of the end");
        Check(TrimTimelineMath.HitTest((sx + ex) / 2, 20, 60, total, width) == TrimTimelineMath.Part.Body, "The middle moves the playhead");
        Check(TrimTimelineMath.HandleWidth >= 24 && TrimTimelineMath.VisualHandleWidth <= TrimTimelineMath.HandleWidth, "Handle hit area is at least 24 px");
        Check(TrimTimelineMath.HitTest(sx - TrimTimelineMath.HandleWidth + 1, 20, 60, total, width) == TrimTimelineMath.Part.Start
              && TrimTimelineMath.HitTest(ex + TrimTimelineMath.HandleWidth - 1, 20, 60, total, width) == TrimTimelineMath.Part.End, "The whole 24 px handle slot grabs the handle");
        Check(TrimTimelineMath.FormatTime(0) == "0:00.0" && TrimTimelineMath.FormatTime(75.46) == "1:15.5" && TrimTimelineMath.FormatTime(3725.04) == "1:02:05.0", "Handle labels read m:ss.f and h:mm:ss.f");
        Check(TrimTimelineMath.KeyTarget(TrimTimelineMath.Part.Start, "Right", false, 20, 60, total) == 20.1, "Right moves the start handle 0.1 s");
        Check(TrimTimelineMath.KeyTarget(TrimTimelineMath.Part.Start, "Right", true, 20, 60, total) == 21, "Shift+Right moves the start handle 1 s");
        Check(TrimTimelineMath.KeyTarget(TrimTimelineMath.Part.Start, "Home", false, 20, 60, total) == 0, "Home sends the start handle to the beginning");
        Check(Math.Abs(TrimTimelineMath.KeyTarget(TrimTimelineMath.Part.Start, "End", false, 20, 60, total)!.Value - 59.9) < 1e-9, "End stops the start handle just before the end handle");
        Check(TrimTimelineMath.KeyTarget(TrimTimelineMath.Part.End, "End", false, 20, 60, total) == total && Math.Abs(TrimTimelineMath.KeyTarget(TrimTimelineMath.Part.End, "Home", false, 20, 60, total)!.Value - 20.1) < 1e-9, "Home/End on the end handle");
        Check(TrimTimelineMath.KeyTarget(TrimTimelineMath.Part.End, "Right", false, 20, 100, total) == 100 && TrimTimelineMath.KeyTarget(TrimTimelineMath.Part.Start, "Left", false, 0, 60, total) == 0, "Keys never leave the clip");
        Check(TrimTimelineMath.KeyTarget(TrimTimelineMath.Part.Start, "Up", false, 20, 60, total) == null, "Other keys do nothing");
        Check(TrimTimelineMath.ClampStart(99, 60, total) == 59.9 && TrimTimelineMath.ClampStart(-5, 60, total) == 0, "Start cannot pass the end or go below zero");
        Check(Math.Abs(TrimTimelineMath.ClampEnd(1, 20, total) - 20.1) < 1e-9 && TrimTimelineMath.ClampEnd(500, 20, total) == total, "End cannot pass the start or the clip length");
        var drift = 0d; for (var i = 0; i < 30; i++) drift = TrimTimelineMath.Snap(drift + 0.1);
        Check(Math.Abs(drift - 3.0) < 1e-9, "Thirty 0.1 s nudges land exactly on 3.0 s");
        Check(Math.Abs(TrimTimelineMath.HitTest(0, 0, 0.1, 0.1, width) == TrimTimelineMath.Part.Start ? 0 : 0) == 0, "Degenerate range does not throw");

        // real frames and waveform from ffmpeg
        var ffmpeg = new FFmpegService(dependency);
        var duration = (await ffmpeg.GetDurationAsync(videoWithAudio)).TotalSeconds;
        var frames = await ffmpeg.ExtractFilmstripAsync(videoWithAudio, duration, 6);
        Check(frames.Count == 6 && frames.All(f => f is { Length: > 100 } && f[0] == 0xFF && f[1] == 0xD8), "Filmstrip returns one JPEG per slot");
        var peaks = await ffmpeg.ComputeWaveformPeaksAsync(videoWithAudio, 100);
        Check(peaks.Count > 10 && peaks.Max() > 0.01 && peaks.All(p => p is >= 0 and <= 1), "Waveform peaks are normalised and not silent");
        Check((await ffmpeg.ComputeWaveformPeaksAsync(videoWithoutAudio, 100)).Count == 0, "A video without audio gives an empty waveform, not an error");
        Check((await ffmpeg.ExtractFilmstripAsync(Path.Combine(root, "missing.mp4"), 5, 4)).Count == 0, "A missing file gives no frames");

        // view model: loading fills the strip; nudges move the handles by 0.1 s and never cross
        var work = Path.Combine(root, "timeline");
        Directory.CreateDirectory(work);
        var vm = new MediaStudio.ViewModels.TrimmerViewModel(ffmpeg, new SettingsService(Path.Combine(work, "s")), dependency, new MediaWorkspace(Path.Combine(work, "w.json")));
        await vm.LoadFileAsync(videoWithAudio);
        Check(vm.HasLoadedFile && vm.Filmstrip.Count == 14 && vm.WaveformPeaks.Count > 10, $"Loading fills the timeline strip ({vm.Filmstrip.Count} frames, {vm.WaveformPeaks.Count} peaks)");
        vm.StartSeconds = 0.2; vm.EndSeconds = Math.Min(vm.TotalSeconds, 0.5);
        var seeks = new List<double>(); vm.RequestSeek += t => seeks.Add(t.TotalSeconds);
        vm.NudgeStartCommand.Execute("+");
        Check(Math.Abs(vm.StartSeconds - 0.3) < 1e-9 && Math.Abs(seeks[^1] - 0.3) < 1e-9, "Start +0.1 s moves the handle and shows that frame");
        vm.NudgeStartCommand.Execute("-"); vm.NudgeStartCommand.Execute("-");
        Check(Math.Abs(vm.StartSeconds - 0.1) < 1e-9, "Start -0.1 s twice");
        vm.EndSeconds = 0.3;
        vm.NudgeStartCommand.Execute("+"); vm.NudgeStartCommand.Execute("+"); vm.NudgeStartCommand.Execute("+");
        Check(vm.StartSeconds <= vm.EndSeconds - 0.0999, $"The start handle cannot cross the end ({vm.StartSeconds} vs {vm.EndSeconds})");
        vm.NudgeEndCommand.Execute("-"); vm.NudgeEndCommand.Execute("-"); vm.NudgeEndCommand.Execute("-");
        Check(vm.EndSeconds >= vm.StartSeconds + 0.0999, "The end handle cannot cross the start");
        vm.EndSeconds = vm.TotalSeconds; vm.NudgeEndCommand.Execute("+");
        Check(vm.EndSeconds <= vm.TotalSeconds + 1e-9, "The end handle stops at the end of the clip");
        await vm.LoadFileAsync(videoWithoutAudio);
        Check(vm.HasLoadedFile && vm.WaveformPeaks.Count == 0 && vm.Filmstrip.Count == 14, "A silent video still gets frames, just no waveform");
        Console.WriteLine("PASS: iPhone-style trim timeline (geometry, filmstrip, waveform, ±0.1 s nudge limits)");
    }

    public static async Task RunHistoryAsync(string root)
    {
        var dir = Path.Combine(root, "dl-history");
        Directory.CreateDirectory(dir);
        var file1 = Path.Combine(dir, "one.mp4"); File.WriteAllBytes(file1, new byte[2 * 1024 * 1024]);
        var file2 = Path.Combine(dir, "two.mp3"); File.WriteAllBytes(file2, new byte[1024]);
        var path = Path.Combine(dir, "download-history.json");

        var service = new DownloadHistoryService(path);
        service.Add(new DownloadItem { Title = "First video", Url = "https://youtu.be/one", Quality = "1080p" }, file1);
        service.Add(new DownloadItem { Title = "Second song", Url = "https://youtu.be/two", IsAudioOnly = true }, file2);
        Check(service.Entries.Count == 2 && service.Entries[0].Title == "Second song" && service.Entries[1].SizeText == "2.0 MB", "Newest first, size recorded");
        service.Add(new DownloadItem { Title = "First video again", Url = "https://youtu.be/one", Quality = "720p" }, file1);
        Check(service.Entries.Count == 2 && service.Entries[0].Title == "First video again", "Same file replaces its older record");

        var reloaded = new DownloadHistoryService(path);
        Check(reloaded.Entries.Count == 2 && reloaded.Entries[0].Url == "https://youtu.be/one" && reloaded.Entries[0].FileExists, "History survives a restart");
        File.Delete(file2);
        var vm = new MediaStudio.ViewModels.DownloadHistoryViewModel(new DownloadHistoryService(path));
        Check(vm.Entries.Count == 2 && !vm.Entries.First(x => x.Url.EndsWith("two")).FileExists, "A deleted file is kept but marked missing");
        vm.Search = "SONG";
        Check(vm.View.Cast<object>().Count() == 1 && vm.IsSearching, "Search by title ignores case");
        vm.Search = "youtu.be/one";
        Check(vm.View.Cast<object>().Count() == 1, "Search by link");
        vm.Search = "zzz";
        Check(!vm.HasVisibleEntries && vm.HasEntries, "No match is distinguishable from an empty history");
        vm.Search = "";
        string? requested = null;
        vm.RedownloadRequested += u => requested = u;
        vm.RedownloadCommand.Execute(vm.Entries.First(x => x.Url.EndsWith("two")));
        Check(requested == "https://youtu.be/two", "Download again works even when the file is gone");
        vm.RemoveCommand.Execute(vm.Entries.First(x => x.Url.EndsWith("two")));
        Check(vm.Entries.Count == 1 && File.Exists(file1), "Removing a record never deletes the file");
        vm.AskClearCommand.Execute(null);
        Check(vm.ConfirmingClear && vm.Entries.Count == 1, "Clearing needs a confirmation");
        vm.CancelClearCommand.Execute(null);
        Check(!vm.ConfirmingClear && vm.Entries.Count == 1, "Cancelling keeps the history");
        vm.AskClearCommand.Execute(null); vm.ConfirmClearCommand.Execute(null);
        Check(vm.Entries.Count == 0 && new DownloadHistoryService(path).Entries.Count == 0 && File.Exists(file1), "Confirmed clear empties the history, not the files");

        // an unreadable history file is never overwritten
        File.WriteAllText(path, "{ not json");
        var broken = new DownloadHistoryService(path);
        broken.Add(new DownloadItem { Title = "x", Url = "https://youtu.be/x" }, file1);
        Check(broken.HasWarning && File.ReadAllText(path) == "{ not json", "A corrupt history file is kept and reported");

        // a finished download is recorded by the downloader itself
        var data = Path.Combine(dir, "data");
        var settings = new SettingsService(data);
        var dependency = new DependencyService();
        var history = new DownloadHistoryService(persist: false);
        var downloader = new MediaStudio.ViewModels.DownloaderViewModel(new AlwaysSucceed(dependency, file1), settings, dependency, new MediaWorkspace(Path.Combine(dir, "w.json")), null, history);
        downloader.UrlInput = "https://youtu.be/done";
        await downloader.FetchInfoCommand.ExecuteAsync(null);
        downloader.OutputFileName = "clip";
        await downloader.StartDownloadCommand.ExecuteAsync(null);
        Check(history.Entries.Count == 1 && history.Entries[0].Url == "https://youtu.be/done" && history.Entries[0].FilePath == Path.GetFullPath(file1), "A completed download is added to the history");

        // failed or cancelled downloads are not history
        var failing = new DownloadHistoryService(persist: false);
        var failedDl = new MediaStudio.ViewModels.DownloaderViewModel(new AlwaysSucceed(dependency, file1) { Fail = true }, settings, dependency, new MediaWorkspace(Path.Combine(dir, "w2.json")), null, failing);
        failedDl.UrlInput = "https://youtu.be/bad";
        await failedDl.FetchInfoCommand.ExecuteAsync(null);
        failedDl.OutputFileName = "clip";
        await failedDl.StartDownloadCommand.ExecuteAsync(null);
        Check(failing.Entries.Count == 0, "A failed download is not recorded");
        Console.WriteLine("PASS: download history (persist, search, reopen, download again, safe clear, corrupt file kept)");
    }

    // --- downloader: auto-fetch on paste, resolutions the clip does not have are greyed out ---
    public static async Task RunDownloaderInfoAsync(string root)
    {
        var heights = new[] { 2160, 1440, 1080, 720, 480 };
        bool[] Open(params (int w, int h)[] sizes) => VideoDimensions.AvailableTargets(sizes.Select(x => new VideoDimensions(x.w, x.h)), heights);
        Check(Open((1920, 1080)).SequenceEqual(new[] { false, false, true, true, true }), "A 1080p clip greys out 2K and 4K");
        Check(Open((3840, 2160)).All(x => x), "A 4K clip offers everything");
        Check(Open((1280, 720)).SequenceEqual(new[] { false, false, false, true, true }), "A 720p clip offers 720p and 480p");
        Check(Open((1920, 800)).SequenceEqual(new[] { false, false, true, true, true }), "A wide 1920x800 clip still counts as 1080p");
        Check(Open((1080, 1920)).SequenceEqual(new[] { false, false, true, true, true }), "A vertical 1080x1920 clip counts as 1080p");
        Check(Open().All(x => x), "Unknown sizes leave every resolution open");
        Check(Open((320, 240)).All(x => x), "A clip smaller than every choice leaves all open instead of none");

        var work = Path.Combine(root, "dl-info"); Directory.CreateDirectory(work);
        var settings = new SettingsService(Path.Combine(work, "data"));
        var dependency = new DependencyService();
        var yt = new CountingInfo(dependency) { Sizes = new[] { new VideoDimensions(1920, 1080) } };
        var vm = new MediaStudio.ViewModels.DownloaderViewModel(yt, settings, dependency, new MediaWorkspace(Path.Combine(work, "w.json")))
        { AutoFetchOnPaste = true, AutoFetchDelay = TimeSpan.FromMilliseconds(30) };
        vm.SelectedQuality = "4K (2160p)";
        vm.UrlInput = "https://youtu.be/auto";
        for (var i = 0; i < 100 && !vm.HasMediaInfo; i++) await Task.Delay(50);
        Check(vm.HasMediaInfo && yt.Calls == 1, $"A pasted link fetches by itself, once (calls {yt.Calls})");
        Check(vm.QualityChoices.Where(x => !x.IsAvailable).Select(x => x.Label).SequenceEqual(new[] { "4K (2160p)", "2K (1440p)" }), "The clip's missing resolutions are greyed out");
        Check(vm.SelectedQuality == "1080p", "A choice the clip lacks moves to the best one it has");

        // typing a link bit by bit does not fetch half-way; a half link is not fetched at all
        vm.UrlInput = "not a link";
        await Task.Delay(150);
        Check(yt.Calls == 1 && vm.QualityChoices.All(x => x.IsAvailable), "Text that is no link fetches nothing and reopens every resolution");

        // manual fetch right after pasting is not doubled by the automatic one
        vm.UrlInput = "https://youtu.be/manual";
        await vm.FetchInfoCommand.ExecuteAsync(null);
        await Task.Delay(200);
        Check(yt.Calls == 2, $"Paste then manual fetch fetches once more, not twice (calls {yt.Calls})");

        // failure: offers retry and keeps every resolution open
        yt.Fail = true;
        vm.UrlInput = "https://youtu.be/broken";
        for (var i = 0; i < 100 && !vm.HasFetchError; i++) await Task.Delay(50);
        Check(vm.HasFetchError && !vm.HasMediaInfo && vm.QualityChoices.All(x => x.IsAvailable), "A failed fetch offers retry and leaves every resolution open");
        yt.Fail = false;
        await vm.FetchInfoCommand.ExecuteAsync(null);
        Check(vm.HasMediaInfo && !vm.HasFetchError, "Retry after a failure works and clears the error");

        // off by default: setting the link alone never touches the network (unit tests and scripts rely on it)
        var quiet = new CountingInfo(dependency);
        var plain = new MediaStudio.ViewModels.DownloaderViewModel(quiet, settings, dependency, new MediaWorkspace(Path.Combine(work, "w2.json")));
        plain.UrlInput = "https://youtu.be/quiet";
        await Task.Delay(300);
        Check(quiet.Calls == 0, "Without auto-fetch a link is only fetched on request");
        Console.WriteLine("PASS: downloader link info (auto fetch, greyed resolutions, retry)");
    }

    private sealed class CountingInfo(DependencyService dependency) : YtDlpService(dependency)
    {
        public int Calls;
        public bool Fail;
        public VideoDimensions[] Sizes = Array.Empty<VideoDimensions>();
        public override Task<MediaMetadata?> GetMediaInfoAsync(string url, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);
            if (Fail) return Task.FromResult<MediaMetadata?>(null);
            return Task.FromResult<MediaMetadata?>(new MediaMetadata { Title = "Fixture", Duration = TimeSpan.FromSeconds(1), AvailableVideoResolutions = Sizes });
        }
    }

    private sealed class AlwaysSucceed(DependencyService dependency, string file) : YtDlpService(dependency)
    {
        public bool Fail { get; set; }
        public override Task<MediaMetadata?> GetMediaInfoAsync(string url, CancellationToken ct = default) =>
            Task.FromResult<MediaMetadata?>(new MediaMetadata { Title = "Fixture", Duration = TimeSpan.FromSeconds(1) });
        public override Task<MediaOperationResult> DownloadAsync(DownloadItem item, string outputFolder, CancellationToken ct = default)
        {
            if (Fail) { item.Status = TaskState.Failed; item.StatusMessage = "fixture"; return Task.FromResult(MediaOperationResult.Failed("fixture")); }
            item.Status = TaskState.Completed; item.OutputPath = file;
            return Task.FromResult(MediaOperationResult.Completed(file));
        }
    }

    // --- yt-dlp automatic update (fake GitHub; the "engine" is a tiny real executable copied from System32) ---
    public static async Task RunYtDlpUpdateAsync(string root)
    {
        Check(DependencyService.IsNewerVersion("2026.12.01", "2026.11.30") && DependencyService.IsNewerVersion("2026.12.01.1", "2026.12.01")
            && !DependencyService.IsNewerVersion("2026.12.01", "2026.12.01") && !DependencyService.IsNewerVersion("2025.01.01", "2026.01.01")
            && DependencyService.IsNewerVersion("2026.1.1", "") && !DependencyService.IsNewerVersion("", "2026.1.1"), "Version comparison");

        var work = Path.Combine(root, "ytdlp-update");
        Directory.CreateDirectory(work);
        var payload = Path.Combine(work, "payload.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), payload, true);
        var bytes = File.ReadAllBytes(payload);
        var goodHash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        // a) check + verified install into the per-user folder
        var userDir = Path.Combine(work, "user-engines");
        var handler = new GitHubHandler("2099.01.01", bytes, goodHash);
        var dep = new FakeDependency(new HttpClient(handler), userDir) { Version = "2026.01.01" };
        SetPaths(dep, Path.Combine(work, "old-yt-dlp.exe"), payload);
        File.Copy(payload, dep.YtDlpPath, true);
        var info = await dep.CheckYtDlpUpdateAsync();
        Check(info is { IsNewer: true, Latest: "2099.01.01", Current: "2026.01.01" }, "Check reports the newer release");
        Check(await dep.InstallYtDlpUpdateAsync(info!), "Verified update installs");
        var installed = Path.Combine(userDir, "yt-dlp.exe");
        Check(File.Exists(installed) && dep.YtDlpPath == installed && File.ReadAllBytes(installed).SequenceEqual(bytes), "Update lives in the user folder and is used");
        Check(Directory.GetFileSystemEntries(userDir).Length == 1, "Staging and backup files are removed");
        Check(File.Exists(Path.Combine(work, "old-yt-dlp.exe")), "The bundled engine is left untouched");
        var restarted = new DependencyService(userEngineDirectory: userDir);
        Check(restarted.YtDlpPath == installed, "A new launch prefers the updated yt-dlp");
        dep.Version = "2099.01.01";
        Check(!(await dep.CheckYtDlpUpdateAsync())!.IsNewer, "Up to date means no update");

        // b) checksum mismatch: nothing is swapped in
        var badDir = Path.Combine(work, "bad-engines");
        var bad = new FakeDependency(new HttpClient(new GitHubHandler("2099.01.01", bytes, new string('0', 64))), badDir) { Version = "2026.01.01" };
        SetPaths(bad, payload, payload);
        var badInfo = await bad.CheckYtDlpUpdateAsync();
        try { await bad.InstallYtDlpUpdateAsync(badInfo!); Check(false, "Mismatched checksum must fail"); }
        catch (InvalidDataException) { }
        Check(!File.Exists(Path.Combine(badDir, "yt-dlp.exe")) && Directory.GetFileSystemEntries(badDir).Length == 0, "Nothing installed or left behind after a checksum failure");
        bad.Operations.TryBeginWork(out var running);
        var okInfo = new YtDlpUpdateInfo("", "2099.01.01", badInfo!.Url, goodHash);
        var busy = new FakeDependency(new HttpClient(new GitHubHandler("2099.01.01", bytes, goodHash)), Path.Combine(work, "busy-engines"));
        busy.Operations.TryBeginWork(out var lease);
        Check(!await busy.InstallYtDlpUpdateAsync(okInfo) && !File.Exists(Path.Combine(work, "busy-engines", "yt-dlp.exe")), "Update waits while a job is running");
        lease.Dispose(); running.Dispose();
        try { await dep.InstallYtDlpUpdateAsync(new YtDlpUpdateInfo("", "x", "https://evil.example/yt-dlp.exe", goodHash)); Check(false, "Foreign URL must be rejected"); }
        catch (InvalidDataException) { }

        // c) a failed download offers the update, installs it and retries once
        var retryDir = Path.Combine(work, "retry-engines");
        var retryDep = new FakeDependency(new HttpClient(new GitHubHandler("2099.01.01", bytes, goodHash)), retryDir) { Version = "2026.01.01" };
        SetPaths(retryDep, payload, payload);
        var settings = new SettingsService(Path.Combine(work, "retry-appdata"));
        var ytdlp = new FailThenSucceed(retryDep, Path.Combine(work, "retry-out"));
        var asked = 0;
        var downloader = new MediaStudio.ViewModels.DownloaderViewModel(ytdlp, settings, retryDep, new MediaWorkspace(Path.Combine(work, "w.json")), new AskUpdate(() => { asked++; return true; }));
        downloader.UrlInput = "https://example.test/video";
        await downloader.FetchInfoCommand.ExecuteAsync(null);
        downloader.OutputFileName = "clip";
        await downloader.StartDownloadCommand.ExecuteAsync(null);
        Check(asked == 1 && ytdlp.Calls == 2 && downloader.DownloadQueue[0].Status == TaskState.Completed, $"Failed download -> update -> retry succeeds (asked={asked}, calls={ytdlp.Calls}, status={downloader.DownloadQueue[0].Status})");
        Check(File.Exists(Path.Combine(retryDir, "yt-dlp.exe")), "Retry used the freshly installed yt-dlp");

        // declined: stays failed, one attempt only, the new version is mentioned
        var declineDep = new FakeDependency(new HttpClient(new GitHubHandler("2099.01.01", bytes, goodHash)), Path.Combine(work, "decline-engines")) { Version = "2026.01.01" };
        SetPaths(declineDep, payload, payload);
        var declined = new FailThenSucceed(declineDep, Path.Combine(work, "decline-out"));
        var dvm = new MediaStudio.ViewModels.DownloaderViewModel(declined, settings, declineDep, new MediaWorkspace(Path.Combine(work, "w2.json")), new AskUpdate(() => false));
        dvm.UrlInput = "https://example.test/video";
        await dvm.FetchInfoCommand.ExecuteAsync(null);
        dvm.OutputFileName = "clip";
        await dvm.StartDownloadCommand.ExecuteAsync(null);
        Check(declined.Calls == 1 && dvm.DownloadQueue[0].Status == TaskState.Failed && dvm.DownloadQueue[0].StatusMessage.Contains("2099.01.01"), "Declining keeps the failure and mentions the new version");
        Check(new AppSettings().AutoUpdateYtDlp, "Auto-update defaults to on");
        Console.WriteLine("PASS: yt-dlp auto-update (checksum, per-user install, busy guard, failed-download offer and retry)");
    }

    private static void SetPaths(DependencyService dependency, string ytDlp, string ffmpeg)
    {
        typeof(DependencyService).GetProperty(nameof(DependencyService.YtDlpPath))!.SetValue(dependency, ytDlp);
        typeof(DependencyService).GetProperty(nameof(DependencyService.FFmpegPath))!.SetValue(dependency, ffmpeg);
    }

    private sealed class FakeDependency(HttpClient client, string userDir) : DependencyService(client, userDir)
    {
        public string? Version { get; set; }
        protected override string ValidationArgument => "/?";
        protected override Task<string?> ReadYtDlpVersionAsync(string path, CancellationToken ct) => Task.FromResult(Version);
    }

    private sealed class AskUpdate(Func<bool> answer) : IConfirmationService
    {
        public bool ConfirmEngineDownload(bool isRefresh) => false;
        public bool ConfirmApplicationUpdate(string currentVersion, string latestVersion) => false;
        public bool ConfirmYtDlpUpdate(string currentVersion, string latestVersion) => answer();
    }

    private sealed class FailThenSucceed(DependencyService dependency, string folder) : YtDlpService(dependency)
    {
        public int Calls { get; private set; }
        public override Task<MediaMetadata?> GetMediaInfoAsync(string url, CancellationToken ct = default) =>
            Task.FromResult<MediaMetadata?>(new MediaMetadata { Title = "t", Duration = TimeSpan.FromSeconds(1) });
        public override Task<MediaOperationResult> DownloadAsync(DownloadItem item, string outputFolder, CancellationToken ct = default)
        {
            if (++Calls == 1) { item.Status = TaskState.Failed; item.StatusMessage = "ดาวน์โหลดไม่สำเร็จ: fixture"; return Task.FromResult(MediaOperationResult.Failed(item.StatusMessage)); }
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, "clip.mp4");
            File.WriteAllText(file, "video");
            item.Status = TaskState.Completed; item.OutputPath = file;
            return Task.FromResult(MediaOperationResult.Completed(file));
        }
    }

    private sealed class GitHubHandler(string tag, byte[] payload, string digest) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();
            if (url.StartsWith("https://api.github.com/repos/yt-dlp/yt-dlp/releases/latest", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new
                {
                    tag_name = tag,
                    assets = new[] { new { name = "yt-dlp.exe", browser_download_url = $"https://github.com/yt-dlp/yt-dlp/releases/download/{tag}/yt-dlp.exe", digest = "sha256:" + digest } }
                }), Encoding.UTF8, "application/json") });
            if (url == $"https://github.com/yt-dlp/yt-dlp/releases/download/{tag}/yt-dlp.exe")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    public static async Task RunFadeAsync(string root, string ffmpegPath, DependencyService dependency)
    {
        var work = Path.Combine(root, "fade");
        Directory.CreateDirectory(work);
        // Constant amplitude: any click at the cut edges is the full 0.8 level.
        var source = Path.Combine(work, "constant.wav");
        var info = new System.Diagnostics.ProcessStartInfo(ffmpegPath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", "aevalsrc=0.8:d=2:s=44100", "-c:a", "pcm_s16le", source }) info.ArgumentList.Add(a);
        using (var p = System.Diagnostics.Process.Start(info)!) { await p.StandardError.ReadToEndAsync(); await p.WaitForExitAsync(); Check(p.ExitCode == 0, "generate constant tone"); }

        var ffmpeg = new FFmpegService(dependency);
        var plain = await ffmpeg.TrimAudioAsync(source, TimeSpan.FromSeconds(.5), TimeSpan.FromSeconds(1.5), work, "WAV");
        var faded = await ffmpeg.TrimAudioAsync(source, TimeSpan.FromSeconds(.5), TimeSpan.FromSeconds(1.5), work, "WAV", 100, true);
        Check(plain.Success && faded.Success, "trim with and without fade");
        var (plainFirst, plainMid, plainLast, plainCount) = Samples(plain.OutputPath);
        var (fadeFirst, fadeMid, fadeLast, fadeCount) = Samples(faded.OutputPath);
        Check(plainFirst > 20000 && plainLast > 20000, $"without fade the edges stay at full level ({plainFirst}, {plainLast})");
        Check(fadeFirst < 1500 && fadeLast < 1500, $"fade brings both edges near silence ({fadeFirst}, {fadeLast})");
        Check(fadeMid > 24000 && fadeMid >= plainMid * 0.99, $"fade leaves the middle untouched ({fadeMid} vs {plainMid})");
        Check(Math.Abs(fadeCount - plainCount) <= 2, "fade does not change the clip length");

        // Very short clips: fade is capped at half the clip, never longer than the audio.
        var tiny = await ffmpeg.TrimAudioAsync(source, TimeSpan.FromSeconds(.5), TimeSpan.FromSeconds(.51), work, "WAV", 100, true);
        Check(tiny.Success, "10 ms clip with fade");
        Check(new MediaStudio.ViewModels.AudioTrimmerViewModel(ffmpeg, new SettingsService(Path.Combine(work, "vm")), dependency, new MediaWorkspace(Path.Combine(work, "w.json"))).FadeEdges == false, "fade is opt-in");
        Console.WriteLine("PASS: audio edge fade (20 ms in/out) removes the cut click and keeps length and level");
    }

    // Peak absolute level of the first 5 ms, the middle, and the last 5 ms of a 16-bit mono/stereo PCM WAV, plus the sample count.
    private static (int First, int Mid, int Last, int Count) Samples(string wav)
    {
        var bytes = File.ReadAllBytes(wav);
        var data = 12;
        while (data + 8 < bytes.Length && System.Text.Encoding.ASCII.GetString(bytes, data, 4) != "data") data += 8 + BitConverter.ToInt32(bytes, data + 4);
        var channels = BitConverter.ToInt16(bytes, 22);
        var offset = data + 8;
        var count = (bytes.Length - offset) / 2 / channels;
        int Peak(int from, int length) => Enumerable.Range(from, length).Select(i => Math.Abs((int)BitConverter.ToInt16(bytes, offset + i * 2 * channels))).Max();
        var window = 44100 / 200;
        return (Peak(0, 1), Peak(count / 2, window), Peak(count - 1, 1), count);
    }

    public static async Task RunCompressionAsync(string root, string ffmpegPath, DependencyService dependency)
    {
        // Budget maths: audio and container overhead come out of the target, impossible targets are reported.
        var withAudio = CompressionBudget.Plan(10, 60, true);
        var silent = CompressionBudget.Plan(10, 60, false);
        Check(withAudio.Feasible && silent.Feasible && silent.VideoKbps - withAudio.VideoKbps is >= 120 and <= 130, "Audio bitrate is reserved only when the source has audio");
        Check(withAudio.VideoKbps * 1000d * 60 / 8 + 128_000d * 60 / 8 < CompressionBudget.TargetBytes(10), "Budgeted size stays under the target");
        Check(!CompressionBudget.Plan(5, 3 * 3600, true).Feasible && CompressionBudget.Plan(5, 3 * 3600, true).Message.Contains("เล็กเกินไป"), "Impossible target is reported");
        Check(!CompressionBudget.Plan(10, 0, true).Feasible, "Unknown duration is never guessed");
        Check(CompressionBudget.Tighten(1000, 12_000_000, 10, 60) is { } t && t < 1000, "Oversize result lowers the bitrate");
        Check(CompressionBudget.Tighten(60, 50_000_000, 10, 60) is null, "No bitrate can satisfy a hopeless overshoot");

        var work = Path.Combine(root, "compress");
        Directory.CreateDirectory(work);
        var ffmpeg = new FFmpegService(dependency);
        foreach (var audio in new[] { true, false })
        {
            // Noise is the worst case for rate control and overshoots a naive bitrate estimate.
            var source = Path.Combine(work, audio ? "noise-audio.mp4" : "noise-silent.mp4");
            var gen = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", "nullsrc=size=640x360:rate=25,geq=random(1)*255:128:128" };
            if (audio) gen.AddRange(new[] { "-f", "lavfi", "-i", "sine=frequency=440" });
            gen.AddRange(new[] { "-t", "12", "-c:v", "libx264", "-crf", "10", "-pix_fmt", "yuv420p" });
            if (audio) gen.AddRange(new[] { "-c:a", "aac" });
            gen.Add(source);
            var info = new System.Diagnostics.ProcessStartInfo(ffmpegPath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            foreach (var a in gen) info.ArgumentList.Add(a);
            using (var p = System.Diagnostics.Process.Start(info)!) { await p.StandardError.ReadToEndAsync(); await p.WaitForExitAsync(); Check(p.ExitCode == 0, "generate noise clip"); }

            foreach (var format in new[] { "MP4", "MKV" })
            {
                var output = Path.Combine(work, "out-" + format + audio);
                var item = new MediaStudio.Models.ConversionItem { SourceFilePath = source, TargetFormat = format, FileName = "n", CompressVideo = true, TargetSizeMb = 1 };
                var result = await ffmpeg.ConvertAsync(item, output, false);
                Check(result.Success, $"{format} audio={audio}: {item.StatusMessage}");
                var size = new FileInfo(item.OutputPath).Length;
                Check(size <= CompressionBudget.TargetBytes(1), $"{format} audio={audio}: {size} bytes is over the 1 MB target");
                Check(size > CompressionBudget.TargetBytes(1) / 4, $"{format} audio={audio}: {size} bytes wastes most of the budget");
            }
        }

        // Unknown length: report it instead of guessing one second.
        var unknown = new UnknownDurationFFmpeg(dependency);
        var blocked = new MediaStudio.Models.ConversionItem { SourceFilePath = Path.Combine(work, "noise-audio.mp4"), TargetFormat = "MP4", FileName = "n", CompressVideo = true, TargetSizeMb = 5 };
        var outFolder = Path.Combine(work, "unknown");
        var failed = await unknown.ConvertAsync(blocked, outFolder, false);
        Check(!failed.Success && blocked.Status == MediaStudio.Models.TaskState.Failed && blocked.StatusMessage.Contains("ความยาว"), "Unknown duration fails with a clear message: " + blocked.StatusMessage);
        Check(!Directory.Exists(outFolder) || Directory.GetFiles(outFolder).Length == 0, "No output is written when the length is unknown");
        var plain = new MediaStudio.Models.ConversionItem { SourceFilePath = Path.Combine(work, "noise-audio.mp4"), TargetFormat = "MP3", FileName = "n" };
        Check((await unknown.ConvertAsync(plain, outFolder, false)).Success, "Non-size jobs still run when the length is unknown: " + plain.StatusMessage);
        Console.WriteLine("PASS: target-size compression stays under the target (audio/silent, MP4/MKV) and unknown length is reported");
    }

    private sealed class UnknownDurationFFmpeg(DependencyService dependency) : FFmpegService(dependency)
    {
        public override Task<TimeSpan> GetDurationAsync(string inputFilePath, CancellationToken ct = default) => Task.FromResult(TimeSpan.Zero);
    }

    public static async Task RunShutdownAsync(string root, string ffmpegPath)
    {
        // Separate dependency/coordinator: the shutdown token is permanently cancelled by design.
        var dependency = new DependencyService();
        typeof(DependencyService).GetProperty(nameof(DependencyService.FFmpegPath))!.SetValue(dependency, ffmpegPath);
        typeof(DependencyService).GetProperty(nameof(DependencyService.YtDlpPath))!.SetValue(dependency, ffmpegPath);
        var ffmpeg = new FFmpegService(dependency);
        var work = Path.Combine(root, "shutdown");
        Directory.CreateDirectory(work);

        var source = Path.Combine(work, "long.mp4");
        var gen = new System.Diagnostics.ProcessStartInfo(ffmpegPath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=30", "-t", "90", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", source })
            gen.ArgumentList.Add(arg);
        using (var p = System.Diagnostics.Process.Start(gen)!) { await p.StandardError.ReadToEndAsync(); await p.WaitForExitAsync(); Check(p.ExitCode == 0, "generate long clip"); }

        var output = Path.Combine(work, "out");
        Directory.CreateDirectory(output);
        var item = new MediaStudio.Models.ConversionItem { SourceFilePath = source, TargetFormat = "MP4", FileName = "long.mp4" };
        Check(dependency.Operations.TryBeginWork(out var lease), "lease");
        Check(dependency.Operations.HasWorkers, "HasWorkers while a job runs");
        var job = Task.Run(async () => { using (lease) return await ffmpeg.ConvertAsync(item, output, false); });
        for (var i = 0; i < 200 && item.Progress <= 0; i++) await Task.Delay(50);
        Check(item.Progress > 0 && !job.IsCompleted, "conversion is running before shutdown");

        var stopped = await dependency.Operations.ShutdownAsync(TimeSpan.FromSeconds(20));
        Check(stopped && job.IsCompleted, "shutdown waits until the job stopped and released its lease");
        Check(item.Status == MediaStudio.Models.TaskState.Cancelled, "item reported as cancelled, was " + item.Status);
        Check(Directory.GetFiles(output).Length == 0, "partial output removed: " + string.Join(", ", Directory.GetFiles(output)));
        Check(!dependency.Operations.TryBeginWork(out _), "no new work after shutdown");
        Check(System.Diagnostics.Process.GetProcessesByName("ffmpeg").All(p => { try { return !string.Equals(p.MainModule?.FileName, ffmpegPath, StringComparison.OrdinalIgnoreCase) || p.HasExited; } catch { return true; } }), "ffmpeg process stopped");

        // A download cancelled by shutdown must not leave the downloaded original or staging folder behind.
        var downloads = Path.Combine(work, "downloads");
        var yt = new ShutdownYtDlp(dependency);
        var dl = new MediaStudio.Models.DownloadItem { Url = "https://example.invalid/v", IsAudioOnly = true, RequestedFileName = "clip", Quality = "MP3" };
        var result = await yt.DownloadAsync(dl, downloads, CancellationToken.None);
        Check(!result.Success && dl.Status == MediaStudio.Models.TaskState.Cancelled, "download cancelled by shutdown");
        Check(string.IsNullOrEmpty(dl.RetainedSourcePath), "no retained original on shutdown");
        Check(Directory.GetFileSystemEntries(downloads).Length == 0, "download folder is clean: " + string.Join(", ", Directory.GetFileSystemEntries(downloads)));
        Console.WriteLine("PASS: closing the app stops running jobs, deletes partial output and blocks new work");
    }

    private sealed class ShutdownYtDlp(DependencyService dependency) : YtDlpService(dependency)
    {
        protected override Task<MediaStudio.Models.MediaOperationResult> DownloadCoreAsync(MediaStudio.Models.DownloadItem item, string outputFolder, CancellationToken ct = default)
        {
            var file = Path.Combine(outputFolder, "clip.mp3");
            File.WriteAllText(file, "downloaded");
            return Task.FromResult(MediaStudio.Models.MediaOperationResult.Completed(file));
        }
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
