using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaStudio.Models;
using MediaStudio.Services;

namespace MediaStudio.ViewModels;

public enum EngineUiState
{
    NotInstalled,
    Downloading,
    Ready,
    Failed,
    Cancelled
}

public sealed class MainViewModel : ObservableObject
{
    public MediaWorkspace Workspace { get; }
    public OutputLocationViewModel OutputLocation { get; }
    private bool _isCompactNavigation;
    public bool IsCompactNavigation { get => _isCompactNavigation; set { if (SetProperty(ref _isCompactNavigation, value)) OnPropertyChanged(nameof(NavigationWidth)); } }
    private bool _isShortWindow;
    /// <summary>True when the window is short (small screen or high scaling); the sidebar then uses slimmer rows.</summary>
    public bool IsShortWindow { get => _isShortWindow; set => SetProperty(ref _isShortWindow, value); }
    public double NavigationWidth => IsCompactNavigation ? 64 : 232;
    public HomeViewModel HomeVm { get; }
    public DownloaderViewModel DownloaderVm { get; }
    public ConverterViewModel ConverterVm { get; }
    public TrimmerViewModel TrimmerVm { get; }
    public AudioTrimmerViewModel AudioTrimmerVm { get; }
    public WorkspaceViewModel WorkspaceVm { get; }
    public DownloadHistoryViewModel HistoryVm { get; }
    public SettingsViewModel SettingsVm { get; }
    private readonly DependencyService _dependencies;
    private readonly SettingsService _settings;
    private readonly IConfirmationService _confirmation;

    private string _currentTab;
    public string CurrentTab { get => _currentTab; set { if (SetProperty(ref _currentTab, value)) OnPropertyChanged(nameof(ShowClipboardBar)); } }
    /// <summary>The clipboard offer is shown everywhere except the downloader page, which has the link box itself.</summary>
    public bool ShowClipboardBar => HasClipboardLink && CurrentTab != "Downloader";
    private string _appStatus = "กำลังเตรียม MediaStudio...";
    public string AppStatus { get => _appStatus; set => SetProperty(ref _appStatus, value); }
    private bool _enginesReady;
    public bool EnginesReady
    {
        get => _enginesReady;
        set
        {
            if (!SetProperty(ref _enginesReady, value)) return;
            OnPropertyChanged(nameof(ShowEngineAction));
            OnPropertyChanged(nameof(EngineActionLabel));
            OnPropertyChanged(nameof(EngineToolTip));
        }
    }
    private bool _isEngineInitializing;
    public bool IsEngineInitializing { get => _isEngineInitializing; set => SetProperty(ref _isEngineInitializing, value); }
    private double _engineProgress;
    public double EngineProgress { get => _engineProgress; set => SetProperty(ref _engineProgress, value); }
    private EngineUiState _engineState;
    public EngineUiState EngineState
    {
        get => _engineState;
        set
        {
            if (!SetProperty(ref _engineState, value)) return;
            OnPropertyChanged(nameof(EngineActionLabel));
            OnPropertyChanged(nameof(EngineStatusTitle));
        }
    }
    public bool ShowEngineAction => !EnginesReady;
    public string EngineActionLabel => "ดาวน์โหลดส่วนประกอบที่จำเป็น";
    public string EngineToolTip => EnginesReady ? string.Empty : "ดาวน์โหลดส่วนประกอบที่จำเป็นจากหน้าเริ่มต้นก่อนใช้งาน";
    public string EngineStatusTitle => EngineState switch
    {
        EngineUiState.Downloading => "กำลังเตรียมระบบ",
        EngineUiState.Ready => "ระบบพร้อมใช้งาน",
        EngineUiState.Failed => "เตรียมระบบไม่สำเร็จ",
        EngineUiState.Cancelled => "ยังไม่ได้ดาวน์โหลดส่วนประกอบ",
        _ => "ต้องเตรียมระบบก่อนเริ่มใช้งาน"
    };
    public string DownloaderNavTitle => DownloaderVm.ActiveDownloadsCount > 0 ? $"ดาวน์โหลด ({DownloaderVm.ActiveDownloadsCount})" : "ดาวน์โหลด";
    public string ConverterNavTitle => ConverterVm.ActiveConversionsCount > 0 ? $"แปลงไฟล์ ({ConverterVm.ActiveConversionsCount})" : "แปลงไฟล์";
    // --- clipboard video link offer ---
    // yt-dlp supports far more sites than this, but offering for every copied URL would be noise. Extend the list as needed.
    private static readonly string[] VideoHosts =
    {
        "youtube.com", "youtu.be", "tiktok.com", "facebook.com", "fb.watch", "instagram.com", "twitter.com", "x.com",
        "vimeo.com", "twitch.tv", "dailymotion.com", "bilibili.com", "b23.tv", "reddit.com", "soundcloud.com", "nicovideo.jp", "streamable.com"
    };
    private readonly HashSet<string> _offeredLinks = new(StringComparer.OrdinalIgnoreCase);
    private string _clipboardLink = string.Empty;
    public string ClipboardLink { get => _clipboardLink; private set { if (SetProperty(ref _clipboardLink, value)) { OnPropertyChanged(nameof(HasClipboardLink)); OnPropertyChanged(nameof(ShowClipboardBar)); } } }
    public bool HasClipboardLink => !string.IsNullOrEmpty(ClipboardLink);
    public Func<string?> ClipboardTextReader { get; set; } = ReadClipboardText;
    public IRelayCommand AcceptClipboardLinkCommand { get; }
    public IRelayCommand DismissClipboardLinkCommand { get; }

