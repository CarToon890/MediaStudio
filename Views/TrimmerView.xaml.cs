using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using MediaStudio.ViewModels;

namespace MediaStudio.Views;

public partial class TrimmerView : UserControl
{
    private readonly DispatcherTimer _positionTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private bool _isUserSeeking;
    private bool _mediaOpened;
    private bool _mediaFailed;
    private CancellationTokenSource? _fallbackPlayCts;
    private Window? _hostWindow;

    public TrimmerView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        _positionTimer.Tick += PositionTimer_Tick;
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) PausePreview();
        };
        Timeline.SeekRequested += seconds =>
        {
            if (DataContext is TrimmerViewModel { CanEdit: true }) OnRequestSeek(TimeSpan.FromSeconds(seconds));
        };
        PreviewPlayer.MediaFailed += (_, _) =>
        {
            _mediaOpened = false;
            _mediaFailed = true;
            if (DataContext is TrimmerViewModel vm && vm.IsPlaying)
            {
                // Seamless fallback if MediaFailed fires right after Play was pressed.
                PreviewPlayer.Stop();
                StartFallbackPlayback(vm);
                return;
            }
            PausePreview();
            PreviewFrameImage.Visibility = PreviewFrameImage.Source != null ? Visibility.Visible : Visibility.Collapsed;
            if (DataContext is TrimmerViewModel loadedVm && loadedVm.HasLoadedFile)
                loadedVm.StatusText = "พร้อมเล่นตัวอย่างภาพ (โหมด FFmpeg Preview • ไม่มีเสียง)";
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is TrimmerViewModel vm)
        {
            vm.RequestSeek -= OnRequestSeek;
            vm.RequestSeek += OnRequestSeek;

            vm.RequestTogglePlay -= OnRequestTogglePlay;
            vm.RequestTogglePlay += OnRequestTogglePlay;
            vm.PropertyChanged -= ViewModelPropertyChanged;
            vm.PropertyChanged += ViewModelPropertyChanged;
            SyncMediaSource(vm.SourceFilePath);
        }
        _hostWindow = Window.GetWindow(this);
        if (_hostWindow != null) _hostWindow.StateChanged += HostWindowStateChanged;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        PausePreview();
        if (DataContext is TrimmerViewModel vm)
        {
            vm.RequestSeek -= OnRequestSeek;
            vm.RequestTogglePlay -= OnRequestTogglePlay;
            vm.PropertyChanged -= ViewModelPropertyChanged;
        }
        if (_hostWindow != null) _hostWindow.StateChanged -= HostWindowStateChanged;
        _hostWindow = null;
        PreviewPlayer.Stop();
        PreviewPlayer.Close();
    }

    private void HostWindowStateChanged(object? sender, EventArgs e)
    {
        if (_hostWindow?.WindowState == WindowState.Minimized) PausePreview();
    }

    private void ViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not TrimmerViewModel vm) return;
        if (e.PropertyName == nameof(TrimmerViewModel.IsPlaying) && !vm.IsPlaying)
        {
            _positionTimer.Stop();
            PreviewPlayer.Pause();
        }
        else if (e.PropertyName == nameof(TrimmerViewModel.SourceFilePath))
        {
            SyncMediaSource(vm.SourceFilePath);
        }
        else if (e.PropertyName == nameof(TrimmerViewModel.PreviewFrameBytes))
        {
            UpdatePreviewFrameImage(vm.PreviewFrameBytes);
        }
    }

    private void UpdatePreviewFrameImage(byte[]? bytes)
    {
        if (bytes == null || bytes.Length == 0)
        {
            PreviewFrameImage.Source = null;
            PreviewFrameImage.Visibility = Visibility.Collapsed;
            return;
        }
        var bitmap = DecodeFrozenBitmap(bytes);
        if (bitmap == null) return;
        PreviewFrameImage.Source = bitmap;
        if (DataContext is not TrimmerViewModel { IsPlaying: true })
            PreviewFrameImage.Visibility = Visibility.Visible;
    }

    private void SyncMediaSource(string filePath)
    {
        StopFallbackPlayback();
        _mediaOpened = false;
        _mediaFailed = false;
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            PreviewPlayer.Stop();
            PreviewPlayer.Source = null;
            return;
        }
        var targetUri = new Uri(System.IO.Path.GetFullPath(filePath), UriKind.Absolute);
        if (PreviewPlayer.Source != targetUri)
        {
            PreviewPlayer.Source = targetUri;
        }
    }

    private void StopFallbackPlayback()
    {
        _fallbackPlayCts?.Cancel();
        _fallbackPlayCts?.Dispose();
        _fallbackPlayCts = null;
    }

    private void PausePreview()
    {
        _positionTimer.Stop();
        StopFallbackPlayback();
        PreviewPlayer.Pause();
        if (DataContext is TrimmerViewModel vm) vm.IsPlaying = false;
    }

    private void OnRequestSeek(TimeSpan position)
    {
        _isUserSeeking = true;
        var wasPlayingFallback = _fallbackPlayCts != null;
        if (wasPlayingFallback) StopFallbackPlayback();
        if (_mediaOpened) PreviewPlayer.Position = position;
        if (DataContext is TrimmerViewModel vm)
        {
            vm.CurrentPositionSeconds = position.TotalSeconds;
            if (wasPlayingFallback)
            {
                StartFallbackPlayback(vm);
            }
            else if (!_mediaOpened || _mediaFailed || !vm.IsPlaying)
            {
                vm.RequestPreviewFrame(position);
            }
        }
        _isUserSeeking = false;
    }

    private void OnRequestTogglePlay()
    {
        if (DataContext is not TrimmerViewModel vm || !IsVisible || _hostWindow?.WindowState == WindowState.Minimized) return;

        if (vm.IsPlaying)
        {
            _positionTimer?.Stop();
            StopFallbackPlayback();
            PreviewPlayer.Pause();
            vm.IsPlaying = false;
            return;
        }

        if (_mediaFailed)
        {
            StartFallbackPlayback(vm);
            return;
        }

        if (_mediaOpened && (PreviewPlayer.Position.TotalSeconds < vm.StartSeconds || PreviewPlayer.Position.TotalSeconds >= vm.EndSeconds))
        {
            PreviewPlayer.Position = TimeSpan.FromSeconds(vm.StartSeconds);
            vm.CurrentPositionSeconds = vm.StartSeconds;
        }
        else if (!_mediaOpened && vm.CurrentPositionSeconds > 0 && vm.CurrentPositionSeconds < vm.EndSeconds)
        {
            PreviewPlayer.Position = TimeSpan.FromSeconds(vm.CurrentPositionSeconds);
        }
        PreviewFrameImage.Visibility = Visibility.Collapsed;
        PreviewPlayer.Play();
        vm.IsPlaying = true;
        _positionTimer?.Start();
    }

    private async void StartFallbackPlayback(TrimmerViewModel vm)
    {
        StopFallbackPlayback();
        if (vm.CurrentPositionSeconds < vm.StartSeconds || vm.CurrentPositionSeconds >= vm.EndSeconds)
        {
            vm.CurrentPositionSeconds = vm.StartSeconds;
        }

        var startPos = TimeSpan.FromSeconds(vm.CurrentPositionSeconds);
        const double fps = 30.0;
        var cts = new CancellationTokenSource();
        _fallbackPlayCts = cts;
        vm.IsPlaying = true;
        PreviewFrameImage.Visibility = Visibility.Visible;

        try
        {
            await Task.Run(() => vm.StreamPreviewAsync(startPos, fps, (bytes, frameIndex) =>
            {
                if (cts.IsCancellationRequested) return Task.CompletedTask;
                var bitmap = DecodeFrozenBitmap(bytes);
                if (bitmap == null) return Task.CompletedTask;

                var newPos = startPos.TotalSeconds + (frameIndex / fps);
                Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
                {
                    if (cts.IsCancellationRequested || !ReferenceEquals(_fallbackPlayCts, cts)) return;
                    PreviewFrameImage.Source = bitmap;
                    PreviewFrameImage.Visibility = Visibility.Visible;
                    vm.CurrentPositionSeconds = Math.Min(vm.TotalSeconds, newPos);
                    if (vm.CurrentPositionSeconds >= vm.EndSeconds && vm.EndSeconds > vm.StartSeconds)
                    {
                        cts.Cancel();
                        vm.IsPlaying = false;
                    }
                }));
                return Task.CompletedTask;
            }, cts.Token), cts.Token);
        }
        catch (OperationCanceledException) { }
        catch { }
        finally
        {
            if (ReferenceEquals(_fallbackPlayCts, cts))
            {
                _fallbackPlayCts = null;
                vm.IsPlaying = false;
            }
            cts.Dispose();
        }
    }

    private static BitmapImage? DecodeFrozenBitmap(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    private void PositionTimer_Tick(object? sender, EventArgs e)
    {
        if (!_isUserSeeking && !Timeline.IsDragging && DataContext is TrimmerViewModel vm && PreviewPlayer.NaturalDuration.HasTimeSpan)
        {
            vm.CurrentPositionSeconds = PreviewPlayer.Position.TotalSeconds;
            if (vm.CurrentPositionSeconds >= vm.EndSeconds && vm.EndSeconds > vm.StartSeconds)
            {
                PreviewPlayer.Pause();
                vm.IsPlaying = false;
                _positionTimer?.Stop();
            }
        }
    }

    private void PreviewPlayer_MediaOpened(object sender, RoutedEventArgs e)
    {
        _mediaOpened = true;
        _mediaFailed = false;
        if (DataContext is TrimmerViewModel vm && vm.CurrentPositionSeconds > 0 && vm.CurrentPositionSeconds < vm.TotalSeconds)
            PreviewPlayer.Position = TimeSpan.FromSeconds(vm.CurrentPositionSeconds);
        else
            PreviewPlayer.Position = TimeSpan.Zero;
    }

    private void PreviewPlayer_MediaEnded(object sender, RoutedEventArgs e)
    {
        if (DataContext is TrimmerViewModel vm)
        {
            vm.IsPlaying = false;
            _positionTimer?.Stop();
            PreviewPlayer.Position = TimeSpan.FromSeconds(vm.StartSeconds);
        }
    }

    private void UserControl_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private async void UserControl_Drop(object sender, DragEventArgs e)
    {
        try
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0
                && File.Exists(files[0]) && DataContext is TrimmerViewModel vm)
            {
                vm.InputContext = "ลากไฟล์จากเครื่อง";
                await vm.LoadFileAsync(files[0]);
            }
        }
        catch { }
    }

    // Enter applies the typed time without leaving the box (the binding commits on focus loss).
    private void TimeBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not System.Windows.Controls.TextBox box) return;
        box.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
        box.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateTarget();
        box.SelectAll();
        e.Handled = true;
    }

    private void UserControl_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not TrimmerViewModel vm || Keyboard.FocusedElement is TextBox) return;

        if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (vm.SelectFileCommand.CanExecute(null)) vm.SelectFileCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (!vm.CanEdit || !TrimmerShortcuts.Handles(e.Key, Keyboard.Modifiers, Keyboard.FocusedElement)) return;
        switch (e.Key)
        {
            case Key.Space:
                if (vm.TogglePlayCommand.CanExecute(null)) vm.TogglePlayCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.OemOpenBrackets:
                if (vm.SetStartToCurrentCommand.CanExecute(null)) vm.SetStartToCurrentCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.OemCloseBrackets:
                if (vm.SetEndToCurrentCommand.CanExecute(null)) vm.SetEndToCurrentCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }
}

/// <summary>
/// Decides which keys the trimmer page takes over. Space always means play/pause here, even when a
/// button such as "-1 s" still has focus after a click; otherwise WPF would click that button again.
/// Buttons stay usable from the keyboard with Enter. Text input and drop-down lists keep their keys.
/// </summary>
public static class TrimmerShortcuts
{
    public static bool Handles(Key key, ModifierKeys modifiers, IInputElement? focused)
    {
        if (modifiers != ModifierKeys.None) return false;
        if (focused is TextBox or System.Windows.Controls.Primitives.TextBoxBase or ComboBox or PasswordBox) return false;
        return key switch
        {
            Key.Space or Key.OemOpenBrackets or Key.OemCloseBrackets => true,
            _ => false
        };
    }
}
