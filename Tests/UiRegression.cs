using System.Windows.Input;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MediaStudio.Models;
using MediaStudio.Services;
using MediaStudio.ViewModels;

internal static class UiRegression
{
    public static Task RunAsync(string root, string source, DependencyService dependency, bool previewOnly = false)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources = new ResourceDictionary { Source = new Uri("pack://application:,,,/MediaStudio;component/Themes/StudioResources.xaml") };
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            MediaStudio.Services.UiMotion.Disabled = true; // captures must not show half-faded pages
            Check(Release130Regression.ThemeSwitchProblem(app) == null, "Theme switch must reach existing elements");
            Console.WriteLine("PASS: switching theme changes the colours views look up (dark, light, high contrast)");
            Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async () =>
            {
                MediaStudio.MainWindow? window = null;
                try
                {
                    var data = Directory.CreateDirectory(Path.Combine(root, "ui-settings")).FullName;
                    var output = Directory.CreateDirectory(Path.Combine(data, "โฟลเดอร์ผลลัพธ์สำหรับตรวจชื่อยาวและการตัดบรรทัด")).FullName;
                    File.WriteAllText(Path.Combine(data, "settings.json"), JsonSerializer.Serialize(new AppSettings { DownloadDirectory = output, AutoUpdateYtDlp = false, WatchClipboardLinks = false, ThemeMode = "Dark", HasSeenEnginePrompt = true, HasCompletedOnboarding = true, LastVisitedTab = "Home" }));
                    var settings = new SettingsService(data);
                    var workspace = new MediaWorkspace(Path.Combine(data, "history.json"));
                    var gpuProbes = 0;
                    var gpu = new GpuCapabilityService((_, _) => { gpuProbes++; return Task.FromResult(false); });
                    using var ffmpeg = new FFmpegService(dependency, gpu);
                    var downloadHistory = new DownloadHistoryService(Path.Combine(data, "download-history.json"));
                    var downloader = new DownloaderViewModel(new PreviewDownloader(dependency), settings, dependency, workspace, null, downloadHistory);
                    var converter = new ConverterViewModel(ffmpeg, settings, dependency, workspace);
                    var video = new TrimmerViewModel(ffmpeg, settings, dependency, workspace);
                    var audio = new AudioTrimmerViewModel(ffmpeg, settings, dependency, workspace);
                    var location = new OutputLocationViewModel(settings);
                    var shortcutRoot = Directory.CreateDirectory(Path.Combine(root, "ui-shortcuts")).FullName;
                    var fakeExe = Path.Combine(shortcutRoot, "MediaStudio.exe");
                    File.WriteAllText(fakeExe, "x");
                    var settingsVm = new SettingsViewModel(settings, dependency, new NoConsent(), new AppUpdateService(), location, gpu,
                        new ShortcutService(Path.Combine(shortcutRoot, "desktop"), Path.Combine(shortcutRoot, "start"), fakeExe));
                    var vm = new MainViewModel(new HomeViewModel(workspace), downloader, converter, video, audio, new WorkspaceViewModel(workspace), settingsVm, dependency, settings, workspace, new NoConsent(), location, new DownloadHistoryViewModel(downloadHistory));
                    // The window gets its own coordinator: closing it while a view-model still holds a lease triggers the
                    // shutdown path, which would permanently cancel the dependency shared with the later checks.
                    window = new MediaStudio.MainWindow(vm, new DependencyService(), new NoConsent()) { ShowActivated = false, MaxWidth = 1040 };
                    window.Show();
                    window.Left = -30000; window.Top = -30000;
                    if (previewOnly)
                    {
                        await video.LoadFileAsync(source);
                        await audio.LoadFileAsync(source);
                        await PreviewEfficiencyRegression.RunAsync(window, vm);
                        await VerifyGpuDiagnosticsAsync(window, vm, settingsVm, dependency, () => gpuProbes);
                        completion.SetResult();
                        return;
                    }
                    var capture = Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory, "artifacts", "ui-v1.1.2")).FullName;
                    var matrix = new[]
                    {
                        (Name: "1366-150", Width: 910d, Height: 472d, Scale: 1.5),
                        (Name: "1366-175", Width: 780d, Height: 406d, Scale: 1.75),
                        (Name: "break-860-below", Width: 859d, Height: 540d, Scale: 1d),
                        (Name: "break-860", Width: 860d, Height: 540d, Scale: 1d),
                        (Name: "break-860-above", Width: 861d, Height: 540d, Scale: 1d),
                        (Name: "break-960-below", Width: 959d, Height: 540d, Scale: 1d),
                        (Name: "break-960-above", Width: 961d, Height: 540d, Scale: 1d),
                        (Name: "break-1100-below", Width: 1099d, Height: 540d, Scale: 1d),
                        (Name: "break-1100", Width: 1100d, Height: 540d, Scale: 1d),
                        (Name: "break-1100-above", Width: 1101d, Height: 540d, Scale: 1d),
                        (Name: "1366-125", Width: 1092d, Height: 570d, Scale: 1.25),
                        (Name: "1920-150", Width: 1280d, Height: 680d, Scale: 1.5),
                        (Name: "2560-200", Width: 1280d, Height: 680d, Scale: 2d),
                        (Name: "minimum", Width: 960d, Height: 540d, Scale: 1d)
                    };
                    foreach (var size in matrix)
                    {
                        // A hosted runner may clamp top-level windows to its small virtual desktop.
                        // Verify native resize behavior against the actual width, then render the
                        // content at the requested logical size independently of that desktop.
                        vm.IsCompactNavigation = window.ActualWidth < 1100;
                        window.Width = 960;
                        await Flush();
                        window.Width = size.Width; window.Height = size.Height;
                        await Flush();
                        Check(vm.IsCompactNavigation == (window.ActualWidth < 1100), "Native compact navigation breakpoint");
                        vm.IsCompactNavigation = size.Width < 1100; vm.IsShortWindow = size.Height < 600;
                        foreach (var page in new[] { "Home", "Downloader", "Converter", "Trimmer", "AudioTrimmer", "Workspace", "History", "Settings" })
                        {
                            vm.CurrentTab = page;
                            await Flush();
                            Capture(window, Path.Combine(capture, size.Name + "-" + page + "-empty.png"), size.Scale, size.Width, size.Height);
                            CheckHorizontalBounds(window);
                        }
                        Check(vm.IsCompactNavigation == (size.Width < 1100), "Compact navigation breakpoint");
                    }
                    for (var i = 0; i < 50; i++)
                    {
                        downloader.DownloadQueue.Add(new DownloadItem { Title = $"ไฟล์ตัวอย่างชื่อยาวสำหรับตรวจการจัดวาง_{i}_ต้นฉบับสำหรับแปลงและดาวน์โหลด.mp4", OutputPath = source, IsAudioOnly = i % 2 == 0, Status = i % 3 == 0 ? TaskState.Completed : TaskState.Failed, StatusMessage = "ตรวจสอบชื่อไฟล์และโฟลเดอร์ปลายทางแล้วลองใหม่" });
                        converter.ConversionList.Add(new ConversionItem { FileName = $"รายการทดสอบชื่อยาวสำหรับตรวจการตัดบรรทัด_{i}.mp4", SourceFilePath = source, OutputPath = source, Status = i % 3 == 0 ? TaskState.Completed : TaskState.Queued, StatusMessage = "พร้อมแปลงไฟล์" });
                    }
                    for (var i = 0; i < 50; i++)
                        downloadHistory.Add(new DownloadItem { Title = $"ประวัติดาวน์โหลดชื่อยาวสำหรับตรวจการจัดวางและการตัดบรรทัด_{i}_ต้นฉบับ", Url = "https://example.test/watch?v=" + new string('x', 120) + i, Quality = "1080p", IsAudioOnly = i % 2 == 0 }, source + (i % 5 == 0 ? ".missing" : ""));
                    converter.IsCompressEnabled = true;
                    vm.CurrentTab = "Downloader";
                    await Flush();
                    downloader.UrlInput = "https://example.test/preview";
                    await downloader.FetchInfoCommand.ExecuteAsync(null);
                    Check(downloader.HasThumbnail && downloader.HasAuthor, "Downloader must preserve thumbnail and author preview");
                    await video.LoadFileAsync(source);
                    await audio.LoadFileAsync(source);
                    workspace.Register(source, "ตรวจการส่งต่อ", 1);
                    converter.InputContext = video.InputContext = audio.InputContext = "เปิดจากคลังงาน • ไฟล์ผลลัพธ์ที่บันทึกไว้";
                    foreach (var size in matrix)
                    {
                        // A hosted runner may clamp top-level windows to its small virtual desktop.
                        // Verify native resize behavior against the actual width, then render the
                        // content at the requested logical size independently of that desktop.
                        vm.IsCompactNavigation = window.ActualWidth < 1100;
                        window.Width = 960;
                        await Flush();
                        window.Width = size.Width; window.Height = size.Height;
                        await Flush();
                        Check(vm.IsCompactNavigation == (window.ActualWidth < 1100), "Native compact navigation breakpoint");
                        vm.IsCompactNavigation = size.Width < 1100; vm.IsShortWindow = size.Height < 600;
                        foreach (var page in new[] { "Home", "Downloader", "Converter", "Trimmer", "AudioTrimmer", "Workspace", "History", "Settings" })
                        {
                            vm.CurrentTab = page;
                            await Flush();
                            Capture(window, Path.Combine(capture, size.Name + "-" + page + "-content.png"), size.Scale, size.Width, size.Height);
                            CheckHorizontalBounds(window);
                            if (page is "Workspace" or "History")
                                Check(Descendants(window).OfType<MediaStudio.Views.FilesTabs>().Any(x => x.IsVisible), $"Files tabs are shown on {page} at {size.Name}");
                            if (page == "Trimmer" && size.Name is "1366-150" or "1920-150")
                            {
                                var captureStrip = Descendants(window).OfType<MediaStudio.Views.TrimTimeline>().First(x => x.IsVisible);
                                captureStrip.ShowLabels = true;
                                var scroller = Descendants(window).OfType<ScrollViewer>().First(x => x.IsVisible && x.ScrollableHeight > 0 && Descendants(x).Contains(captureStrip));
                                captureStrip.BringIntoView();
                                scroller.ScrollToEnd();
                                await Flush();
                                Capture(window, Path.Combine(capture, size.Name + "-Trimmer-strip.png"), size.Scale, size.Width, size.Height);
                                scroller.ScrollToTop();
                                captureStrip.ShowLabels = false;
                                await Flush();
                            }
                            if (page == "Trimmer")
                            {
                                var strip = Descendants(window).OfType<MediaStudio.Views.TrimTimeline>().FirstOrDefault(x => x.IsVisible);
                                Check(strip != null && strip.ActualWidth > 120 && strip.ActualHeight >= 60 && strip.Duration > 0 && strip.Thumbnails?.Count == 14 && strip.Peaks?.Count > 0,
                                    $"Trim timeline shows frames and waveform at {size.Name}");
                            }
                            if (page is "Downloader" or "Converter")
                            {
                                var queue = Descendants(window).OfType<ListBox>().First(x => x.IsVisible && x.Items.Count == 50);
                                queue.ScrollIntoView(queue.Items[49]);
                                await Flush();
                                CheckHorizontalBounds(window);
                                queue.ScrollIntoView(queue.Items[0]);
                                await Flush();
                            }
                            if (page == "AudioTrimmer" && size.Name == "1366-175")
                            {
                                var audioView = Descendants(window).OfType<MediaStudio.Views.AudioTrimmerView>().Single();
                                var scroller = Descendants(audioView).OfType<ScrollViewer>().First();
                                scroller.ScrollToEnd();
                                await Flush();
                                Capture(window, Path.Combine(capture, "1366-175-AudioTrimmer-controls.png"), size.Scale, size.Width, size.Height);
                                CheckHorizontalBounds(window);
                                var save = Descendants(audioView).OfType<Button>().Single(x => x.Command == audio.StartTrimCommand);
                                var bounds = save.TransformToAncestor(scroller).TransformBounds(new Rect(save.RenderSize));
                                Check(bounds.Top >= 0 && bounds.Bottom <= scroller.ActualHeight, "Audio save must be reachable by vertical scrolling");
                                scroller.ScrollToTop();
                                var audioStrip = (MediaStudio.Views.TrimTimeline)audioView.FindName("Timeline");
                                audioStrip.ShowLabels = true;
                                audioStrip.BringIntoView();
                                await Flush();
                                Capture(window, Path.Combine(capture, "1366-175-AudioTrimmer-strip.png"), size.Scale, size.Width, size.Height);
                                audioStrip.ShowLabels = false;
                                scroller.ScrollToTop();
                            }
                        }
                    }
                    // Same pages with content, rendered in the light and high-contrast palettes at three sizes.
                    foreach (var theme in new[] { "Light", "HighContrast" })
                    {
                        MediaStudio.Services.ThemeService.ApplyEffective(theme);
                        foreach (var size in matrix.Where(x => x.Name is "1366-150" or "1920-150" or "minimum"))
                        {
                            vm.IsCompactNavigation = size.Width < 1100; vm.IsShortWindow = size.Height < 600;
                            window.Width = size.Width; window.Height = size.Height;
                            await Flush();
                            foreach (var page in new[] { "Home", "Downloader", "Converter", "Trimmer", "AudioTrimmer", "Workspace", "History", "Settings" })
                            {
                                vm.CurrentTab = page;
                                await Flush();
                                Capture(window, Path.Combine(capture, theme + "-" + size.Name + "-" + page + "-content.png"), size.Scale, size.Width, size.Height);
                                CheckHorizontalBounds(window);
                            }
                        }
                    }
                    MediaStudio.Services.ThemeService.ApplyEffective("Dark");
                    // Motion really runs (page fade/rise, button press) without errors and ends fully visible
                    MediaStudio.Services.UiMotion.Disabled = false;
                    foreach (var page in new[] { "Home", "Settings", "Workspace", "Trimmer" })
                    {
                        vm.CurrentTab = page;
                        await Flush();
                    }
                    var pressButton = Descendants(window).OfType<System.Windows.Controls.Primitives.ButtonBase>().First(x => x.IsVisible && x.IsLoaded);
                    pressButton.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent, Source = pressButton });
                    pressButton.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent, Source = pressButton });
                    await Task.Delay(450);
                    await Flush();
                    var shown = Descendants(window).OfType<MediaStudio.Views.TrimmerView>().First(x => x.IsVisible);
                    Check(Math.Abs(shown.Opacity - 1) < 1e-6, "A page finishes its fade fully opaque");
                    Check(!(pressButton.RenderTransform is ScaleTransform st) || Math.Abs(st.ScaleX - 1) < 1e-6, "A pressed button returns to normal size");
                    MediaStudio.Services.UiMotion.Disabled = true;
                    Console.WriteLine("PASS: interface motion runs and settles");

                    // The how-to boxes are gone from the tool pages (hints live in the empty states instead)
                    foreach (var page in new[] { "Downloader", "Converter", "Trimmer", "AudioTrimmer" })
                    {
                        vm.CurrentTab = page;
                        await Flush();
                        Check(!Descendants(window).OfType<Expander>().Any(x => x.IsVisible && x.Header is string h && h.StartsWith("วิธีใช้")), "No how-to expander on " + page);
                    }
                    Console.WriteLine("PASS: tool pages have no how-to expanders");

                    // Keyboard control of the trim handles on the real control
                    vm.CurrentTab = "Trimmer";
                    await Flush();
                    {
                        var strip = Descendants(window).OfType<MediaStudio.Views.TrimTimeline>().First(x => x.IsVisible);
                        video.StartSeconds = 0.2; video.EndSeconds = 0.8;
                        await Flush();
                        strip.Focus();
                        await Flush();
                        Check(strip.KeyPart == MediaStudio.Services.TrimTimelineMath.Part.Start, "Tab lands on the start handle first");
                        var source = PresentationSource.FromVisual(strip);
                        void Press(Key key, ModifierKeys mods = ModifierKeys.None)
                        {
                            var args = new KeyEventArgs(Keyboard.PrimaryDevice, source!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                            strip.RaiseEvent(args);
                            if (!args.Handled) strip.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source!, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
                        }
                        Press(Key.Right); await Flush();
                        Check(Math.Abs(video.StartSeconds - 0.3) < 1e-6, $"Right nudges the start handle 0.1 s (got {video.StartSeconds})");
                        Press(Key.Tab); await Flush();
                        Check(strip.KeyPart == MediaStudio.Services.TrimTimelineMath.Part.End, "Tab moves to the end handle");
                        Press(Key.Left); await Flush();
                        Check(Math.Abs(video.EndSeconds - 0.7) < 1e-6, $"Left nudges the end handle 0.1 s (got {video.EndSeconds})");
                        var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(strip);
                        var range = peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.RangeValue) as System.Windows.Automation.Provider.IRangeValueProvider;
                        Check(range != null && Math.Abs(range.Value - 0.7) < 1e-6 && range.SmallChange == 0.1, "Screen readers can read and set the focused handle");
                        range!.SetValue(0.5);
                        Check(Math.Abs(video.EndSeconds - 0.5) < 1e-6, "Setting the range value moves the handle");
                    }
                    vm.CurrentTab = "Downloader";
                    await Flush();
                    var url = Descendants(window).OfType<FrameworkElement>().First(x => x.Name == "UrlTextBox");
                    Check(url.Focusable && System.Windows.Automation.AutomationProperties.GetName(url) == "ลิงก์วิดีโอ", "URL keyboard/accessibility target");
                    Check(Descendants(window).OfType<MediaStudio.Views.ResultActionsView>().Any(), "Shared result actions must render");
                    // Verify actual control bindings, not just visual existence.
                    var actions = Descendants(window).OfType<MediaStudio.Views.ResultActionsView>().First(x => x.IsVisible);
                    Check(actions.OpenFileCommand != null && actions.OpenFolderCommand != null && actions.CommandParameter is DownloadItem, "Queue action commands/parameters must resolve through the ListBox");
                    var transfer = Descendants(actions).OfType<Button>().First(x => x.Content as string == "ส่งต่อ");
                    transfer.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Flush();
                    Check(transfer.ContextMenu!.Items.OfType<MenuItem>().Any(x => x.Command != null), "Transfer popup commands must resolve across popup boundary");
                    Check(transfer.ContextMenu.Items.OfType<MenuItem>().Where(x => x.Visibility == Visibility.Visible).All(x => x.Command != null && x.IsEnabled), "Unsupported transfer destinations must not be displayed");
                    transfer.ContextMenu.IsOpen = false;
                    vm.CurrentTab = "Converter";
                    converter.ConversionList[0].TargetFormat = "GIF";
                    await Flush();
                    var gifActions = Descendants(window).OfType<MediaStudio.Views.ResultActionsView>().First(x => x.IsVisible && x.CommandParameter == converter.ConversionList[0]);
                    Check(!gifActions.HasTransferTargets, "GIF results must not expose an empty transfer menu");
                    converter.ConversionList[0].TargetFormat = "MP4";
                    await Flush();
                    Check(gifActions.HasTransferTargets, "Compatible destinations must reappear when result type changes");
                    var prompt = new MediaStudio.Views.ShortcutPromptWindow();
                    Capture(prompt, Path.Combine(capture, "ShortcutPrompt-dark.png"), 1.5, 440, 230);
                    Check(prompt.Content is FrameworkElement { ActualHeight: > 150 }, "shortcut question lays out");
                    // Preserve numeric time fields as a keyboard alternative to waveform dragging.
                    Check(Descendants(window).OfType<TextBox>().Any(x => System.Windows.Automation.AutomationProperties.GetName(x) == "เวลาเริ่มเสียง เช่น 1:30 หรือ 90"), "Audio numeric keyboard alternative missing");
                    await PreviewEfficiencyRegression.RunAsync(window, vm);
                    await VerifyGpuDiagnosticsAsync(window, vm, settingsVm, dependency, () => gpuProbes);
                    File.WriteAllText(Path.Combine(capture, "README.txt"), "WPF render matrix: logical window sizes represent available work areas at the named display scales; RenderTargetBitmap uses matching DPI. These are simulated DPI layout captures, not a change to Windows display settings. Empty/content states, 50 queue items, actual media analysis and command bindings checked. Real multi-monitor movement and screen-reader behavior require separate device checks.");
                    Console.WriteLine("PASS: WPF UI empty/content layout at 14 sizes, 50-item queues, real trim analysis and result/popup command bindings");
                    completion.SetResult();
                }
                catch (Exception error) { completion.SetException(error); }
                finally { window?.Close(); app.Shutdown(); }
            }));
            Dispatcher.Run();
            }
            catch (Exception error) { completion.TrySetException(error); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }
    private static async Task VerifyGpuDiagnosticsAsync(Window window, MainViewModel vm, SettingsViewModel settingsVm, DependencyService dependency, Func<int> probes)
    {
        Check(probes() == 0, "Startup and unrelated UI work must not probe GPU");
        using (dependency.Operations.TryBeginWork(out var activeWork) ? activeWork : null)
        {
            vm.ConverterVm.IsConverting = true;
            await settingsVm.CheckGpuCommand.ExecuteAsync(null);
            Check(probes() == 0, "Manual GPU check must wait for active encoding");
            vm.ConverterVm.IsConverting = false;
        }
        await settingsVm.CheckGpuCommand.ExecuteAsync(null);
        Check(probes() == 1 && settingsVm.GpuStatus.Contains("CPU") && settingsVm.EnableHardwareAcceleration,
            "Manual GPU result must distinguish capability from preserved preference");
        vm.CurrentTab = "Settings";
        var capture = Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory, "artifacts", "ui-v1.1.2")).FullName;
        Capture(window, Path.Combine(capture, "GPU-settings-before-scroll.png"), 1.75, 780, 406);
        await Flush();
        var button = Descendants(window).OfType<Button>().Single(x => x.Command == settingsVm.CheckGpuCommand);
        button.BringIntoView();
        await Flush();
        Capture(window, Path.Combine(capture, "GPU-settings-result.png"), 1.75, 780, 406);
        CheckHorizontalBounds(window);
        var viewport = Descendants(window).OfType<MediaStudio.Views.SettingsView>().SelectMany(x => Descendants(x)).OfType<ScrollViewer>().First();
        var bounds = button.TransformToAncestor(viewport).TransformBounds(new Rect(button.RenderSize));
        Check(bounds.Top >= 0 && bounds.Bottom <= viewport.ActualHeight, "GPU check must be reachable by vertical scrolling");
        Console.WriteLine("PASS: GPU diagnostics command, no startup probe, busy guard, unchanged user preference and narrow-screen reachability");
    }

    private static async Task Flush() => await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }
    private static void CheckHorizontalBounds(Window window)
    {
        var root = (FrameworkElement)window.Content;
        foreach (var control in Descendants(root).OfType<Control>().Where(x => x.IsVisible && x.Focusable && x.ActualWidth > 0))
        {
            var bounds = control.TransformToAncestor(root).TransformBounds(new Rect(0, 0, control.ActualWidth, control.ActualHeight));
            // Virtualized containers outside a scroll viewport can retain their previous
            // width after resize. Check what can actually be seen, then scroll queues
            // explicitly to verify their final items as well.
            if (bounds.Bottom <= 0 || bounds.Top >= root.ActualHeight) continue;
            var clippedVertically = false;
            for (DependencyObject? parent = VisualTreeHelper.GetParent(control); parent != null && parent != root; parent = VisualTreeHelper.GetParent(parent))
            {
                if (parent is ScrollContentPresenter viewport)
                {
                    var visible = viewport.TransformToAncestor(root).TransformBounds(new Rect(viewport.RenderSize));
                    if (bounds.Bottom <= visible.Top || bounds.Top >= visible.Bottom) { clippedVertically = true; break; }
                }
            }
            if (clippedVertically) continue;
            Check(bounds.Left >= -2 && bounds.Right <= root.ActualWidth + 2, $"Horizontal clipping: {control.GetType().Name} {control.Name}, {bounds}, root {root.ActualWidth}");
        }
    }
    private static void Capture(Window window, string file, double scale, double logicalWidth, double logicalHeight)
    {
        var root = (FrameworkElement)window.Content;
        // Keep simulated bounds stable when native window minimums/desktop
        // constraints schedule another layout pass while bindings are settling.
        root.Width = logicalWidth;
        root.Height = logicalHeight;
        root.Measure(new Size(logicalWidth, logicalHeight));
        root.Arrange(new Rect(0, 0, logicalWidth, logicalHeight));
        // Viewport-dependent bindings must settle at the simulated size before
        // rendering or inspecting recycled queue containers.
        root.UpdateLayout();
        root.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
        root.UpdateLayout();
        Check(Math.Abs(root.ActualWidth - logicalWidth) < .1 && Math.Abs(root.ActualHeight - logicalHeight) < .1,
            "Capture must use the requested simulated work area");
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            // Include the opaque desktop backing surface; root content alone contains translucent theme brushes.
            context.PushTransform(new ScaleTransform(scale, scale));
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(32, 32, 32)), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            // A scrolled child's offscreen bounds must not enlarge the brush viewbox
            // and shrink the whole screenshot into a corner.
            var brush = new VisualBrush(root)
            {
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(0, 0, logicalWidth, logicalHeight),
                Stretch = Stretch.Fill
            };
            context.DrawRectangle(brush, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            context.Pop();
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * scale), (int)Math.Ceiling(root.ActualHeight * scale), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(file); encoder.Save(stream);
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private sealed class PreviewDownloader(DependencyService dependency) : YtDlpService(dependency)
    {
        public override Task<MediaMetadata?> GetMediaInfoAsync(string url, CancellationToken ct = default) => Task.FromResult<MediaMetadata?>(new MediaMetadata { Title = "วิดีโอตัวอย่างชื่อยาวสำหรับตรวจชื่อไฟล์ คุณภาพ และการจัดวางบนจอเล็ก", Author = "ผู้สร้างตัวอย่างสำหรับทดสอบ", ThumbnailUrl = Path.Combine(Environment.CurrentDirectory, "Assets", "MediaStudio.png"), Duration = TimeSpan.FromSeconds(123) });
    }
    private sealed class NoConsent : IConfirmationService
    {
        public bool ConfirmEngineDownload(bool isRefresh) => false;
        public bool ConfirmApplicationUpdate(string currentVersion, string newVersion) => false;
    }
}
