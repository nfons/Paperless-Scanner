using PaperlessScanner.Core.Ai;
using PaperlessScanner.Core.Models;
using PaperlessScanner.Core.Paperless;
using PaperlessScanner.Core.Scanning;
using PaperlessScanner.Core.ViewModels;

namespace PaperlessScanner.Tests;

public class ScanViewModelTests
{
    private static readonly AppSettings Connected = new()
    {
        PaperlessUrl = "https://paperless.example.com",
        PaperlessToken = "token",
    };

    private static readonly AppSettings ConnectedWithAi = Connected with
    {
        AiProvider = AiProvider.OpenAi,
        OpenAiApiKey = "sk-test",
    };

    private readonly FakeScanner _scanner = new();
    private readonly FakePageTools _tools = new();
    private readonly FakePaperless _paperless = new();
    private readonly FakePlatform _platform = new();

    private (ScanViewModel Vm, InMemorySettings Settings) Create(AppSettings? settings = null, IDocumentAnalyzer? analyzer = null)
    {
        var service = new InMemorySettings(settings);
        var vm = new ScanViewModel(service, _scanner, _tools, _paperless, new FakeAnalyzerFactory(analyzer), _platform);
        return (vm, service);
    }

    [Fact]
    public async Task Startup_finds_scanners_and_selects_the_one_used_last_time()
    {
        _scanner.Devices.Add(new ScannerDevice("fake:2", "Office MFP", "Test"));
        var (vm, settings) = Create(new AppSettings { LastScannerId = "fake:2" });

        await vm.InitializeAsync();

        Assert.Equal(2, vm.Devices.Count);
        Assert.Equal("fake:2", vm.SelectedDevice!.Id);
        Assert.False(vm.IsSearchingDevices);
        Assert.Equal(0, settings.Saves); // restoring a selection isn't a user choice
        Assert.True(vm.ScanCommand.CanExecute(null));
    }

    [Fact]
    public async Task With_no_scanner_the_scan_button_is_disabled_and_the_page_says_so()
    {
        _scanner.Devices.Clear();
        var (vm, _) = Create();

        await vm.InitializeAsync();

        Assert.True(vm.HasNoDevices);
        Assert.False(vm.ScanCommand.CanExecute(null));
    }

    [Fact]
    public async Task Scan_collects_pages_and_selects_the_newest()
    {
        _scanner.PagesToReturn.AddRange([[1], [2], [3]]);
        var (vm, _) = Create(new AppSettings { Source = ScanSource.Feeder, Dpi = 200, ColorMode = ScanColorMode.Grayscale });
        await vm.InitializeAsync();

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Equal(3, vm.Pages.Count);
        Assert.Equal([1, 2, 3], vm.Pages.Select(p => p.Number));
        Assert.Same(vm.Pages[2], vm.SelectedPage);
        Assert.True(vm.HasDocument);
        Assert.False(vm.IsScanning);
        Assert.Null(vm.Notice);
        Assert.Equal("Scan more pages", vm.ScanButtonText);
        Assert.Equal(new ScanRequest(vm.SelectedDevice!, ScanSource.Feeder, 200, ScanColorMode.Grayscale, ScanPaperSize.Letter),
            _scanner.LastRequest);
    }

    [Fact]
    public async Task Scan_without_an_ai_provider_leaves_the_details_empty()
    {
        _scanner.PagesToReturn.Add([1]);
        var analyzer = new FakeAnalyzer(new DocumentSuggestion("Should not be used", null, null, null, []));
        var (vm, _) = Create(Connected, analyzer);
        await vm.InitializeAsync();

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Equal("", vm.Title);
        Assert.Equal(0, analyzer.Calls);
        Assert.False(vm.IsAiEnabled);
    }

