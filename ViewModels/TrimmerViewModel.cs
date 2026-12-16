using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaStudio.Models;
using MediaStudio.Services;
using Microsoft.Win32;

namespace MediaStudio.ViewModels;

public class TrimmerViewModel : ObservableObject
{
    private string _inputContext = "เลือกไฟล์จากเครื่อง";
    public string InputContext { get => _inputContext; set => SetProperty(ref _inputContext, value); }

    private readonly FFmpegService _ffmpegService;
    private readonly SettingsService _settingsService;
    private readonly DependencyService _dependencyService;
    private readonly MediaWorkspace _workspace;

    private string _sourceFilePath = string.Empty;
    public string SourceFilePath 
    { 
        get => _sourceFilePath; 
        set 
        { 
            if (SetProperty(ref _sourceFilePath, value))
            {
                OnPropertyChanged(nameof(HasLoadedFile));
            }
        } 
    }

    private bool _hasAnalyzedFile;
    public bool HasLoadedFile => _hasAnalyzedFile && File.Exists(SourceFilePath);
    public bool CanEdit => HasLoadedFile && !IsTrimming && !IsLoading;
    private bool _isLoading;
    public bool IsLoading { get => _isLoading; private set { if (SetProperty(ref _isLoading, value)) RefreshReadiness(); } }
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _frameCts;

    private byte[]? _previewFrameBytes;
    public byte[]? PreviewFrameBytes
    {
        get => _previewFrameBytes;
        private set => SetProperty(ref _previewFrameBytes, value);
    }