    public static bool TryGetVideoLink(string? text, out string url)
    {
        url = string.Empty;
        var candidate = text?.Trim();
        if (string.IsNullOrEmpty(candidate) || candidate.Length > 2048 || candidate.Any(char.IsWhiteSpace)) return false;
        if (!YtDlpService.IsWebUrl(candidate) || !Uri.TryCreate(candidate, UriKind.Absolute, out var uri)) return false;
        var host = uri.Host.ToLowerInvariant();
        if (!VideoHosts.Any(d => host == d || host.EndsWith("." + d, StringComparison.Ordinal))) return false;
        url = candidate;
        return true;
    }

    private static string? ReadClipboardText()
    {
        try { return System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : null; }
        catch { return null; } // clipboard locked by another app
    }

    /// <summary>Called when the window is activated. Each link is offered once; dismissing or accepting never asks about it again.</summary>
    public void CheckClipboard()
    {
        if (!_settings.Settings.WatchClipboardLinks || !EnginesReady || _dependencies.Operations.IsMaintenance) return;
        if (!TryGetVideoLink(ClipboardTextReader(), out var link)) return;
        if (HasClipboardLink || _offeredLinks.Contains(link)) return;
        if (string.Equals(DownloaderVm.UrlInput?.Trim(), link, StringComparison.OrdinalIgnoreCase)) return;
        if (_offeredLinks.Count >= 100) _offeredLinks.Clear();
        _offeredLinks.Add(link);
        ClipboardLink = link;
    }

    private async Task RedownloadAsync(string url)
    {
        if (!EnginesReady) { Navigate("Home"); return; }
        Navigate("Downloader");
        DownloaderVm.UrlInput = url;
        await DownloaderVm.FetchInfoCommand.ExecuteAsync(null);
    }

    private async Task AcceptClipboardLinkAsync()
    {
        var link = ClipboardLink;
        ClipboardLink = string.Empty;
        if (string.IsNullOrEmpty(link)) return;
        Navigate("Downloader");
        DownloaderVm.UrlInput = link;
        await DownloaderVm.FetchInfoCommand.ExecuteAsync(null);
    }

    public IRelayCommand<string> NavigateCommand { get; }
    public IAsyncRelayCommand SetupEnginesCommand { get; }

