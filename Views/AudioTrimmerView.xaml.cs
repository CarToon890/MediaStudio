using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MediaStudio.ViewModels;
using NAudio.Wave;

namespace MediaStudio.Views;

public partial class AudioTrimmerView : UserControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private AudioFileReader? _audioReader;
    private WaveOutEvent? _audioOutput;
    private double _lastZoom = 1;
    private Window? _hostWindow;
    public AudioTrimmerView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) => { if (!IsVisible) SuspendPreview(); };
        _timer.Tick += (_, _) => UpdatePlaybackPosition();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is not AudioTrimmerViewModel vm) return;
        vm.RequestSeek += Seek;
        vm.RequestTogglePlay += TogglePlay;
        vm.PropertyChanged += ViewModelPropertyChanged;
        Timeline.SeekRequested += OnTimelineSeek;
        _hostWindow = Window.GetWindow(this);
        if (_hostWindow != null) _hostWindow.StateChanged += HostWindowStateChanged;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is AudioTrimmerViewModel vm)
        {
            vm.RequestSeek -= Seek;
            vm.RequestTogglePlay -= TogglePlay;
            vm.PropertyChanged -= ViewModelPropertyChanged;
            Timeline.SeekRequested -= OnTimelineSeek;
            vm.IsPlaying = false;
        }
        if (_hostWindow != null) _hostWindow.StateChanged -= HostWindowStateChanged;
        _hostWindow = null;
        SuspendPreview();
    }

    private bool CanRenderPreview => IsLoaded && IsVisible && _hostWindow?.WindowState != WindowState.Minimized;

    private void HostWindowStateChanged(object? sender, EventArgs e)
    {
        if (_hostWindow?.WindowState == WindowState.Minimized) SuspendPreview();
    }

    /// <summary>The strip asks for a position (playhead click/drag, or a handle being dragged or nudged): move playback there.</summary>
    private void OnTimelineSeek(double seconds) => Seek(TimeSpan.FromSeconds(seconds));

    private void SuspendPreview()
    {
        if (DataContext is AudioTrimmerViewModel vm) vm.IsPlaying = false;
        DisposePlayer();
    }

    private void ViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (DataContext is not AudioTrimmerViewModel vm) return;
        if (e.PropertyName == nameof(AudioTrimmerViewModel.PreviewFilePath))
        {
            vm.IsPlaying = false;
            DisposePlayer(); // Open the audio device only when playback is requested.
        }
        else if (e.PropertyName == nameof(AudioTrimmerViewModel.VolumePercent) && _audioReader is not null)
            _audioReader.Volume = (float)(vm.VolumePercent / 100d);
        else if (e.PropertyName == nameof(AudioTrimmerViewModel.CurrentPositionSeconds) && vm.IsPlaying && CanRenderPreview)
            KeepPlayheadVisible(vm.CurrentPositionSeconds);
    }

    private void LoadPreview(string path)
    {
        DisposePlayer();
        try
        {
            _audioReader = new AudioFileReader(path);
            if (DataContext is AudioTrimmerViewModel vm)
                _audioReader.Volume = (float)(vm.VolumePercent / 100d);
            _audioOutput = new WaveOutEvent { DesiredLatency = 100 };
            _audioOutput.Init(_audioReader);
        }
        catch
        {
            DisposePlayer();
            if (DataContext is AudioTrimmerViewModel vm)
                vm.StatusText = "เล่นตัวอย่างเสียงไม่ได้ ตรวจสอบอุปกรณ์เสียงแล้วลองใหม่ ยังสามารถตัดและบันทึกไฟล์ได้";
        }
    }

    private void DisposePlayer()
    {
        _timer.Stop();
        _audioOutput?.Stop();
        _audioOutput?.Dispose();
        _audioReader?.Dispose();
        _audioOutput = null;
        _audioReader = null;
    }

    private void Seek(TimeSpan time)
    {
        if (DataContext is not AudioTrimmerViewModel vm) return;
        var seconds = Math.Clamp(time.TotalSeconds, 0, vm.TotalSeconds);
        if (_audioReader is not null)
        {
            _audioReader.CurrentTime = TimeSpan.FromSeconds(Math.Min(seconds, _audioReader.TotalTime.TotalSeconds));
            seconds = _audioReader.CurrentTime.TotalSeconds;
        }
        vm.CurrentPositionSeconds = seconds;
    }

    private void TogglePlay()
    {
        if (DataContext is not AudioTrimmerViewModel vm || !vm.HasLoadedFile || !CanRenderPreview) return;
        if (_audioReader is null && File.Exists(vm.PreviewFilePath))
        {
            LoadPreview(vm.PreviewFilePath);
            Seek(TimeSpan.FromSeconds(vm.CurrentPositionSeconds));
        }
        else if (_audioReader is null && !File.Exists(vm.PreviewFilePath))
        {
            vm.StatusText = "ไม่พบไฟล์ตัวอย่างเสียง กรุณาเลือกไฟล์ใหม่ (ยังสามารถตัดและบันทึกไฟล์ได้)";
            return;
        }
        if (_audioOutput is null || _audioReader is null) return;
        if (vm.IsPlaying)
        {
            _audioOutput.Pause();
            _timer.Stop();
            vm.IsPlaying = false;
            return;
        }
        if (_audioReader.CurrentTime.TotalSeconds < vm.StartSeconds || _audioReader.CurrentTime.TotalSeconds >= vm.EndSeconds)
            _audioReader.CurrentTime = TimeSpan.FromSeconds(vm.StartSeconds);
        _audioOutput.Play();
        _timer.Start();
        vm.IsPlaying = true;
    }

    private void UpdatePlaybackPosition()
    {
        if (DataContext is not AudioTrimmerViewModel vm || _audioReader is null || _audioOutput is null) return;
        vm.CurrentPositionSeconds = _audioReader.CurrentTime.TotalSeconds;
        if (vm.CurrentPositionSeconds < vm.EndSeconds && _audioOutput.PlaybackState == PlaybackState.Playing) return;
        _audioOutput.Pause();
        _audioReader.CurrentTime = TimeSpan.FromSeconds(vm.StartSeconds);
        vm.CurrentPositionSeconds = vm.StartSeconds;
        vm.IsPlaying = false;
        _timer.Stop();
    }

    private void ZoomSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (WaveformHost is null || WaveformScroller is null) return;
        var viewport = Math.Max(WaveformScroller.ViewportWidth, 600);
        var oldWidth = Math.Max(WaveformHost.ActualWidth, viewport * _lastZoom);
        var centerRatio = oldWidth <= 0 ? 0 : (WaveformScroller.HorizontalOffset + viewport / 2) / oldWidth;
        _lastZoom = e.NewValue;
        WaveformHost.Width = viewport * e.NewValue;
        WaveformHost.UpdateLayout();
        WaveformScroller.ScrollToHorizontalOffset(Math.Max(0, centerRatio * WaveformHost.Width - viewport / 2));
    }

    private void KeepPlayheadVisible(double seconds)
    {
        if (DataContext is not AudioTrimmerViewModel vm || vm.TotalSeconds <= 0) return;
        var x = Math.Clamp(seconds / Math.Max(vm.TotalSeconds, .01) * Math.Max(WaveformHost.ActualWidth, 600), 0, Math.Max(WaveformHost.ActualWidth, 600));
        var left = WaveformScroller.HorizontalOffset;
        var right = left + WaveformScroller.ViewportWidth;
        if (x < left + 24 || x > right - 24)
            WaveformScroller.ScrollToHorizontalOffset(Math.Max(0, x - WaveformScroller.ViewportWidth / 2));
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
                && File.Exists(files[0]) && DataContext is AudioTrimmerViewModel vm)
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
        if (DataContext is not AudioTrimmerViewModel vm || Keyboard.FocusedElement is TextBox) return;

        if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (vm.SelectFileCommand.CanExecute(null)) vm.SelectFileCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (!vm.HasLoadedFile || vm.IsBusy || Keyboard.FocusedElement is System.Windows.Controls.Primitives.ButtonBase) return;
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