    [Fact]
    public async Task Scan_fills_in_the_details_the_ai_suggests_reusing_paperless_names()
    {
        _scanner.PagesToReturn.Add([1]);
        _paperless.Catalog = new PaperlessCatalog(["Northwind Energy"], ["Invoice"], ["Utilities"]);
        var analyzer = new FakeAnalyzer(new DocumentSuggestion(
            "Electricity bill November 2026", new DateOnly(2026, 11, 28), "northwind energy", "Invoice", ["utilities", "2026"]));
        var (vm, _) = Create(ConnectedWithAi, analyzer);
        await vm.InitializeAsync();

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Equal("Electricity bill November 2026", vm.Title);
        Assert.Equal(new DateTime(2026, 11, 28), vm.DocumentDate);
        Assert.Equal("Northwind Energy", vm.Correspondent); // Paperless spelling, not the AI's
        Assert.Equal("Invoice", vm.DocumentType);
        Assert.Equal(["Utilities", "2026"], vm.Tags);
        Assert.True(vm.WasSuggested);
        Assert.False(vm.IsAnalyzing);
        Assert.Equal(["Northwind Energy"], analyzer.LastHints!.Correspondents);
    }

    [Fact]
    public async Task Details_turned_off_in_settings_are_not_filled_in()
    {
        _scanner.PagesToReturn.Add([1]);
        var analyzer = new FakeAnalyzer(new DocumentSuggestion(
            "Electricity bill", new DateOnly(2026, 11, 28), "Northwind Energy", "Invoice", ["utilities"]));
        var (vm, _) = Create(ConnectedWithAi with { SuggestTitle = false, SuggestCorrespondent = false, SuggestTags = false }, analyzer);
        await vm.InitializeAsync();

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Equal("", vm.Title);
        Assert.Equal("", vm.Correspondent);
        Assert.Empty(vm.Tags);
        Assert.Equal(new DateTime(2026, 11, 28), vm.DocumentDate);
        Assert.Equal("Invoice", vm.DocumentType);
        Assert.Equal(SuggestionFields.Date | SuggestionFields.DocumentType, analyzer.LastHints!.Fields);
    }

    [Fact]
    public async Task With_every_detail_turned_off_the_ai_is_not_used()
    {
        _scanner.PagesToReturn.Add([1]);
        var analyzer = new FakeAnalyzer(new DocumentSuggestion("From AI", null, null, null, []));
        var (vm, _) = Create(ConnectedWithAi with
        {
            SuggestTitle = false, SuggestDate = false, SuggestCorrespondent = false,
            SuggestDocumentType = false, SuggestTags = false,
        }, analyzer);
        await vm.InitializeAsync();

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Equal(0, analyzer.Calls);
        Assert.False(vm.IsAiEnabled);
        Assert.False(vm.SuggestCommand.CanExecute(null));
    }

    [Fact]
    public async Task Automatic_suggestions_can_be_turned_off_and_requested_by_hand()
    {
        _scanner.PagesToReturn.Add([1]);
        var analyzer = new FakeAnalyzer(new DocumentSuggestion("From AI", null, null, null, []));
        var (vm, _) = Create(ConnectedWithAi with { AutoSuggest = false }, analyzer);
        await vm.InitializeAsync();

        await vm.ScanCommand.ExecuteAsync(null);
        Assert.Equal(0, analyzer.Calls);

        vm.Title = "Typed by hand";
        await vm.SuggestCommand.ExecuteAsync(null);

        Assert.Equal("From AI", vm.Title); // an explicit request overwrites
    }

