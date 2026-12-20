using System;
using System.Windows;
using MediaStudio.Services;
using MediaStudio.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace MediaStudio;

public partial class App : Application
{
    public static IServiceProvider Services { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (UpdateBootstrapper.IsUpdateMode(e.Args))
        {
            Shutdown(UpdateBootstrapper.ApplyUpdate(e.Args));
            return;
        }

        var serviceCollection = new ServiceCollection();

        // Register Services
        serviceCollection.AddSingleton<SettingsService>();
        serviceCollection.AddSingleton<DependencyService>();
        serviceCollection.AddSingleton<YtDlpService>();
        serviceCollection.AddSingleton<GpuCapabilityService>();
        serviceCollection.AddSingleton<FFmpegService>();
        serviceCollection.AddSingleton<MediaWorkspace>();
        serviceCollection.AddSingleton<DownloadHistoryService>();
        serviceCollection.AddSingleton<IConfirmationService, ConfirmationService>();
        serviceCollection.AddSingleton<ShortcutService>();
        serviceCollection.AddSingleton<IAppUpdateService, AppUpdateService>();

        // Register ViewModels
        serviceCollection.AddSingleton<OutputLocationViewModel>();
        serviceCollection.AddSingleton<MainViewModel>();
        serviceCollection.AddSingleton<DownloaderViewModel>(sp =>
        {
            var downloader = ActivatorUtilities.CreateInstance<DownloaderViewModel>(sp);
            downloader.AutoFetchOnPaste = true; // a pasted link fetches its info by itself
            return downloader;
        });
        serviceCollection.AddSingleton<ConverterViewModel>();
        serviceCollection.AddSingleton<TrimmerViewModel>();
        serviceCollection.AddSingleton<SettingsViewModel>();
        serviceCollection.AddSingleton<AudioTrimmerViewModel>();
        serviceCollection.AddSingleton<WorkspaceViewModel>();
        serviceCollection.AddSingleton<DownloadHistoryViewModel>();
        serviceCollection.AddSingleton<HomeViewModel>();

        // Register MainWindow
        serviceCollection.AddSingleton<MainWindow>();

        Services = serviceCollection.BuildServiceProvider();

        var appSettings = Services.GetRequiredService<SettingsService>();
        UiMotion.Install();
        ThemeService.Apply(appSettings.Settings.ThemeMode);
        ThemeService.Watch(() => appSettings.Settings.ThemeMode);

        var mainWindow = Services.GetRequiredService<MainWindow>();
        mainWindow.Show();
        UpdateBootstrapper.CompleteNormalStartup(e.Args);
    }
    protected override void OnExit(ExitEventArgs e)
    {
        // Windows sign-out/shutdown or a forced exit bypasses the window prompt: still stop child processes.
        (Services?.GetService<DependencyService>())?.Operations.RequestShutdown();
        if (Services is IDisposable disposable) disposable.Dispose();
        base.OnExit(e);
    }

}
