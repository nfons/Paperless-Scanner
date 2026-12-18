using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace PaperlessScanner.Core.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    public MainViewModel(ScanViewModel scan, SettingsViewModel settings, string version, bool isDemo = false)
    {
        Scan = scan;
        Settings = settings;
        Version = version;
        IsDemo = isDemo;
        scan.SettingsRequested += (_, _) => ShowSettings();
        settings.Saved += (_, _) => ShowScan();
    }

    public ScanViewModel Scan { get; }

    public SettingsViewModel Settings { get; }

    public string Version { get; }

    // True when running with the built-in pretend scanner.
    public bool IsDemo { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsScanPage))]
    private bool _isSettingsPage;

    public bool IsScanPage => !IsSettingsPage;

    [RelayCommand]
    private void ShowScan() => IsSettingsPage = false;

    [RelayCommand]
    private void ShowSettings() => IsSettingsPage = true;
}