    public MainViewModel(HomeViewModel homeVm, DownloaderViewModel downloaderVm, ConverterViewModel converterVm,
        TrimmerViewModel trimmerVm, AudioTrimmerViewModel audioTrimmerVm, WorkspaceViewModel workspaceVm,
        SettingsViewModel settingsVm, DependencyService dependencies, SettingsService settings, MediaWorkspace workspace,
        IConfirmationService confirmation, OutputLocationViewModel? outputLocation = null, DownloadHistoryViewModel? historyVm = null,
        ShortcutService? shortcuts = null)
    {
        _shortcuts = shortcuts;
        HistoryVm = historyVm ?? new DownloadHistoryViewModel(new DownloadHistoryService(persist: false));
        HistoryVm.RedownloadRequested += async url => await RedownloadAsync(url);
        Workspace = workspace;
        OutputLocation = outputLocation ?? new OutputLocationViewModel(settings);
        HomeVm = homeVm;
        DownloaderVm = downloaderVm;
        ConverterVm = converterVm;
        TrimmerVm = trimmerVm;
        AudioTrimmerVm = audioTrimmerVm;
        WorkspaceVm = workspaceVm;
        SettingsVm = settingsVm;
        _dependencies = dependencies;
        _settings = settings;
        _confirmation = confirmation;
        _currentTab = dependencies.IsReady && settings.Settings.HasCompletedOnboarding ? NormalizeTab(settings.Settings.LastVisitedTab) : "Home";
        _enginesReady = dependencies.IsReady;
        _engineState = dependencies.IsReady ? EngineUiState.Ready : EngineUiState.NotInstalled;
        _appStatus = dependencies.IsReady
            ? "ระบบดาวน์โหลดมีเดียและระบบแปลง/บีบอัดไฟล์พร้อมใช้งานแล้ว"
            : "ยังไม่ได้ดาวน์โหลดส่วนประกอบที่จำเป็น";

        NavigateCommand = new RelayCommand<string>(Navigate);
        SetupEnginesCommand = new AsyncRelayCommand(ConfirmAndSetupEnginesAsync);
        AcceptClipboardLinkCommand = new AsyncRelayCommand(AcceptClipboardLinkAsync);
        DismissClipboardLinkCommand = new RelayCommand(() => ClipboardLink = string.Empty);
        HomeVm.NavigationRequested += Navigate;
        workspace.TransferRequested += OnTransferRequested;
        dependencies.DownloadProgressChanged += (name, progress) =>
        {
            EngineProgress = progress;
            var friendlyName = name.Equals("yt-dlp", StringComparison.OrdinalIgnoreCase)
                ? "ส่วนดาวน์โหลดมีเดีย"
                : "ส่วนแปลงและบีบอัดไฟล์";
            AppStatus = $"กำลังดาวน์โหลด{friendlyName} {progress:F0}%";
        };
        dependencies.AvailabilityChanged += RefreshEngineAvailability;
        DownloaderVm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(DownloaderViewModel.ActiveDownloadsCount)) OnPropertyChanged(nameof(DownloaderNavTitle)); };
        ConverterVm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ConverterViewModel.ActiveConversionsCount)) OnPropertyChanged(nameof(ConverterNavTitle)); };
    }

    private readonly ShortcutService? _shortcuts;

    /// <summary>Asks once whether to put MediaStudio on the desktop / Start menu. Never during the engine question, never twice, and nothing is made unless the box is ticked.</summary>
    internal void OfferShortcutsOnce()
    {
        var settings = _settings.Settings;
        if (_shortcuts is null || settings.HasSeenShortcutPrompt || !_shortcuts.CanCreate) return;
        settings.HasSeenShortcutPrompt = true;
        _settings.SaveSettings();
        try
        {
            if (_confirmation.AskShortcuts() is not { } choice) return;
            var made = new List<string>();
            if (choice.Desktop) { _shortcuts.Create(ShortcutLocation.Desktop); made.Add("เดสก์ท็อป"); }
            if (choice.StartMenu) { _shortcuts.Create(ShortcutLocation.StartMenu); made.Add("เมนู Start"); }
            if (made.Count > 0) AppStatus = "สร้างทางลัดที่ " + string.Join(" และ ", made) + " แล้ว";
        }
        catch (Exception ex) { AppStatus = "สร้างทางลัดไม่สำเร็จ: " + ex.Message; }
    }

    public async Task InitializeOnStartupAsync()
    {
        try { await InitializeCoreAsync(); }
        finally
        {
            // Isolated-data runs (tests, smoke checks) must not stop on a question or touch the user's desktop.
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MEDIASTUDIO_APPDATA_DIR"))) OfferShortcutsOnce();
        }
    }

    private async Task InitializeCoreAsync()
    {
        if (_settings.StartupNotice is { } notice)
        {
            AppStatus = notice;
            _confirmation.Notify("เปลี่ยนโฟลเดอร์บันทึกอัตโนมัติ", notice);
        }
        if (_dependencies.IsReady)
        {
            SetReadyState();
            StartBackgroundYtDlpUpdate();
            if (_settings.Settings.HasCompletedOnboarding && _settings.Settings.LastVisitedTab != "Home")
                Navigate(_settings.Settings.LastVisitedTab);
            return;
        }

        SetUnavailableState("ยังไม่ได้ดาวน์โหลดส่วนประกอบที่จำเป็น");
        if (_settings.Settings.HasSeenEnginePrompt) return;
        _settings.Settings.HasSeenEnginePrompt = true;
        _settings.SaveSettings();
        if (_confirmation.ConfirmEngineDownload(false))
            await InitializeEnginesAsync(EngineSetupMode.InstallMissing);
        else
        {
            EngineState = EngineUiState.Cancelled;
            AppStatus = "เลือกติดตั้งภายหลังได้จากหน้าเริ่มต้น";
        }
    }

    // Quiet check at startup. Skipped when the user turned it off and in isolated-data runs (tests, smoke checks), which must not use the network.
    public void StartBackgroundYtDlpUpdate()
    {
        if (!_settings.Settings.AutoUpdateYtDlp) return;
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MEDIASTUDIO_APPDATA_DIR"))) return;
        _ = RunYtDlpUpdateAsync();
    }

    public async Task RunYtDlpUpdateAsync()
    {
        try
        {
            var update = await _dependencies.CheckYtDlpUpdateAsync();
            if (update is null || !update.IsNewer) return;
            if (await _dependencies.InstallYtDlpUpdateAsync(update))
                AppStatus = $"อัปเดต yt-dlp เป็นรุ่น {update.Latest} แล้ว";
        }
        catch { /* offline, rate limited or busy: try again at the next launch */ }
    }

    private async Task ConfirmAndSetupEnginesAsync()
    {
        if (IsEngineInitializing) return;
        if (_dependencies.Operations.IsMaintenance) { AppStatus = "กรุณารอให้การอัปเดตเสร็จก่อน"; return; }
        var refresh = _dependencies.IsReady;
        if (!_confirmation.ConfirmEngineDownload(refresh)) return;
        await InitializeEnginesAsync(refresh ? EngineSetupMode.RefreshAll : EngineSetupMode.InstallMissing);
    }

    private async Task InitializeEnginesAsync(EngineSetupMode mode)
    {
        if (IsEngineInitializing) return;
        if (!_dependencies.Operations.TryBeginMaintenance(out var operation))
        { AppStatus = "กรุณารอให้งานที่กำลังทำเสร็จก่อนติดตั้งส่วนประกอบ"; return; }
        using var operationLease = operation;
        IsEngineInitializing = true;
        EngineState = EngineUiState.Downloading;
        EngineProgress = 0;
        AppStatus = mode == EngineSetupMode.RefreshAll ? "กำลังดาวน์โหลดส่วนประกอบใหม่..." : "กำลังดาวน์โหลดส่วนประกอบที่จำเป็น...";
        try
        {
            var succeeded = await _dependencies.EnsureDependenciesAsync(
                new Progress<string>(message => AppStatus = SettingsViewModel.MakeEngineMessageFriendly(message)), mode: mode);
            EnginesReady = _dependencies.IsReady;
            if (succeeded) SetReadyState();
            else if (_dependencies.IsReady)
            {
                EngineState = EngineUiState.Failed;
                AppStatus = "ดาวน์โหลดไม่สำเร็จ แต่ระบบเดิมยังใช้งานได้";
                OnPropertyChanged(nameof(EngineActionLabel));
            }
            else
            {
                EngineState = EngineUiState.Failed;
                AppStatus = "เตรียมระบบไม่สำเร็จ ตรวจสอบอินเทอร์เน็ตแล้วลองอีกครั้ง";
            }
        }
        finally { IsEngineInitializing = false; }
    }

    private void RefreshEngineAvailability()
    {
        if (_dependencies.IsReady) SetReadyState();
        else SetUnavailableState("ยังไม่ได้ดาวน์โหลดส่วนประกอบที่จำเป็น");
    }

    private void SetReadyState()
    {
        EnginesReady = true;
        EngineState = EngineUiState.Ready;
        EngineProgress = 100;
        AppStatus = "ระบบดาวน์โหลดมีเดียและระบบแปลง/บีบอัดไฟล์พร้อมใช้งานแล้ว";
        OnPropertyChanged(nameof(EngineActionLabel));
        OnPropertyChanged(nameof(EngineToolTip));
    }

    private void SetUnavailableState(string message)
    {
        EnginesReady = false;
        EngineState = EngineUiState.NotInstalled;
        EngineProgress = 0;
        AppStatus = message;
        OnPropertyChanged(nameof(EngineActionLabel));
        OnPropertyChanged(nameof(EngineToolTip));
    }

    private void Navigate(string? tabName)
    {
        if (string.IsNullOrWhiteSpace(tabName)) return;
        if (RequiresEngines(tabName) && !EnginesReady)
        {
            CurrentTab = "Home";
            AppStatus = "กรุณารอให้เอนจินพร้อมก่อนเปิดเครื่องมือ";
            return;
        }
        if (tabName == "Files") tabName = _lastFilesTab;
        CurrentTab = NormalizeTab(tabName);
        if (CurrentTab is "Workspace" or "History") _lastFilesTab = CurrentTab;
        if (CurrentTab == "Trimmer") TrimmerVm.RefreshOutputAvailability();
        else if (CurrentTab == "AudioTrimmer") AudioTrimmerVm.RefreshOutputAvailability();
        else if (CurrentTab == "Workspace") Workspace.PruneMissingFiles();
        else if (CurrentTab == "History") HistoryVm.Refresh();
        if (RequiresEngines(CurrentTab)) _settings.Settings.HasCompletedOnboarding = true;
        _settings.Settings.LastVisitedTab = CurrentTab;
        _settings.SaveSettings();
    }

    /// <summary>The page the "ไฟล์ของฉัน" sidebar item opens: whichever of library / download history was open last.</summary>
    private string _lastFilesTab = "Workspace";

    private async void OnTransferRequested(MediaAsset asset, ToolDestination destination)
    {
        try
        {
            if (!EnginesReady)
            {
                Navigate("Home");
                return;
            }
            switch (destination)
            {
                case ToolDestination.Converter:
                    ConverterVm.InputContext = $"เปิดจากคลังงาน • {asset.SourceTool}";
                    ConverterVm.AddFiles(new[] { asset.FilePath });
                    Navigate("Converter");
                    break;
                case ToolDestination.VideoTrimmer when asset.Kind == MediaKind.Video:
                    Navigate("Trimmer");
                    TrimmerVm.InputContext = $"เปิดจากคลังงาน • {asset.SourceTool}";
                    await TrimmerVm.LoadFileAsync(asset.FilePath);
                    break;
                case ToolDestination.AudioTrimmer when asset.Kind is MediaKind.Video or MediaKind.Audio:
                    Navigate("AudioTrimmer");
                    AudioTrimmerVm.InputContext = $"เปิดจากคลังงาน • {asset.SourceTool}";
                    await AudioTrimmerVm.LoadFileAsync(asset.FilePath);
                    break;
            }
        }
        catch (Exception ex)
        {
            AppStatus = $"เปิดไฟล์จากคลังงานไม่สำเร็จ: {ex.Message}";
        }
    }

    private static bool RequiresEngines(string tab) => tab is "Downloader" or "Converter" or "Trimmer" or "AudioTrimmer";
    private static string NormalizeTab(string? tab) => tab is "Home" or "Downloader" or "Converter" or "Trimmer" or "AudioTrimmer" or "Workspace" or "History" or "Settings" ? tab : tab == "Files" ? "Workspace" : "Home";
}