    private void RefreshReadiness()
    {
        OnPropertyChanged(nameof(HasLoadedFile));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(StartTimeFormatted));
        OnPropertyChanged(nameof(EndTimeFormatted));
        OnPropertyChanged(nameof(TrimDurationFormatted));
        OnPropertyChanged(nameof(CurrentPositionFormatted));
        OnPropertyChanged(nameof(TotalDurationFormatted));
        StartTrimCommand?.NotifyCanExecuteChanged();
        TogglePlayCommand?.NotifyCanExecuteChanged();
        SetStartToCurrentCommand?.NotifyCanExecuteChanged();
        SetEndToCurrentCommand?.NotifyCanExecuteChanged();
        SeekToStartCommand?.NotifyCanExecuteChanged();
        SeekToEndCommand?.NotifyCanExecuteChanged();
        NudgeBackwardCommand?.NotifyCanExecuteChanged();
        NudgeForwardCommand?.NotifyCanExecuteChanged();
        SelectFileCommand?.NotifyCanExecuteChanged();
    }

    private string _fileName = "ยังไม่ได้เลือกไฟล์วิดีโอ";
    public string FileName { get => _fileName; set => SetProperty(ref _fileName, value); }

    private TimeSpan _totalDuration = TimeSpan.Zero;
    public TimeSpan TotalDuration { get => _totalDuration; set => SetProperty(ref _totalDuration, value); }

    private double _totalSeconds;
    public double TotalSeconds { get => _totalSeconds; set => SetProperty(ref _totalSeconds, value); }

    private bool _isPlaying;
    public bool IsPlaying { get => _isPlaying; set => SetProperty(ref _isPlaying, value); }

    private double _currentPositionSeconds;
    public double CurrentPositionSeconds
    {
        get => _currentPositionSeconds;
        set
        {
            if (SetProperty(ref _currentPositionSeconds, value))
            {
                OnPropertyChanged(nameof(CurrentPositionFormatted));
            }
        }
    }

    public string CurrentPositionFormatted => !HasLoadedFile ? "--:--:--" : TimeSpan.FromSeconds(CurrentPositionSeconds).ToString(@"hh\:mm\:ss\.f");
    public string TotalDurationFormatted => !HasLoadedFile ? "--:--:--" : TotalDuration.ToString(@"hh\:mm\:ss\.f");

    private double _startSeconds;
    public double StartSeconds
    {
        get => _startSeconds;
        set
        {
            var clamped = TotalSeconds > 0 ? Math.Clamp(value, 0, Math.Max(0, TotalSeconds - 0.1)) : 0;
            if (SetProperty(ref _startSeconds, clamped))
            {
                OnPropertyChanged(nameof(StartTimeFormatted));
                OnPropertyChanged(nameof(TrimDurationFormatted));
                if (clamped >= EndSeconds && TotalSeconds > 0)
                {
                    EndSeconds = Math.Min(TotalSeconds, clamped + 1);
                }
            }
        }
    }

    private double _endSeconds;
    public double EndSeconds
    {
        get => _endSeconds;
        set
        {
            var minEnd = TotalSeconds > 0 ? Math.Min(TotalSeconds, StartSeconds + 0.1) : 0;
            var clamped = TotalSeconds > 0 ? Math.Clamp(value, minEnd, TotalSeconds) : 0;
            if (SetProperty(ref _endSeconds, clamped))
            {
                OnPropertyChanged(nameof(EndTimeFormatted));
                OnPropertyChanged(nameof(TrimDurationFormatted));
            }
        }
    }

    private bool _isTrimming;
    public bool IsTrimming { get => _isTrimming; set { if (SetProperty(ref _isTrimming, value)) RefreshReadiness(); } }

    private string _statusText = "เลือกไฟล์วิดีโอเพื่อเริ่มต้นตัดคลิป";
    public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }

    private string _lastTrimmedPath = string.Empty;
    public string LastTrimmedPath
    {
        get => _lastTrimmedPath;
        set
        {
            if (SetProperty(ref _lastTrimmedPath, value))
            {
                OnPropertyChanged(nameof(HasLastTrimmedPath));
            }
        }
    }

    public bool HasLastTrimmedPath => File.Exists(LastTrimmedPath);

    public void RefreshOutputAvailability() => OnPropertyChanged(nameof(HasLastTrimmedPath));

    public string StartTimeFormatted => !HasLoadedFile ? "--:--:--" : TimeSpan.FromSeconds(StartSeconds).ToString(@"hh\:mm\:ss\.f");
    public string EndTimeFormatted => !HasLoadedFile ? "--:--:--" : TimeSpan.FromSeconds(EndSeconds).ToString(@"hh\:mm\:ss\.f");
    public string TrimDurationFormatted => !HasLoadedFile ? "--:--:--" : TimeSpan.FromSeconds(Math.Max(0, EndSeconds - StartSeconds)).ToString(@"hh\:mm\:ss\.f");

    public event Action<TimeSpan>? RequestSeek;
    public event Action? RequestTogglePlay;

    public IAsyncRelayCommand SelectFileCommand { get; }
    public IAsyncRelayCommand StartTrimCommand { get; }
    public IRelayCommand OpenLastTrimmedFolderCommand { get; }
    public IRelayCommand PlayLastTrimmedCommand { get; }
    public IRelayCommand TogglePlayCommand { get; }
    public IRelayCommand SetStartToCurrentCommand { get; }
    public IRelayCommand SetEndToCurrentCommand { get; }
    public IRelayCommand SeekToStartCommand { get; }
    public IRelayCommand SeekToEndCommand { get; }
    public IRelayCommand NudgeBackwardCommand { get; }
    public IRelayCommand NudgeForwardCommand { get; }
    public IRelayCommand SendToConverterCommand { get; }
    public IRelayCommand SendToAudioTrimmerCommand { get; }

    public TrimmerViewModel(FFmpegService ffmpegService, SettingsService settingsService, DependencyService dependencyService, MediaWorkspace workspace)
    {
        _ffmpegService = ffmpegService;
        _settingsService = settingsService;
        _dependencyService = dependencyService;
        _workspace = workspace;

        SelectFileCommand = new AsyncRelayCommand(SelectFileAsync, () => !IsTrimming);
        StartTrimCommand = new AsyncRelayCommand(StartTrimAsync, () => CanEdit);
        OpenLastTrimmedFolderCommand = new RelayCommand(OpenLastTrimmedFolder);
        PlayLastTrimmedCommand = new RelayCommand(PlayLastTrimmed);
        TogglePlayCommand = new RelayCommand(() => RequestTogglePlay?.Invoke(), () => CanEdit);
        SetStartToCurrentCommand = new RelayCommand(() => StartSeconds = CurrentPositionSeconds, () => CanEdit);
        SetEndToCurrentCommand = new RelayCommand(() => EndSeconds = Math.Max(StartSeconds + 0.1, CurrentPositionSeconds), () => CanEdit);
        SeekToStartCommand = new RelayCommand(() => RequestSeek?.Invoke(TimeSpan.FromSeconds(StartSeconds)), () => CanEdit);
        SeekToEndCommand = new RelayCommand(() => RequestSeek?.Invoke(TimeSpan.FromSeconds(EndSeconds)), () => CanEdit);
        NudgeBackwardCommand = new RelayCommand(() => RequestSeek?.Invoke(TimeSpan.FromSeconds(Math.Max(0, CurrentPositionSeconds - 1))), () => CanEdit);
        NudgeForwardCommand = new RelayCommand(() => RequestSeek?.Invoke(TimeSpan.FromSeconds(Math.Min(TotalSeconds, CurrentPositionSeconds + 1))), () => CanEdit);
        SendToConverterCommand = new RelayCommand(() => Send(ToolDestination.Converter));
        SendToAudioTrimmerCommand = new RelayCommand(() => Send(ToolDestination.AudioTrimmer));
    }

    private async Task SelectFileAsync()
    {
        var openFileDialog = new OpenFileDialog
        {
            Filter = "Video Files (*.mp4;*.mkv;*.mov;*.avi;*.webm)|*.mp4;*.mkv;*.mov;*.avi;*.webm|All Files (*.*)|*.*"
        };

        if (openFileDialog.ShowDialog() == true)
        {
            InputContext = "เลือกไฟล์จากเครื่อง";
            await LoadFileAsync(openFileDialog.FileName);
        }
    }

    public async Task LoadFileAsync(string filePath)
    {
        if (!_dependencyService.Operations.TryBeginWork(out var operation)) { StatusText = "กำลังอัปเดตโปรแกรมหรือส่วนประกอบ กรุณารอสักครู่"; return; }
        using var operationLease = operation;

        if (IsTrimming) return;
        _loadCts?.Cancel();
        _frameCts?.Cancel();
        using var load = new CancellationTokenSource();
        _loadCts = load;
        _hasAnalyzedFile = false;
        IsPlaying = false;
        PreviewFrameBytes = null;
        SourceFilePath = string.Empty;
        TotalDuration = TimeSpan.Zero;
        TotalSeconds = StartSeconds = EndSeconds = CurrentPositionSeconds = 0;
        LastTrimmedPath = string.Empty;
        FileName = Path.GetFileName(filePath);
        IsLoading = true;
        RefreshReadiness();
        StatusText = "กำลังอ่านข้อมูลความยาววิดีโอ...";
        try
        {
            if (!File.Exists(filePath)) throw new IOException("ไม่พบไฟล์ต้นทาง");
            if (!_dependencyService.IsReady && !await _dependencyService.EnsureDependenciesAsync(ct: load.Token))
                throw new IOException("ไม่สามารถเตรียม FFmpeg ได้");
            load.Token.ThrowIfCancellationRequested();
            var duration = await _ffmpegService.GetDurationAsync(filePath, load.Token);
            load.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_loadCts, load)) return;
            if (duration.TotalSeconds <= 0) throw new IOException("ไม่สามารถอ่านความยาววิดีโอได้ ไฟล์อาจเสียหายหรือไม่รองรับ");
            TotalDuration = duration;
            TotalSeconds = duration.TotalSeconds;
            EndSeconds = Math.Min(10, TotalSeconds);
            PreviewFrameBytes = await _ffmpegService.ExtractPreviewFrameAsync(filePath, TimeSpan.Zero, load.Token);
            load.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_loadCts, load)) return;
            SourceFilePath = filePath;
            _hasAnalyzedFile = true;
            RefreshReadiness();
            _workspace.Register(filePath, "ไฟล์นำเข้า");
            StatusText = $"โหลดไฟล์สำเร็จ: ความยาวทั้งหมด {duration:hh\\:mm\\:ss}";
            RequestSeek?.Invoke(TimeSpan.Zero);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ReferenceEquals(_loadCts, load)) StatusText = $"อ่านวิดีโอไม่สำเร็จ: {ex.Message} กรุณาเลือกไฟล์ใหม่";
        }
        finally
        {
            if (ReferenceEquals(_loadCts, load)) { _loadCts = null; IsLoading = false; RefreshReadiness(); }
        }
    }

    private async Task StartTrimAsync()
    {
        if (!_dependencyService.Operations.TryBeginWork(out var operation)) { StatusText = "กำลังอัปเดตโปรแกรมหรือส่วนประกอบ กรุณารอสักครู่"; return; }
        using var operationLease = operation;

        if (!CanEdit) return;

        if (StartSeconds < 0 || EndSeconds <= StartSeconds || EndSeconds > TotalSeconds)
        {
            StatusText = "เวลาสิ้นสุดต้องมากกว่าเวลาเริ่มต้น";
            return;
        }

        IsTrimming = true;
        StatusText = "กำลังตัดคลิปให้ตรงเวลาที่เลือก...";

        try
        {
            var outputFolder = _settingsService.Settings.DownloadDirectory;
            Directory.CreateDirectory(outputFolder);

            var start = TimeSpan.FromSeconds(StartSeconds);
            var end = TimeSpan.FromSeconds(EndSeconds);

            var result = await _ffmpegService.TrimVideoAsync(SourceFilePath, start, end, outputFolder);

            if (result.Success)
            {
                var requested = (end - start).TotalSeconds;
                var actual = (await _ffmpegService.GetDurationAsync(result.OutputPath)).TotalSeconds;
                StatusText = DescribeTrimResult(requested, actual, result.Detail);
                LastTrimmedPath = result.OutputPath;
                _workspace.Register(result.OutputPath, "Video Trimmer", actual > 0 ? actual : requested);
            }
            else
            {
                StatusText = $"ตัดวิดีโอไม่สำเร็จ: {result.ErrorMessage}";
            }
        }
        catch (OperationCanceledException) { StatusText = "ยกเลิกการตัดวิดีโอแล้ว สามารถลองใหม่ได้"; }
        catch (Exception ex) { StatusText = $"ตัดวิดีโอไม่สำเร็จ: {ex.Message} ตรวจสอบโฟลเดอร์บันทึกแล้วลองใหม่"; }
        finally { IsTrimming = false; }
    }

    /// <summary>Reports the real length of the output so a mismatch with the selection is never hidden.</summary>
    public static string DescribeTrimResult(double requestedSeconds, double actualSeconds, string detail)
    {
        var suffix = string.IsNullOrWhiteSpace(detail) ? string.Empty : $" • {detail}";
        if (actualSeconds <= 0) return $"ตัดวิดีโอเสร็จสมบูรณ์{suffix}";
        var length = TimeSpan.FromSeconds(actualSeconds).ToString(@"hh\:mm\:ss\.f");
        if (Math.Abs(actualSeconds - requestedSeconds) > 0.5)
            return $"ตัดวิดีโอเสร็จ แต่ไฟล์ยาว {length} ไม่ตรงกับช่วงที่เลือก ({TimeSpan.FromSeconds(requestedSeconds):hh\\:mm\\:ss\\.f}){suffix}";
        return $"ตัดวิดีโอเสร็จสมบูรณ์ ความยาว {length}{suffix}";
    }

    private void Send(ToolDestination destination)
    {
        if (!File.Exists(LastTrimmedPath))
        {
            OnPropertyChanged(nameof(HasLastTrimmedPath));
            StatusText = "ไม่พบไฟล์ผลลัพธ์ ไฟล์อาจถูกย้ายหรือลบแล้ว";
            return;
        }
        var asset = _workspace.Register(LastTrimmedPath, "Video Trimmer");
        _workspace.RequestTransfer(asset, destination);
    }

    private void PlayLastTrimmed()
    {
        var error = ResultFileService.Open(LastTrimmedPath, folder: false);
        if (!string.IsNullOrEmpty(error))
        {
            StatusText = error;
            OnPropertyChanged(nameof(HasLastTrimmedPath));
        }
    }

    public Task StreamPreviewAsync(TimeSpan startPosition, double fps, Func<byte[], int, Task> onFrame, CancellationToken ct)
        => _ffmpegService.StreamPreviewFramesAsync(SourceFilePath, startPosition, fps, onFrame, ct);

    public async void RequestPreviewFrame(TimeSpan position)
    {
        if (!HasLoadedFile || IsPlaying) return;
        _frameCts?.Cancel();
        using var frameCts = new CancellationTokenSource();
        _frameCts = frameCts;
        try
        {
            await Task.Delay(90, frameCts.Token);
            var bytes = await _ffmpegService.ExtractPreviewFrameAsync(SourceFilePath, position, frameCts.Token);
            if (!frameCts.IsCancellationRequested && ReferenceEquals(_frameCts, frameCts) && bytes != null)
                PreviewFrameBytes = bytes;
        }
        catch (OperationCanceledException) { }
        catch { }
        finally
        {
            if (ReferenceEquals(_frameCts, frameCts)) _frameCts = null;
        }
    }

    private void OpenLastTrimmedFolder()
    {
        var error = ResultFileService.Open(LastTrimmedPath, folder: true);
        if (!string.IsNullOrEmpty(error))
        {
            StatusText = error;
            OnPropertyChanged(nameof(HasLastTrimmedPath));
        }
    }
}
