using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaStudio.Models;
using MediaStudio.Services;
using Microsoft.Win32;

namespace MediaStudio.ViewModels;

public sealed class AudioTrimmerViewModel : ObservableObject
{
    private string _inputContext = "เลือกไฟล์จากเครื่อง";
    public string InputContext { get => _inputContext; set => SetProperty(ref _inputContext, value); }

    private readonly FFmpegService _ffmpeg;
    private readonly SettingsService _settings;
    private readonly DependencyService _dependencies;
    private readonly MediaWorkspace _workspace;
    private CancellationTokenSource? _loadCts;

    private string _sourceFilePath = string.Empty;
    public string SourceFilePath { get => _sourceFilePath; set { if (SetProperty(ref _sourceFilePath, value)) { OnPropertyChanged(nameof(HasLoadedFile)); OnPropertyChanged(nameof(CanTrim)); } } }
    private bool _hasAnalyzedFile;
    private bool _isTrimming;
    public bool HasLoadedFile => _hasAnalyzedFile && File.Exists(SourceFilePath);
    public bool CanTrim => HasLoadedFile && !IsBusy && EndSeconds > StartSeconds;
    private string _fileName = "ยังไม่ได้เลือกไฟล์";
    public string FileName { get => _fileName; set => SetProperty(ref _fileName, value); }
    private string _previewFilePath = string.Empty;
    public string PreviewFilePath { get => _previewFilePath; set => SetProperty(ref _previewFilePath, value); }
    private double _totalSeconds = 1;
    public double TotalSeconds { get => _totalSeconds; set => SetProperty(ref _totalSeconds, value); }
    private double _startSeconds;
    public double StartSeconds { get => _startSeconds; set { if (SetProperty(ref _startSeconds, Math.Clamp(value, 0, TotalSeconds))) RaiseTimeProperties(); } }
    private double _endSeconds = 1;
    public double EndSeconds { get => _endSeconds; set { if (SetProperty(ref _endSeconds, Math.Clamp(value, 0, TotalSeconds))) RaiseTimeProperties(); } }
    private double _currentPositionSeconds;
    public double CurrentPositionSeconds { get => _currentPositionSeconds; set { if (SetProperty(ref _currentPositionSeconds, value)) OnPropertyChanged(nameof(CurrentTimeFormatted)); } }
    public string StartTimeFormatted => TimeSpan.FromSeconds(StartSeconds).ToString(@"hh\:mm\:ss\.fff");
    public string EndTimeFormatted => TimeSpan.FromSeconds(EndSeconds).ToString(@"hh\:mm\:ss\.fff");
    public string SelectionDurationFormatted => TimeSpan.FromSeconds(Math.Max(0, EndSeconds - StartSeconds)).ToString(@"hh\:mm\:ss\.fff");
    public string CurrentTimeFormatted => TimeSpan.FromSeconds(CurrentPositionSeconds).ToString(@"hh\:mm\:ss\.fff");
    private double _volumePercent = 100;
    public double VolumePercent
    {
        get => _volumePercent;
        set
        {
            if (!SetProperty(ref _volumePercent, Math.Clamp(value, 0, 200))) return;
            OnPropertyChanged(nameof(VolumeDisplay));
        }
    }
    public string VolumeDisplay
    {
        get
        {
            if (VolumePercent <= 0) return "0% (ปิดเสียง)";
            var db = 20 * Math.Log10(VolumePercent / 100d);
            return $"{VolumePercent:F0}% ({db:+0.0;-0.0;0.0} dB)";
        }
    }
    private bool _fadeEdges;
    /// <summary>Fades the first and last 20 ms of the saved clip so cutting mid-waveform does not click.</summary>
    public bool FadeEdges { get => _fadeEdges; set => SetProperty(ref _fadeEdges, value); }
    private bool _isPlaying;
    public bool IsPlaying { get => _isPlaying; set { if (SetProperty(ref _isPlaying, value)) OnPropertyChanged(nameof(PlayButtonText)); } }
    public string PlayButtonText => IsPlaying ? "หยุดชั่วคราว" : "เล่นช่วงที่เลือก";
    private bool _isBusy;
    public bool IsBusy { get => _isBusy; set { if (SetProperty(ref _isBusy, value)) OnPropertyChanged(nameof(CanTrim)); } }
    private string _statusText = "เลือกไฟล์เสียงหรือวิดีโอเพื่อเริ่มตัดเสียง";
    public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }
    private string _selectedOutputFormat = "MP3";
    public string SelectedOutputFormat { get => _selectedOutputFormat; set => SetProperty(ref _selectedOutputFormat, value); }
    private string _lastOutputPath = string.Empty;
    public string LastOutputPath { get => _lastOutputPath; set { if (SetProperty(ref _lastOutputPath, value)) OnPropertyChanged(nameof(HasOutput)); } }
    public bool HasOutput => File.Exists(LastOutputPath);

    public void RefreshOutputAvailability() => OnPropertyChanged(nameof(HasOutput));
    public ObservableCollection<double> WaveformPeaks { get; } = new();
    public ObservableCollection<string> OutputFormats { get; } = new() { "MP3", "WAV", "FLAC" };

    public event Action<TimeSpan>? RequestSeek;
    public event Action? RequestTogglePlay;
    public IAsyncRelayCommand SelectFileCommand { get; }
    public IAsyncRelayCommand StartTrimCommand { get; }
    public IRelayCommand TogglePlayCommand { get; }
    public IRelayCommand SetStartToCurrentCommand { get; }
    public IRelayCommand SetEndToCurrentCommand { get; }
    public IRelayCommand SeekToStartCommand { get; }
    public IRelayCommand SeekToEndCommand { get; }
    public IRelayCommand OpenOutputCommand { get; }
    public IRelayCommand OpenOutputFolderCommand { get; }
    public IRelayCommand SendToConverterCommand { get; }
    public IRelayCommand ResetVolumeCommand { get; }

    public AudioTrimmerViewModel(FFmpegService ffmpeg, SettingsService settings, DependencyService dependencies, MediaWorkspace workspace)
    {
        _ffmpeg = ffmpeg;
        _settings = settings;
        _dependencies = dependencies;
        _workspace = workspace;
        CleanupOldPreviews();
        SelectFileCommand = new AsyncRelayCommand(SelectFileAsync);
        StartTrimCommand = new AsyncRelayCommand(StartTrimAsync);
        TogglePlayCommand = new RelayCommand(() => RequestTogglePlay?.Invoke());
        SetStartToCurrentCommand = new RelayCommand(() => StartSeconds = CurrentPositionSeconds);
        SetEndToCurrentCommand = new RelayCommand(() => EndSeconds = Math.Max(StartSeconds + .01, CurrentPositionSeconds));
        SeekToStartCommand = new RelayCommand(() => RequestSeek?.Invoke(TimeSpan.FromSeconds(StartSeconds)));
        SeekToEndCommand = new RelayCommand(() => RequestSeek?.Invoke(TimeSpan.FromSeconds(EndSeconds)));
        OpenOutputCommand = new RelayCommand(OpenOutput);
        OpenOutputFolderCommand = new RelayCommand(OpenOutputFolder);
        SendToConverterCommand = new RelayCommand(() => Send(ToolDestination.Converter));
        ResetVolumeCommand = new RelayCommand(() => VolumePercent = 100);
    }

    private async Task SelectFileAsync()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "ไฟล์เสียงและวิดีโอ|*.mp3;*.wav;*.flac;*.m4a;*.aac;*.ogg;*.opus;*.mp4;*.mkv;*.mov;*.avi;*.webm|ไฟล์ทั้งหมด|*.*"
        };
        if (dialog.ShowDialog() == true) { InputContext = "เลือกไฟล์จากเครื่อง"; await LoadFileAsync(dialog.FileName); }
    }

    public async Task LoadFileAsync(string path)
    {
        if (!_dependencies.Operations.TryBeginWork(out var operation)) { StatusText = "กำลังอัปเดตโปรแกรมหรือส่วนประกอบ กรุณารอสักครู่"; return; }
        using var operationLease = operation;

        if (_isTrimming) return;
        _loadCts?.Cancel();
        using var load = new CancellationTokenSource();
        _loadCts = load;
        IsBusy = true;
        _hasAnalyzedFile = false;
        SourceFilePath = path;
        OnPropertyChanged(nameof(HasLoadedFile));
        OnPropertyChanged(nameof(CanTrim));
        var previousPreview = PreviewFilePath;
        PreviewFilePath = string.Empty; // Release the view's player before deleting its file.
        TryDeletePreview(previousPreview);
        FileName = Path.GetFileName(path);
        StatusText = "กำลังอ่านแทร็กเสียงและสร้างคลื่นเสียง...";
        WaveformPeaks.Clear();
        LastOutputPath = string.Empty;
        TotalSeconds = .01;
        StartSeconds = EndSeconds = CurrentPositionSeconds = 0;
        VolumePercent = 100;
        try
        {
            if (!File.Exists(path)) throw new IOException("ไม่พบไฟล์ต้นทาง");
            if (!_dependencies.IsReady && !await _dependencies.EnsureDependenciesAsync(ct: load.Token))
                throw new IOException("ไม่สามารถเตรียม FFmpeg ได้");
            load.Token.ThrowIfCancellationRequested();
            var analysis = await _ffmpeg.AnalyzeAudioAsync(path, ct: load.Token);
            if (load.IsCancellationRequested || !ReferenceEquals(_loadCts, load))
            {
                TryDeletePreview(analysis.PreviewPath);
                return;
            }
            if (!analysis.Success)
            {
                StatusText = analysis.ErrorMessage;
                return;
            }
            foreach (var peak in analysis.Peaks) WaveformPeaks.Add(peak);
            PreviewFilePath = analysis.PreviewPath;
            TotalSeconds = Math.Max(.01, analysis.Duration.TotalSeconds);
            StartSeconds = 0;
            EndSeconds = TotalSeconds;
            CurrentPositionSeconds = 0;
            VolumePercent = 100;
            var ext = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
            SelectedOutputFormat = OutputFormats.Contains(ext) ? ext : "MP3";
            _hasAnalyzedFile = true;
            OnPropertyChanged(nameof(HasLoadedFile));
            OnPropertyChanged(nameof(CanTrim)); // CanTrim depends on HasLoadedFile which changed via field, not property
            _workspace.Register(path, "ไฟล์นำเข้า", TotalSeconds);
            StatusText = $"พร้อมตัดเสียง ความยาว {TimeSpan.FromSeconds(TotalSeconds).ToString(@"hh\:mm\:ss")}";
            RequestSeek?.Invoke(TimeSpan.Zero);
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_loadCts, load)) StatusText = "ยกเลิกการอ่านเสียงแล้ว กรุณาเลือกไฟล์ใหม่";
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_loadCts, load)) StatusText = $"อ่านเสียงไม่สำเร็จ: {ex.Message} กรุณาเลือกไฟล์ใหม่";
        }
        finally
        {
            if (ReferenceEquals(_loadCts, load)) { _loadCts = null; IsBusy = false; }
        }
    }

    private static void TryDeletePreview(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private async Task StartTrimAsync()
    {
        if (!_dependencies.Operations.TryBeginWork(out var operation)) { StatusText = "กำลังอัปเดตโปรแกรมหรือส่วนประกอบ กรุณารอสักครู่"; return; }
        using var operationLease = operation;

        if (!HasLoadedFile || IsBusy) return;
        if (EndSeconds <= StartSeconds || EndSeconds > TotalSeconds + .01)
        {
            StatusText = "กรุณาเลือกช่วงเวลาให้ถูกต้อง";
            return;
        }
        _isTrimming = true;
        IsBusy = true;
        StatusText = "กำลังตัดและบันทึกเสียง...";
        try
        {
            var output = _settings.Settings.DownloadDirectory;
            Directory.CreateDirectory(output);
            var result = await _ffmpeg.TrimAudioAsync(SourceFilePath, TimeSpan.FromSeconds(StartSeconds), TimeSpan.FromSeconds(EndSeconds),
                output, SelectedOutputFormat, VolumePercent, FadeEdges);
            if (!result.Success)
            {
                StatusText = $"ตัดเสียงไม่สำเร็จ: {result.ErrorMessage}";
                return;
            }
            LastOutputPath = result.OutputPath;
            _workspace.Register(result.OutputPath, "Audio Trimmer", EndSeconds - StartSeconds);
            StatusText = $"บันทึกเสียงแล้ว: {Path.GetFileName(result.OutputPath)}";
        }
        catch (OperationCanceledException) { StatusText = "ยกเลิกการตัดเสียงแล้ว สามารถลองใหม่ได้"; }
        catch (Exception ex) { StatusText = $"ตัดเสียงไม่สำเร็จ: {ex.Message} ตรวจสอบโฟลเดอร์บันทึกแล้วลองใหม่"; }
        finally { _isTrimming = false; IsBusy = false; }
    }

    private void RaiseTimeProperties()
    {
        OnPropertyChanged(nameof(StartTimeFormatted));
        OnPropertyChanged(nameof(EndTimeFormatted));
        OnPropertyChanged(nameof(SelectionDurationFormatted));
        OnPropertyChanged(nameof(CanTrim));
    }

    private void OpenOutput()
    {
        var error = ResultFileService.Open(LastOutputPath, folder: false);
        if (!string.IsNullOrEmpty(error))
        {
            StatusText = error;
            OnPropertyChanged(nameof(HasOutput));
        }
    }

    private void OpenOutputFolder()
    {
        var error = ResultFileService.Open(LastOutputPath, folder: true);
        if (!string.IsNullOrEmpty(error))
        {
            StatusText = error;
            OnPropertyChanged(nameof(HasOutput));
        }
    }

    private void Send(ToolDestination destination)
    {
        if (!File.Exists(LastOutputPath))
        {
            OnPropertyChanged(nameof(HasOutput));
            StatusText = "ไม่พบไฟล์ผลลัพธ์ ไฟล์อาจถูกย้ายหรือลบแล้ว";
            return;
        }
        var asset = _workspace.Register(LastOutputPath, "Audio Trimmer");
        _workspace.RequestTransfer(asset, destination);
    }

    private static void CleanupOldPreviews()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(Path.GetTempPath(), "mediastudio-preview-*.mp3"))
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-1)) File.Delete(file);
        }
        catch { }
    }
}
