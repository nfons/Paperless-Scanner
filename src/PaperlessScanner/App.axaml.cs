using System.Reflection;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using PaperlessScanner.Core.Ai;
using PaperlessScanner.Core.Models;
using PaperlessScanner.Core.Paperless;
using PaperlessScanner.Core.Scanning;
using PaperlessScanner.Core.Services;
using PaperlessScanner.Core.ViewModels;
using PaperlessScanner.Services;
using PaperlessScanner.Views;

namespace PaperlessScanner;

public sealed class App : Application
{
    // Overrides where settings.json lives; used for demos and testing.
    private const string SettingsPathVariable = "PAPERLESS_SCANNER_SETTINGS";

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var demo = desktop.Args?.Contains("--demo", StringComparer.OrdinalIgnoreCase) == true;

            var store = new SettingsStore(Environment.GetEnvironmentVariable(SettingsPathVariable));
            var settings = new SettingsService(store);

            /* Large uploads can take minutes, so no overall timeout here; PaperlessClient
               sets a shorter one for lookups. Local AI models can be slow to start. */
            var paperlessHttp = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            var aiHttp = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };

            var pageTools = new PageTools();
            IScannerService scanner = demo ? new DemoScannerService() : new Naps2ScannerService();
            var paperless = new PaperlessClient(paperlessHttp);
            var analyzers = new DocumentAnalyzerFactory(aiHttp);

            var window = new MainWindow();
            var platform = new PlatformService(window);

            var scan = new ScanViewModel(settings, scanner, pageTools, paperless, analyzers, platform);
            var settingsPage = new SettingsViewModel(settings, paperless, analyzers, platform, store.FilePath);
            var main = new MainViewModel(scan, settingsPage, GetVersion(), demo);

            ApplyTheme(settings.Current.Theme);
            settings.Changed += (_, _) => ApplyTheme(settings.Current.Theme);

            window.DataContext = main;
            desktop.MainWindow = window;
            window.Opened += async (_, _) => await scan.InitializeAsync();
            desktop.Exit += (_, _) =>
            {
                (scanner as IDisposable)?.Dispose();
                pageTools.Dispose();
            };

            if (store.ImportedLegacyConfig)
            {
                scan.Notice = new Notice(NoticeKind.Info, "Your settings were imported",
                    "Found a config.yaml from the previous version and carried its settings over.");
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void ApplyTheme(AppTheme theme) => RequestedThemeVariant = theme switch
    {
        AppTheme.Light => ThemeVariant.Light,
        AppTheme.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };

    private static string GetVersion()
    {
        var version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.1";
        var metadata = version.IndexOf('+');
        return "v" + (metadata >= 0 ? version[..metadata] : version).TrimStart('v');
    }
}
