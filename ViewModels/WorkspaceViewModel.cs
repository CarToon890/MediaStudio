using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaStudio.Models;
using MediaStudio.Services;

namespace MediaStudio.ViewModels;

public sealed class WorkspaceViewModel : ObservableObject
{
    private readonly MediaWorkspace _workspace;
    public ObservableCollection<MediaAsset> Assets => _workspace.Assets;
    private string _statusText = string.Empty;
    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }
    public bool HasAssets => Assets.Count > 0;
    public IRelayCommand<MediaAsset> OpenFileCommand { get; }
    public IRelayCommand<MediaAsset> OpenFolderCommand { get; }
    public IRelayCommand<MediaAsset> RemoveCommand { get; }
    public IRelayCommand<MediaAsset> SendToConverterCommand { get; }
    public IRelayCommand<MediaAsset> SendToVideoTrimmerCommand { get; }
    public IRelayCommand<MediaAsset> SendToAudioTrimmerCommand { get; }

    public WorkspaceViewModel(MediaWorkspace workspace)
    {
        _workspace = workspace;
        Assets.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasAssets));
        OpenFileCommand = new RelayCommand<MediaAsset>(asset => OpenAsset(asset, folder: false));
        OpenFolderCommand = new RelayCommand<MediaAsset>(asset => OpenAsset(asset, folder: true));
        RemoveCommand = new RelayCommand<MediaAsset>(_workspace.Remove);
        SendToConverterCommand = new RelayCommand<MediaAsset>(x => TransferAsset(x, ToolDestination.Converter));
        SendToVideoTrimmerCommand = new RelayCommand<MediaAsset>(x => TransferAsset(x, ToolDestination.VideoTrimmer));
        SendToAudioTrimmerCommand = new RelayCommand<MediaAsset>(x => TransferAsset(x, ToolDestination.AudioTrimmer));
    }

    private void OpenAsset(MediaAsset? asset, bool folder)
    {
        var error = ResultFileService.Open(asset?.FilePath ?? string.Empty, folder);
        StatusText = error;
        if (!string.IsNullOrEmpty(error)) _workspace.PruneMissingFiles();
    }

    private void TransferAsset(MediaAsset? asset, ToolDestination destination)
    {
        if (asset == null) return;
        if (!System.IO.File.Exists(asset.FilePath))
        {
            StatusText = "ไม่พบไฟล์ผลลัพธ์ ไฟล์อาจถูกย้ายหรือลบแล้ว";
            _workspace.PruneMissingFiles();
            return;
        }
        _workspace.RequestTransfer(asset, destination);
    }
}
