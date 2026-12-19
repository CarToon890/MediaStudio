using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaStudio.Models;
using MediaStudio.Services;
using Microsoft.Win32;

namespace MediaStudio.ViewModels;

public class ConverterViewModel : ObservableObject
{
    private string _inputContext = "เลือกไฟล์จากเครื่อง";
    public string InputContext { get => _inputContext; set => SetProperty(ref _inputContext, value); }

    private readonly FFmpegService _ffmpegService;
    private readonly SettingsService _settingsService;
    private readonly DependencyService _dependencyService;
    private readonly MediaWorkspace _workspace;
    private CancellationTokenSource? _convertCts;
    private readonly HashSet<ConversionItem> _observedItems = new();

    private string _selectedTargetFormat = "MP4";
    public string SelectedTargetFormat
    {
        get => _selectedTargetFormat;
        set
        {
            if (SetProperty(ref _selectedTargetFormat, value))
            {
                OnPropertyChanged(nameof(CanCompressVideo));
                if (!CanCompressVideo) IsCompressEnabled = false;
                OnPropertyChanged(nameof(SummaryText));
            }
        }
    }

    public bool CanCompressVideo => SelectedTargetFormat is "MP4" or "MKV";

    private bool _isCompressEnabled;
    public bool IsCompressEnabled { get => _isCompressEnabled; set { if (SetProperty(ref _isCompressEnabled, value)) OnPropertyChanged(nameof(SummaryText)); } }

    private int _targetSizeMb = 25;
    public int TargetSizeMb { get => _targetSizeMb; set { if (SetProperty(ref _targetSizeMb, value)) OnPropertyChanged(nameof(SummaryText)); } }

    /// <summary>One line saying what "start" will do with the current settings, e.g. "MP4 ไม่เกิน 20 MB สำหรับ Discord".</summary>
    public string SummaryText => Summarize(SelectedTargetFormat, IsCompressEnabled && CanCompressVideo, TargetSizeMb);

    internal static string Summarize(string format, bool compress, int targetMb)
    {
        if (!compress) return format is "MP3" or "WAV" or "FLAC" ? $"{format} เสียงอย่างเดียว" : format == "GIF" ? "GIF ภาพเคลื่อนไหว" : $"{format} คงคุณภาพเดิม ไม่บีบอัด";
        var app = targetMb == UploadLimit.Discord.Megabytes ? $" สำหรับ {UploadLimit.Discord.App}" : targetMb == UploadLimit.Line.Megabytes ? $" สำหรับ {UploadLimit.Line.App}" : string.Empty;
        return $"{format} ไม่เกิน {targetMb} MB{app}";
    }

    private bool _isConverting;
    public bool IsConverting { get => _isConverting; set { if (SetProperty(ref _isConverting, value)) StartConversionCommand?.NotifyCanExecuteChanged(); } }

