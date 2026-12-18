using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using PaperlessScanner.Core.Ai;
using PaperlessScanner.Core.Models;
using PaperlessScanner.Core.Paperless;
using PaperlessScanner.Core.Scanning;
using PaperlessScanner.Core.ViewModels;
using PaperlessScanner.Tests;
using PaperlessScanner.Views;

[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]

namespace PaperlessScanner.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        .WithInterFont();
}

/// <summary>
/// Loads the real window with the real XAML against the demo scanner and renders it off-screen.
/// Catches broken bindings, missing resources and layout exceptions, and leaves a PNG of each
/// state in the test output folder (set PAPERLESS_SCANNER_SCREENSHOTS to choose another folder).
/// </summary>
public class UiSmokeTests
{
    private static readonly string ScreenshotDirectory =
        Environment.GetEnvironmentVariable("PAPERLESS_SCANNER_SCREENSHOTS")
        ?? Path.Combine(AppContext.BaseDirectory, "screenshots");

    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public async Task The_whole_scan_to_upload_flow_renders(string theme)
    {
        Application.Current!.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;

        var settings = new InMemorySettings();
        var paperless = new FakePaperless
        {
            Catalog = new PaperlessCatalog(["Northwind Energy", "City Water"], ["Invoice", "Letter"], ["Utilities", "Home"]),
        };
        var analyzer = new FakeAnalyzer(new DocumentSuggestion(
            "Electricity bill November 2026", new DateOnly(2026, 11, 28), "Northwind Energy", "Invoice", ["Utilities", "Home"]));
        using var tools = new PageTools();
        var platform = new FakePlatform();
        var analyzers = new FakeAnalyzerFactory(analyzer);
        var scan = new ScanViewModel(settings, new DemoScannerService(), tools, paperless, analyzers, platform);
        var settingsPage = new SettingsViewModel(settings, paperless, analyzers, platform,
            Path.Combine("C:", "Users", "you", "AppData", "Roaming", "PaperlessScanner", "settings.json"));
        var main = new MainViewModel(scan, settingsPage, "v1.0.0");

        var window = new MainWindow { DataContext = main, Width = 1200, Height = 800 };
        window.Show();
        await scan.InitializeAsync();
        Capture(window, $"1-first-run-{theme}");

        // First run: fill in the settings page.
        main.ShowSettingsCommand.Execute(null);
        settingsPage.PaperlessUrl = "https://paperless.example.com";
        settingsPage.PaperlessToken = "0123456789abcdef0123456789abcdef";
        await settingsPage.TestPaperlessCommand.ExecuteAsync(null);
        settingsPage.SelectedProvider = settingsPage.Providers.Single(p => p.Value == AiProvider.Custom);
        settingsPage.CustomEndpoint = "http://localhost:11434/v1";
        settingsPage.CustomModel = "llama3.2-vision";
        await settingsPage.TestAiCommand.ExecuteAsync(null);
        Capture(window, $"2-settings-{theme}");

        settingsPage.SelectedProvider = settingsPage.Providers.Single(p => p.Value == AiProvider.Claude);
        settingsPage.ClaudeApiKey = "sk-ant-test";
        await settingsPage.TestAiCommand.ExecuteAsync(null);
        Assert.True(settingsPage.IsAiTestPassed);
        Capture(window, $"2b-settings-claude-{theme}");

        // A tall window shows the whole AI card, including the field toggles.
        settingsPage.SuggestTags = false;
        window.Height = 1700;
        Capture(window, $"2c-settings-ai-fields-{theme}");
        window.Height = 800;
        settingsPage.SuggestTags = true;

        // The local provider shows its model choice and whether Tesseract is installed; no network test here.
        settingsPage.SelectedProvider = settingsPage.Providers.Single(p => p.Value == AiProvider.Local);
        Assert.True(settingsPage.IsLocal);
        window.Height = 1700;
        Capture(window, $"2d-settings-local-{theme}");
        window.Height = 800;

        settingsPage.SelectedProvider = settingsPage.Providers.Single(p => p.Value == AiProvider.OpenAi);
        settingsPage.SaveCommand.Execute(null);
        Assert.Equal("Enter your OpenAI API key.", settingsPage.SaveError);
        Assert.True(main.IsSettingsPage); // a failed save stays put
        Capture(window, $"3-settings-validation-{theme}");

        settingsPage.OpenAiApiKey = "sk-test";
        settingsPage.SaveCommand.Execute(null);
        Assert.True(settingsPage.JustSaved);
        Assert.True(main.IsScanPage); // saving returns to the scan page

        // Scan three pages from the feeder; the AI fills in the details.
        scan.SelectedSource = scan.Sources.Single(s => s.Value == ScanSource.Feeder);
        await scan.ScanCommand.ExecuteAsync(null);
        Assert.Equal(3, scan.Pages.Count);
        Assert.Equal("Electricity bill November 2026", scan.Title);
        scan.SelectedPage = scan.Pages[0];
        Capture(window, $"4-scanned-{theme}");

        await scan.UploadCommand.ExecuteAsync(null);
        Assert.Single(paperless.Uploads);
        Assert.Equal(NoticeKind.Success, scan.Notice!.Kind);
        Capture(window, $"5-uploaded-{theme}");

        window.Close();
    }

    [AvaloniaFact]
    public async Task Exported_pdf_contains_every_scanned_page()
    {
        using var dir = new TempDir();
        using var tools = new PageTools();
        var pages = new List<byte[]>();
        var device = new ScannerDevice("demo:flatbed", "Demo", "Demo");
        await foreach (var page in new DemoScannerService().ScanAsync(
                           new ScanRequest(device, ScanSource.Feeder, 300, ScanColorMode.Color, ScanPaperSize.Letter)))
        {
            pages.Add(page.Jpeg);
        }

        await tools.ExportPdfAsync(pages, dir.File("out.pdf"));

        var pdf = File.ReadAllBytes(dir.File("out.pdf"));
        Assert.Equal("%PDF-"u8.ToArray(), pdf[..5]);
        var text = System.Text.Encoding.Latin1.GetString(pdf);
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(text, @"/Type\s*/Page[^s]").Count);

        // Rotating swaps the page's width and height.
        var rotated = tools.RotateClockwise(pages[0]);
        using var before = SkiaSharp.SKBitmap.Decode(pages[0]);
        using var after = SkiaSharp.SKBitmap.Decode(rotated);
        Assert.Equal((before.Width, before.Height), (after.Height, after.Width));

        using var small = SkiaSharp.SKBitmap.Decode(tools.Downscale(pages[0], 800));
        Assert.Equal(800, Math.Max(small.Width, small.Height));
    }

    private static void Capture(Window window, string name)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Directory.CreateDirectory(ScreenshotDirectory);
#pragma warning disable CS0618 // The quality-less overload is all a PNG needs.
        frame.Save(Path.Combine(ScreenshotDirectory, name + ".png"));
#pragma warning restore CS0618
    }
}