    [Fact]
    public async Task Scanning_more_pages_does_not_overwrite_details_already_there()
    {
        _scanner.PagesToReturn.Add([1]);
        var analyzer = new FakeAnalyzer(new DocumentSuggestion("From AI", null, null, null, []));
        var (vm, _) = Create(ConnectedWithAi, analyzer);
        await vm.InitializeAsync();
        await vm.ScanCommand.ExecuteAsync(null);
        vm.Title = "My own title";

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.Pages.Count);
        Assert.Equal("My own title", vm.Title);
        Assert.Equal(1, analyzer.Calls);
    }

    [Fact]
    public async Task An_ai_failure_is_a_warning_and_the_scan_is_kept()
    {
        _scanner.PagesToReturn.Add([1]);
        var (vm, _) = Create(ConnectedWithAi, new FakeAnalyzer(error: new AiException("OpenAI rejected the API key.")));
        await vm.InitializeAsync();

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Single(vm.Pages);
        Assert.Equal(NoticeKind.Warning, vm.Notice!.Kind);
        Assert.Equal("OpenAI rejected the API key.", vm.Notice.Message);
        Assert.False(vm.IsAnalyzing);
    }

    [Fact]
    public async Task A_scanner_error_is_shown_inline()
    {
        _scanner.ScanError = new ScannerException("The document feeder is empty.");
        var (vm, _) = Create();
        await vm.InitializeAsync();

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Equal(NoticeKind.Error, vm.Notice!.Kind);
        Assert.Equal("The document feeder is empty.", vm.Notice.Message);
        Assert.False(vm.HasDocument);
        Assert.False(vm.IsScanning);
    }

    [Fact]
    public async Task A_scan_that_returns_nothing_says_so()
    {
        var (vm, _) = Create();
        await vm.InitializeAsync();

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Equal(NoticeKind.Warning, vm.Notice!.Kind);
        Assert.Equal("Nothing was scanned", vm.Notice.Title);
    }

    [Fact]
    public async Task Cancelling_keeps_the_pages_already_scanned()
    {
        _scanner.PagesToReturn.Add([1]);
        _scanner.WaitForCancellation = true;
        var (vm, _) = Create();
        await vm.InitializeAsync();

        var scan = vm.ScanCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.Pages.Count == 1);
        Assert.True(vm.IsScanning);
        vm.ScanCancelCommand.Execute(null);
        await scan;

        Assert.Single(vm.Pages);
        Assert.False(vm.IsScanning);
        Assert.Equal("Scan cancelled", vm.Notice!.Title);
    }

    [Fact]
    public async Task Pages_can_be_rotated_and_removed()
    {
        _scanner.PagesToReturn.AddRange([[1], [2], [3]]);
        var (vm, _) = Create();
        await vm.InitializeAsync();
        await vm.ScanCommand.ExecuteAsync(null);

        vm.SelectedPage = vm.Pages[0];
        await vm.RotatePageCommand.ExecuteAsync(null);
        Assert.Equal([1, 0xFF], vm.Pages[0].Image);

        vm.RemovePageCommand.Execute(null);
        Assert.Equal([1, 2], vm.Pages.Select(p => p.Number));
        Assert.Equal([2], vm.SelectedPage!.Image);

        vm.RemovePageCommand.Execute(null);
        vm.RemovePageCommand.Execute(null);
        Assert.False(vm.HasDocument);
        Assert.False(vm.RemovePageCommand.CanExecute(null));
    }

    [Fact]
    public async Task Upload_sends_a_pdf_with_the_details_then_starts_a_fresh_document()
    {
        _scanner.PagesToReturn.AddRange([[1], [2]]);
        var (vm, _) = Create(Connected);
        await vm.InitializeAsync();
        await vm.ScanCommand.ExecuteAsync(null);
        vm.Title = "Car insurance: renewal 2026";
        vm.DocumentDate = new DateTime(2026, 5, 2);
        vm.Correspondent = " Contoso Insurance ";
        vm.NewTag = "car, insurance";
        vm.AddTagCommand.Execute(null);
        vm.NewTag = "pending"; // typed but not confirmed

        await vm.UploadCommand.ExecuteAsync(null);

        var upload = Assert.Single(_paperless.Uploads);
        Assert.Equal("Car insurance: renewal 2026", upload.Title);
        Assert.Equal("Car insurance renewal 2026.pdf", upload.FileName);
        Assert.Equal(new DateOnly(2026, 5, 2), upload.Created);
        Assert.Equal("Contoso Insurance", upload.Correspondent);
        Assert.Null(upload.DocumentType);
        Assert.Equal(["car", "insurance", "pending"], upload.Tags);
        Assert.Equal("%PDF-fake", _paperless.UploadedFileContent);
        Assert.False(File.Exists(upload.FilePath)); // temporary PDF is cleaned up

        Assert.Equal(NoticeKind.Success, vm.Notice!.Kind);
        Assert.False(vm.HasDocument);
        Assert.Equal("", vm.Title);
        Assert.Empty(vm.Tags);
        Assert.False(vm.IsUploading);
    }

    [Fact]
    public async Task A_failed_upload_keeps_the_document_so_it_can_be_retried()
    {
        _scanner.PagesToReturn.Add([1]);
        var (vm, _) = Create(Connected);
        await vm.InitializeAsync();
        await vm.ScanCommand.ExecuteAsync(null);
        vm.Title = "Keep me";
        _paperless.Error = new PaperlessException("Paperless-ngx rejected the API token.");

        await vm.UploadCommand.ExecuteAsync(null);

        Assert.Equal(NoticeKind.Error, vm.Notice!.Kind);
        Assert.Equal("Paperless-ngx rejected the API token.", vm.Notice.Message);
        Assert.Single(vm.Pages);
        Assert.Equal("Keep me", vm.Title);
        Assert.True(vm.UploadCommand.CanExecute(null));
    }

    [Fact]
    public async Task Upload_is_unavailable_until_paperless_is_set_up()
    {
        _scanner.PagesToReturn.Add([1]);
        var (vm, settings) = Create();
        await vm.InitializeAsync();
        await vm.ScanCommand.ExecuteAsync(null);

        Assert.True(vm.ShowConnectPrompt);
        Assert.False(vm.UploadCommand.CanExecute(null));
        Assert.Equal(ConnectionState.NotConfigured, vm.PaperlessState);

        settings.Update(Connected);
        await WaitUntil(() => vm.PaperlessState == ConnectionState.Connected);

        Assert.False(vm.ShowConnectPrompt);
        Assert.True(vm.UploadCommand.CanExecute(null));
        Assert.Equal("Connected to paperless.example.com", vm.PaperlessStatusText);
    }

    [Fact]
    public async Task An_unreachable_server_is_reported_in_the_status_not_as_a_popup()
    {
        _paperless.Error = new PaperlessException("Couldn't reach https://paperless.example.com.");
        var (vm, _) = Create(Connected);

        await vm.InitializeAsync();

        Assert.Equal(ConnectionState.Failed, vm.PaperlessState);
        Assert.Equal("Can't reach paperless.example.com", vm.PaperlessStatusText);
        Assert.Null(vm.Notice);
    }

    [Fact]
    public async Task Changing_scan_options_remembers_them_without_reconnecting()
    {
        var (vm, settings) = Create(Connected);
        await vm.InitializeAsync();
        var requestsBefore = _paperless.CatalogRequests;

        vm.SelectedSource = vm.Sources.Single(s => s.Value == ScanSource.Duplex);
        vm.SelectedDpi = vm.DpiOptions.Single(d => d.Value == 600);

        Assert.Equal(ScanSource.Duplex, settings.Current.Source);
        Assert.Equal(600, settings.Current.Dpi);
        Assert.Equal(requestsBefore, _paperless.CatalogRequests);
    }

    [Fact]
    public async Task Opening_a_pdf_uploads_the_file_as_it_is()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("tax_return_2025.pdf"), "%PDF-original");
        _platform.DocumentToPick = dir.File("tax_return_2025.pdf");
        var (vm, _) = Create(Connected);
        await vm.InitializeAsync();

        await vm.OpenFileCommand.ExecuteAsync(null);

        Assert.True(vm.ShowFileCard);
        Assert.Equal("tax return 2025", vm.Title);
        Assert.False(vm.SavePdfCommand.CanExecute(null));

        await vm.UploadCommand.ExecuteAsync(null);

        var upload = Assert.Single(_paperless.Uploads);
        Assert.Equal("tax_return_2025.pdf", upload.FileName);
        Assert.Equal("%PDF-original", _paperless.UploadedFileContent);
        Assert.Equal(0, _tools.Exports);
        Assert.True(File.Exists(dir.File("tax_return_2025.pdf"))); // the user's file is never deleted
    }

    [Fact]
    public async Task Save_as_pdf_writes_where_the_user_chose()
    {
        using var dir = new TempDir();
        _scanner.PagesToReturn.Add([1]);
        _platform.SavePath = dir.File("out.pdf");
        var (vm, _) = Create();
        await vm.InitializeAsync();
        await vm.ScanCommand.ExecuteAsync(null);

        await vm.SavePdfCommand.ExecuteAsync(null);

        Assert.True(File.Exists(dir.File("out.pdf")));
        Assert.Equal(NoticeKind.Success, vm.Notice!.Kind);
        Assert.True(vm.HasDocument); // saving a copy doesn't end the document
    }

    [Theory]
    [InlineData("Car insurance: renewal 2026", "Car insurance renewal 2026")]
    [InlineData("  a/b\\c?  ", "a b c")]
    [InlineData("", "scan")]
    [InlineData("...", "scan")]
    public void File_names_are_derived_safely_from_titles(string title, string expected) =>
        Assert.Equal(expected, FileNames.FromTitle(title));

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 400 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "Timed out waiting for the view model.");
    }
}