    private string _statusText = "ลากไฟล์มาวางหรือกดเลือกไฟล์เพื่อเริ่มต้นแปลงไฟล์";
    public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }

    public ObservableCollection<string> TargetFormats { get; } = new()
    {
        "MP4",
        "MP3",
        "MKV",
        "GIF",
        "WAV",
        "FLAC"
    };

    public ObservableCollection<ConversionItem> ConversionList { get; } = new();

    public int ActiveConversionsCount => ConversionList.Count(i => i.IsRunning);
    public bool HasConversionItems => ConversionList.Count > 0;

    public IRelayCommand SelectFilesCommand { get; }
    public IAsyncRelayCommand StartConversionCommand { get; }
    public IRelayCommand<ConversionItem> RemoveItemCommand { get; }
    public IRelayCommand ClearCompletedCommand { get; }
    public IRelayCommand<ConversionItem> OpenOutputFolderCommand { get; }
    public IRelayCommand<ConversionItem> PlayItemCommand { get; }
    public IRelayCommand<ConversionItem> CancelTaskCommand { get; }
    public IRelayCommand CancelAllCommand { get; }
    public IRelayCommand<UploadLimit> ApplyUploadLimitCommand { get; }
    public string DiscordPresetLabel => $"Discord ({UploadLimit.Discord.Megabytes} MB)";
    public string LinePresetLabel => $"LINE ({UploadLimit.Line.Megabytes} MB)";
    public UploadLimit DiscordLimit => UploadLimit.Discord;
    public UploadLimit LineLimit => UploadLimit.Line;
    public IRelayCommand<ConversionItem> SendToVideoTrimmerCommand { get; }
    public IRelayCommand<ConversionItem> SendToAudioTrimmerCommand { get; }

    public ConverterViewModel(FFmpegService ffmpegService, SettingsService settingsService, DependencyService dependencyService, MediaWorkspace workspace)
    {
        _ffmpegService = ffmpegService;
        _settingsService = settingsService;
        _dependencyService = dependencyService;
        _workspace = workspace;

        SelectFilesCommand = new RelayCommand(SelectFiles);
        StartConversionCommand = new AsyncRelayCommand(StartConversionAsync, () => !IsConverting && ConversionList.Any(i => i.Status != TaskState.Completed && !i.IsRunning));
        RemoveItemCommand = new RelayCommand<ConversionItem>(RemoveItem);
        ClearCompletedCommand = new RelayCommand(ClearCompleted);
        OpenOutputFolderCommand = new RelayCommand<ConversionItem>(OpenOutputFolder);
        PlayItemCommand = new RelayCommand<ConversionItem>(PlayItem);
        CancelTaskCommand = new RelayCommand<ConversionItem>(CancelTask);
        CancelAllCommand = new RelayCommand(CancelAll);
        ApplyUploadLimitCommand = new RelayCommand<UploadLimit>(ApplyUploadLimit);
        SendToVideoTrimmerCommand = new RelayCommand<ConversionItem>(item => Send(item, ToolDestination.VideoTrimmer));
        SendToAudioTrimmerCommand = new RelayCommand<ConversionItem>(item => Send(item, ToolDestination.AudioTrimmer));

        ConversionList.CollectionChanged += (s, e) =>
        {
            OnPropertyChanged(nameof(ActiveConversionsCount));
            OnPropertyChanged(nameof(HasConversionItems));
            foreach (var item in _observedItems.Where(item => !ConversionList.Contains(item)).ToList())
            {
                item.PropertyChanged -= ItemStateChanged;
                _observedItems.Remove(item);
            }
            foreach (var item in ConversionList.Where(item => !_observedItems.Contains(item)))
            {
                item.PropertyChanged += ItemStateChanged;
                _observedItems.Add(item);
            }
            StartConversionCommand.NotifyCanExecuteChanged();
        };
    }

    private void ItemStateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ConversionItem.Status) or nameof(ConversionItem.IsRunning))
        {
            OnPropertyChanged(nameof(ActiveConversionsCount));
            StartConversionCommand.NotifyCanExecuteChanged();
        }
    }

    private void SelectFiles()
    {
        var openFileDialog = new OpenFileDialog
        {
            Multiselect = true,
            Filter = "Media Files (*.mp4;*.mkv;*.mov;*.avi;*.webm;*.mp3;*.wav;*.flac)|*.mp4;*.mkv;*.mov;*.avi;*.webm;*.mp3;*.wav;*.flac|All Files (*.*)|*.*"
        };

        if (openFileDialog.ShowDialog() == true)
        {
            InputContext = "เลือกไฟล์จากเครื่อง";
            AddFiles(openFileDialog.FileNames);
        }
    }

    public void AddFiles(string[] filePaths)
    {
        foreach (var path in filePaths)
        {
            if (File.Exists(path) && !ConversionList.Any(c => c.SourceFilePath == path))
            {
                var fileInfo = new FileInfo(path);
                var sizeMb = fileInfo.Length / (1024.0 * 1024.0);

                var item = new ConversionItem
                {
                    SourceFilePath = path,
                    FileName = fileInfo.Name,
                    FileSizeFormatted = sizeMb >= 1024 ? $"{sizeMb / 1024:F2} GB" : $"{sizeMb:F1} MB",
                    TargetFormat = SelectedTargetFormat,
                    CompressVideo = IsCompressEnabled,
                    TargetSizeMb = TargetSizeMb,
                    Status = TaskState.Queued,
                    StatusMessage = "พร้อมแปลงไฟล์"
                };

                ConversionList.Add(item);
                _workspace.Register(path, "ไฟล์นำเข้า");
            }
        }

        OnPropertyChanged(nameof(ActiveConversionsCount));
        StatusText = $"มีไฟล์ในรายการ {ConversionList.Count} ไฟล์";
    }

    private async Task StartConversionAsync()
    {
        if (!_dependencyService.Operations.TryBeginWork(out var operation)) { StatusText = "กำลังอัปเดตโปรแกรมหรือส่วนประกอบ กรุณารอสักครู่"; return; }
        using var operationLease = operation;

        if (IsConverting || !ConversionList.Any(i => i.Status != TaskState.Completed && !i.IsRunning)) return;

        var outputFolder = _settingsService.Settings.DownloadDirectory;
        IsConverting = true;
        StatusText = "กำลังเริ่มกระบวนการแปลงไฟล์...";
        using var batchCts = new CancellationTokenSource();
        _convertCts = batchCts;
        var pendingItems = ConversionList.Where(i => i.Status != TaskState.Completed).ToList();
        var targetFormat = SelectedTargetFormat;
        var compressVideo = IsCompressEnabled && CanCompressVideo;
        var targetSizeMb = TargetSizeMb;

        try
        {
            if (!_dependencyService.IsReady)
            {
                StatusText = "กำลังเตรียมเอนจิน FFmpeg...";
                if (!await _dependencyService.EnsureDependenciesAsync(ct: batchCts.Token))
                {
                    batchCts.Token.ThrowIfCancellationRequested();
                    StatusText = "ไม่สามารถเตรียมเอนจินได้ กรุณาลองใหม่";
                    return;
                }
            }

            batchCts.Token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(outputFolder);
            var useNvenc = _settingsService.Settings.EnableHardwareAcceleration;

            foreach (var item in pendingItems)
            {
                batchCts.Token.ThrowIfCancellationRequested();
                // Removed items must not run; newly added items wait for the next batch.
                if (!ConversionList.Contains(item)) continue;

                item.TargetFormat = targetFormat;
                item.CompressVideo = compressVideo;
                item.TargetSizeMb = targetSizeMb;

                using var itemCts = CancellationTokenSource.CreateLinkedTokenSource(batchCts.Token);
                item.Cts = itemCts;
                try
                {
                    var result = await _ffmpegService.ConvertAsync(item, outputFolder, useNvenc, itemCts.Token);
                    if (result.Success) _workspace.Register(result.OutputPath, "Converter");
                }
                finally
                {
                    item.Cts = null;
                }
            }

            batchCts.Token.ThrowIfCancellationRequested();
            StatusText = ConversionList.Any(i => i.Status == TaskState.Queued)
                ? "แปลงไฟล์ชุดนี้เสร็จแล้ว มีไฟล์ใหม่รอเริ่มแปลง"
                : "ดำเนินการแปลงไฟล์ในคิวเรียบร้อยแล้ว";
        }
        catch (OperationCanceledException)
        {
            StatusText = "ยกเลิกการแปลงไฟล์ทั้งหมดแล้ว";
        }
        catch (Exception ex)
        {
            StatusText = $"เกิดข้อผิดพลาด: {ex.Message}";
        }
        finally
        {
            _convertCts = null;
            IsConverting = false;
            OnPropertyChanged(nameof(ActiveConversionsCount));
        }
    }

    private void PlayItem(ConversionItem? item)
    {
        var error = ResultFileService.Open(item?.OutputPath ?? string.Empty, folder: false);
        if (!string.IsNullOrEmpty(error)) { StatusText = error; if (item != null) item.StatusMessage = error; }
    }

    // Shortcut to the existing size-targeted compression: MP4 + compress + the app's upload limit.
    private void ApplyUploadLimit(UploadLimit? limit)
    {
        if (limit is null || IsConverting) return;
        SelectedTargetFormat = "MP4";
        IsCompressEnabled = true;
        TargetSizeMb = limit.Megabytes;
        StatusText = $"ตั้งบีบอัดเป็น MP4 ไม่เกิน {limit.Megabytes} MB สำหรับส่งใน {limit.App}";
    }

    private void CancelTask(ConversionItem? item)
    {
        if (item != null && item.IsRunning)
        {
            try
            {
                item.Cts?.Cancel();
                item.Status = TaskState.Cancelled;
                item.StatusMessage = "ยกเลิกโดยผู้ใช้";
                OnPropertyChanged(nameof(ActiveConversionsCount));
            }
            catch { }
        }
    }

    private void CancelAll()
    {
        _convertCts?.Cancel();
        foreach (var item in ConversionList.Where(c => c.IsRunning))
        {
            item.Cts?.Cancel();
            item.Status = TaskState.Cancelled;
            item.StatusMessage = "ยกเลิกโดยผู้ใช้";
        }
        StatusText = "ยกเลิกการแปลงไฟล์ทั้งหมดแล้ว";
        OnPropertyChanged(nameof(ActiveConversionsCount));
    }

    private void RemoveItem(ConversionItem? item)
    {
        if (item != null)
        {
            if (item.IsRunning)
            {
                CancelTask(item);
            }
            ConversionList.Remove(item);
            OnPropertyChanged(nameof(ActiveConversionsCount));
        }
    }

    private void ClearCompleted()
    {
        var completed = ConversionList.Where(c => c.Status == TaskState.Completed).ToList();
        foreach (var item in completed) ConversionList.Remove(item);
        OnPropertyChanged(nameof(ActiveConversionsCount));
    }

    private void OpenOutputFolder(ConversionItem? item)
    {
        var error = ResultFileService.Open(item?.OutputPath ?? string.Empty, folder: true);
        if (!string.IsNullOrEmpty(error)) { StatusText = error; if (item != null) item.StatusMessage = error; }
    }

    private void Send(ConversionItem? item, ToolDestination destination)
    {
        if (item == null || !item.IsCompleted || !File.Exists(item.OutputPath)) return;
        var asset = _workspace.Register(item.OutputPath, "Converter");
        _workspace.RequestTransfer(asset, destination);
    }
}
