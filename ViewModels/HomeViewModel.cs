using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaStudio.Models;
using MediaStudio.Services;

namespace MediaStudio.ViewModels;

public sealed class HomeViewModel : ObservableObject
{
    public ObservableCollection<MediaAsset> RecentAssets { get; }
    public event Action<string>? NavigationRequested;
    public IRelayCommand<string> OpenToolCommand { get; }
    public IRelayCommand<MediaAsset> OpenAssetCommand { get; }
    public IRelayCommand<MediaAsset> OpenAssetFolderCommand { get; }

    private string _openError = string.Empty;
    /// <summary>Why a recent file could not be opened (moved or deleted), shown under the list.</summary>
    public string OpenError { get => _openError; private set { if (SetProperty(ref _openError, value)) OnPropertyChanged(nameof(HasOpenError)); } }
    public bool HasOpenError => !string.IsNullOrEmpty(OpenError);

    public HomeViewModel(MediaWorkspace workspace)
    {
        RecentAssets = workspace.Assets;
        OpenAssetCommand = new RelayCommand<MediaAsset>(a => OpenError = ResultFileService.Open(a?.FilePath ?? string.Empty, false));
        OpenAssetFolderCommand = new RelayCommand<MediaAsset>(a => OpenError = ResultFileService.Open(a?.FilePath ?? string.Empty, true));
        OpenToolCommand = new RelayCommand<string>(tab =>
        {
            if (!string.IsNullOrWhiteSpace(tab)) NavigationRequested?.Invoke(tab);
        });
    }
}
