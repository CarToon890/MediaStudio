using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaStudio.Services;

namespace MediaStudio.ViewModels;

public sealed class DownloadHistoryViewModel : ObservableObject
{
    private readonly DownloadHistoryService _history;
    private string _search = string.Empty;
    private string _status = string.Empty;
    private bool _confirmingClear;

    public ICollectionView View { get; }
    public ObservableCollection<DownloadHistoryEntry> Entries => _history.Entries;
    public DownloadHistoryService History => _history;
    public bool HasEntries => Entries.Count > 0;
    public bool HasVisibleEntries => !View.IsEmpty;
    public bool IsSearching => !string.IsNullOrWhiteSpace(_search);
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public bool ConfirmingClear { get => _confirmingClear; private set => SetProperty(ref _confirmingClear, value); }

    public string Search
    {
        get => _search;
        set { if (SetProperty(ref _search, value)) { View.Refresh(); OnPropertyChanged(nameof(HasVisibleEntries)); OnPropertyChanged(nameof(IsSearching)); } }
    }

    /// <summary>Raised when the user wants to download an entry's link again; the shell opens the Downloader.</summary>
    public event Action<string>? RedownloadRequested;

    public IRelayCommand<DownloadHistoryEntry> OpenFileCommand { get; }
    public IRelayCommand<DownloadHistoryEntry> OpenFolderCommand { get; }
    public IRelayCommand<DownloadHistoryEntry> RedownloadCommand { get; }
    public IRelayCommand<DownloadHistoryEntry> RemoveCommand { get; }
    public IRelayCommand AskClearCommand { get; }
    public IRelayCommand ConfirmClearCommand { get; }
    public IRelayCommand CancelClearCommand { get; }

    public DownloadHistoryViewModel(DownloadHistoryService history)
    {
        _history = history;
        View = CollectionViewSource.GetDefaultView(_history.Entries);
        View.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DownloadHistoryEntry.DateGroup)));
        View.SortDescriptions.Add(new SortDescription(nameof(DownloadHistoryEntry.CompletedAt), ListSortDirection.Descending));
        View.Filter = o => o is DownloadHistoryEntry e && Matches(e, _search);
        _history.Entries.CollectionChanged += (_, _) => { OnPropertyChanged(nameof(HasEntries)); OnPropertyChanged(nameof(HasVisibleEntries)); };
        OpenFileCommand = new RelayCommand<DownloadHistoryEntry>(e => Open(e, false));
        OpenFolderCommand = new RelayCommand<DownloadHistoryEntry>(e => Open(e, true));
        RedownloadCommand = new RelayCommand<DownloadHistoryEntry>(e => { if (e != null && !string.IsNullOrWhiteSpace(e.Url)) RedownloadRequested?.Invoke(e.Url); });
        RemoveCommand = new RelayCommand<DownloadHistoryEntry>(e => { _history.Remove(e); Status = "ลบออกจากประวัติแล้ว ไฟล์ในเครื่องไม่ถูกลบ"; });
        AskClearCommand = new RelayCommand(() => ConfirmingClear = HasEntries);
        ConfirmClearCommand = new RelayCommand(() => { _history.Clear(); ConfirmingClear = false; Status = "ล้างประวัติแล้ว ไฟล์ที่ดาวน์โหลดไม่ถูกลบ"; });
        CancelClearCommand = new RelayCommand(() => ConfirmingClear = false);
    }

    public static bool Matches(DownloadHistoryEntry e, string search)
    {
        if (string.IsNullOrWhiteSpace(search)) return true;
        var q = search.Trim();
        return e.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Url.Contains(q, StringComparison.OrdinalIgnoreCase)
            || System.IO.Path.GetFileName(e.FilePath).Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Called when the page is shown: files may have been moved since the entry was written.</summary>
    public void Refresh()
    {
        _history.RefreshFileState();
        ConfirmingClear = false;
        Status = string.Empty;
    }

    private void Open(DownloadHistoryEntry? entry, bool folder)
    {
        if (entry == null) return;
        var error = ResultFileService.Open(entry.FilePath, folder);
        entry.FileExists = string.IsNullOrEmpty(error) || System.IO.File.Exists(entry.FilePath);
        Status = error;
    }
}
