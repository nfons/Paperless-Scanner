using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PaperlessScanner.Core.Ai;
using PaperlessScanner.Core.Models;
using PaperlessScanner.Core.Paperless;
using PaperlessScanner.Core.Scanning;
using PaperlessScanner.Core.Services;

namespace PaperlessScanner.Core.ViewModels;

// The scan page: pick a scanner, scan pages (or open a file), review the details the AI suggested, upload.
public sealed partial class ScanViewModel : ObservableObject
{
    private const int AiImageMaxSide = 1600;

    private static readonly HashSet<string> PreviewableExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".bmp", ".webp" };

    private readonly ISettingsService _settings;
    private readonly IScannerService _scanner;
    private readonly IPageTools _tools;
    private readonly IPaperlessClient _paperless;
    private readonly IDocumentAnalyzerFactory _analyzers;
    private readonly IPlatformService _platform;

    private CancellationTokenSource? _deviceSearch;
    private CancellationTokenSource? _analysis;
    private bool _restoring;
    private bool _userPickedDevice;
    private string _connectedTo = "";
    private string? _pendingConnection;

    public ScanViewModel(
        ISettingsService settings,
        IScannerService scanner,
        IPageTools tools,
        IPaperlessClient paperless,
        IDocumentAnalyzerFactory analyzers,
        IPlatformService platform)
    {
        _settings = settings;
        _scanner = scanner;
        _tools = tools;
        _paperless = paperless;
        _analyzers = analyzers;
        _platform = platform;

        var current = settings.Current;
        _restoring = true;
        SelectedSource = Sources.FirstOrDefault(o => o.Value == current.Source) ?? Sources[0];
        SelectedDpi = DpiOptions.FirstOrDefault(o => o.Value == current.Dpi) ?? DpiOptions[2];
        SelectedColorMode = ColorModes.FirstOrDefault(o => o.Value == current.ColorMode) ?? ColorModes[0];
        SelectedPaperSize = PaperSizes.FirstOrDefault(o => o.Value == current.PaperSize) ?? PaperSizes[0];
        _restoring = false;

        IsPaperlessConfigured = current.IsPaperlessConfigured;
        IsAiEnabled = IsAiUsable(current);
        PaperlessState = current.IsPaperlessConfigured ? ConnectionState.Checking : ConnectionState.NotConfigured;

        Pages.CollectionChanged += (_, _) => OnDocumentChanged();
        Tags.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasTags));
        settings.Changed += (_, _) => OnSettingsChanged();
    }

    // Raised when the user asks to go to the settings page from here.
    public event EventHandler? SettingsRequested;

    // Scanner and scan options

    public ObservableCollection<ScannerDevice> Devices { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private ScannerDevice? _selectedDevice;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoDevices))]
    private bool _isSearchingDevices;

    public bool HasNoDevices => !IsSearchingDevices && Devices.Count == 0;

    public IReadOnlyList<Option<ScanSource>> Sources { get; } =
    [
        new(ScanSource.Auto, "Automatic"),
        new(ScanSource.Flatbed, "Flatbed"),
        new(ScanSource.Feeder, "Feeder"),
        new(ScanSource.Duplex, "Feeder, both sides"),
    ];

    public IReadOnlyList<Option<int>> DpiOptions { get; } =
    [
        new(150, "150 dpi – small files"),
        new(200, "200 dpi"),
        new(300, "300 dpi – recommended"),
        new(600, "600 dpi – fine detail"),
    ];

    public IReadOnlyList<Option<ScanColorMode>> ColorModes { get; } =
    [
        new(ScanColorMode.Color, "Color"),
        new(ScanColorMode.Grayscale, "Grayscale"),
        new(ScanColorMode.BlackAndWhite, "Black & white"),
    ];

    public IReadOnlyList<Option<ScanPaperSize>> PaperSizes { get; } =
    [
        new(ScanPaperSize.Letter, "Letter"),
        new(ScanPaperSize.A4, "A4"),
        new(ScanPaperSize.Legal, "Legal"),
    ];

    [ObservableProperty]
    private Option<ScanSource> _selectedSource = null!;

    [ObservableProperty]
    private Option<int> _selectedDpi = null!;

    [ObservableProperty]
    private Option<ScanColorMode> _selectedColorMode = null!;

    [ObservableProperty]
    private Option<ScanPaperSize> _selectedPaperSize = null!;

    // The document being prepared

    public ObservableCollection<PageItem> Pages { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RotatePageCommand), nameof(RemovePageCommand))]
    private PageItem? _selectedPage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasImportedFile), nameof(ImportedFileName), nameof(HasDocument), nameof(IsEmpty),
        nameof(ShowFileCard))]
    [NotifyCanExecuteChangedFor(nameof(UploadCommand), nameof(DiscardCommand), nameof(SuggestCommand))]
    private string? _importedFilePath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasImportedPreview), nameof(ShowFileCard), nameof(ShowSuggest))]
    [NotifyCanExecuteChangedFor(nameof(SuggestCommand))]
    private byte[]? _importedPreview;

    public bool HasPages => Pages.Count > 0;
    public bool HasMultiplePages => Pages.Count > 1;
    public bool HasImportedFile => ImportedFilePath is not null;
    public bool HasImportedPreview => ImportedPreview is not null;
    public bool ShowFileCard => HasImportedFile && !HasImportedPreview;
    public string ImportedFileName => ImportedFilePath is null ? "" : Path.GetFileName(ImportedFilePath);
    public bool HasDocument => HasPages || HasImportedFile;
    public bool IsEmpty => !HasDocument;
    public string PageCountText => Pages.Count == 1 ? "1 page" : $"{Pages.Count} pages";
    public string ScanButtonText => HasPages ? "Scan more pages" : "Scan";
    public bool ShowSuggest => IsAiEnabled && (HasPages || HasImportedPreview);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(UploadCommand), nameof(OpenFileCommand),
        nameof(DiscardCommand), nameof(SavePdfCommand))]
    private bool _isScanning;

    [ObservableProperty]
    private string _scanStatus = "";

    // Document details

    [ObservableProperty]
    private string _title = "";

    [ObservableProperty]
    private DateTime? _documentDate;

    [ObservableProperty]
    private string _correspondent = "";

    [ObservableProperty]
    private string _documentType = "";

    public ObservableCollection<string> Tags { get; } = [];

    public bool HasTags => Tags.Count > 0;

    [ObservableProperty]
    private string _newTag = "";

    public ObservableCollection<string> CorrespondentSuggestions { get; } = [];
    public ObservableCollection<string> DocumentTypeSuggestions { get; } = [];
    public ObservableCollection<string> TagSuggestions { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SuggestCommand))]
    private bool _isAnalyzing;

    // True when an AI provider is configured and at least one detail may be suggested.
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SuggestCommand))]
    [NotifyPropertyChangedFor(nameof(ShowSuggest))]
    private bool _isAiEnabled;

    // True once the current document's details were filled in by the AI.
    [ObservableProperty]
    private bool _wasSuggested;

    // Paperless connection and upload

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowConnectPrompt))]
    [NotifyCanExecuteChangedFor(nameof(UploadCommand))]
    private bool _isPaperlessConfigured;

    public bool ShowConnectPrompt => !IsPaperlessConfigured;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPaperlessConnected), nameof(IsPaperlessChecking), nameof(IsPaperlessFailed),
        nameof(IsPaperlessNotConfigured))]
    private ConnectionState _paperlessState;

    public bool IsPaperlessConnected => PaperlessState == ConnectionState.Connected;
    public bool IsPaperlessChecking => PaperlessState == ConnectionState.Checking;
    public bool IsPaperlessFailed => PaperlessState == ConnectionState.Failed;
    public bool IsPaperlessNotConfigured => PaperlessState == ConnectionState.NotConfigured;

    [ObservableProperty]
    private string _paperlessStatusText = "";

    [ObservableProperty]
    private string? _paperlessStatusDetail;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UploadCommand), nameof(ScanCommand), nameof(DiscardCommand), nameof(OpenFileCommand))]
    private bool _isUploading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    private Notice? _notice;

    public bool HasNotice => Notice is not null;

    // Startup

    public Task InitializeAsync() => Task.WhenAll(RefreshDevicesAsync(), RefreshPaperlessAsync());

    // Scanners

    [RelayCommand]
    private async Task RefreshDevicesAsync()
    {
        _deviceSearch?.Cancel();
        var search = _deviceSearch = new CancellationTokenSource();
        var ct = search.Token;

        var preferredId = SelectedDevice?.Id ?? _settings.Current.LastScannerId;
        _userPickedDevice = false;
        _restoring = true;
        Devices.Clear();
        SelectedDevice = null;
        _restoring = false;
        IsSearchingDevices = true;
        OnPropertyChanged(nameof(HasNoDevices));

        try
        {
            await foreach (var device in _scanner.FindDevicesAsync(ct))
            {
                if (ct.IsCancellationRequested)
                {
                    return;
                }

                Devices.Add(device);
                OnPropertyChanged(nameof(HasNoDevices));

                /* Select the first scanner found, but switch to last time's scanner if it
                   turns up later and the user hasn't picked one themselves. */
                if (SelectedDevice is null || (device.Id == preferredId && !_userPickedDevice))
                {
                    _restoring = true;
                    SelectedDevice = device;
                    _restoring = false;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                Notice = new Notice(NoticeKind.Error, "Couldn't look for scanners", ex.Message);
            }
        }
        finally
        {
            if (ReferenceEquals(_deviceSearch, search))
            {
                IsSearchingDevices = false;
                OnPropertyChanged(nameof(HasNoDevices));
            }
        }
    }

    partial void OnSelectedDeviceChanged(ScannerDevice? value)
    {
        if (_restoring || value is null)
        {
            return;
        }

        _userPickedDevice = true;
        _settings.Update(_settings.Current with { LastScannerId = value.Id });
    }

    partial void OnSelectedSourceChanged(Option<ScanSource> value) => SaveScanOptions();

    partial void OnSelectedDpiChanged(Option<int> value) => SaveScanOptions();

    partial void OnSelectedColorModeChanged(Option<ScanColorMode> value) => SaveScanOptions();

    partial void OnSelectedPaperSizeChanged(Option<ScanPaperSize> value) => SaveScanOptions();

    private void SaveScanOptions()
    {
        if (_restoring || SelectedSource is null || SelectedDpi is null || SelectedColorMode is null || SelectedPaperSize is null)
        {
            return;
        }

        _settings.Update(_settings.Current with
        {
            Source = SelectedSource.Value,
            Dpi = SelectedDpi.Value,
            ColorMode = SelectedColorMode.Value,
            PaperSize = SelectedPaperSize.Value,
        });
    }

    // Scanning

    private bool CanScan() => SelectedDevice is not null && !IsScanning && !IsUploading;

    [RelayCommand(CanExecute = nameof(CanScan), IncludeCancelCommand = true)]
    private async Task ScanAsync(CancellationToken ct)
    {
        var device = SelectedDevice;
        if (device is null)
        {
            return;
        }

        Notice = null;
        if (HasImportedFile)
        {
            ClearDocument();
        }

        var startedEmpty = Pages.Count == 0;
        var added = 0;
        IsScanning = true;
        ScanStatus = $"Starting {device.Name}…";
        try
        {
            var request = new ScanRequest(device, SelectedSource.Value, SelectedDpi.Value, SelectedColorMode.Value,
                SelectedPaperSize.Value);
            await foreach (var page in _scanner.ScanAsync(request, ct))
            {
                var item = new PageItem(page.Jpeg, Pages.Count + 1);
                Pages.Add(item);
                SelectedPage = item;
                added++;
                ScanStatus = $"Scanned page {Pages.Count}. Waiting for the next one…";
            }

            if (added == 0)
            {
                Notice = new Notice(NoticeKind.Warning, "Nothing was scanned",
                    "The scanner finished without returning a page. Check that a document is loaded.");
            }
        }
        catch (OperationCanceledException)
        {
            Notice = new Notice(NoticeKind.Info, "Scan cancelled",
                added > 0 ? $"Kept the {(added == 1 ? "page" : $"{added} pages")} scanned before you cancelled." : null);
        }
        catch (Exception ex)
        {
            Notice = new Notice(NoticeKind.Error, "Couldn't scan", ex.Message);
        }
        finally
        {
            IsScanning = false;
            ScanStatus = "";
        }

        if (added > 0 && startedEmpty && _settings.Current.AutoSuggest)
        {
            await SuggestCoreAsync(overwrite: false);
        }
    }

    private bool CanChangeDocument() => !IsScanning && !IsUploading;

    [RelayCommand(CanExecute = nameof(CanChangeDocument))]
    private async Task OpenFileAsync()
    {
        var path = await _platform.PickDocumentAsync();
        if (path is null)
        {
            return;
        }

        ClearDocument();
        Notice = null;
        byte[]? preview = null;
        if (PreviewableExtensions.Contains(Path.GetExtension(path)))
        {
            try
            {
                preview = await Task.Run(() => File.ReadAllBytes(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Notice = new Notice(NoticeKind.Error, "Couldn't open the file", ex.Message);
                return;
            }
        }

        ImportedPreview = preview;
        ImportedFilePath = path;
        Title = Path.GetFileNameWithoutExtension(path).Replace('_', ' ').Trim();

        if (preview is not null && _settings.Current.AutoSuggest)
        {
            // The file name is only a stand-in title; let the AI replace it.
            await SuggestCoreAsync(overwrite: true);
        }
    }

    private bool CanEditPage() => SelectedPage is not null && !IsUploading;

    [RelayCommand(CanExecute = nameof(CanEditPage))]
    private async Task RotatePageAsync()
    {
        var page = SelectedPage;
        if (page is null)
        {
            return;
        }

        try
        {
            var source = page.Image;
            page.Image = await Task.Run(() => _tools.RotateClockwise(source));
        }
        catch (Exception ex)
        {
            Notice = new Notice(NoticeKind.Error, "Couldn't rotate the page", ex.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditPage))]
    private void RemovePage()
    {
        var page = SelectedPage;
        if (page is null)
        {
            return;
        }

        var index = Pages.IndexOf(page);
        Pages.Remove(page);
        for (var i = 0; i < Pages.Count; i++)
        {
            Pages[i].Number = i + 1;
        }

        if (Pages.Count == 0)
        {
            ClearDocument();
        }
        else
        {
            SelectedPage = Pages[Math.Min(index, Pages.Count - 1)];
        }
    }

    private bool CanDiscard() => HasDocument && !IsScanning && !IsUploading;

    [RelayCommand(CanExecute = nameof(CanDiscard))]
    private void Discard()
    {
        ClearDocument();
        Notice = null;
    }

    private void ClearDocument()
    {
        _analysis?.Cancel();
        _analysis = null;
        Pages.Clear();
        SelectedPage = null;
        ImportedPreview = null;
        ImportedFilePath = null;
        Title = "";
        DocumentDate = null;
        Correspondent = "";
        DocumentType = "";
        Tags.Clear();
        NewTag = "";
        WasSuggested = false;
        IsAnalyzing = false;
    }

    private void OnDocumentChanged()
    {
        OnPropertyChanged(nameof(HasPages));
        OnPropertyChanged(nameof(HasMultiplePages));
        OnPropertyChanged(nameof(HasDocument));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(PageCountText));
        OnPropertyChanged(nameof(ScanButtonText));
        OnPropertyChanged(nameof(ShowSuggest));
        UploadCommand.NotifyCanExecuteChanged();
        DiscardCommand.NotifyCanExecuteChanged();
        SavePdfCommand.NotifyCanExecuteChanged();
        SuggestCommand.NotifyCanExecuteChanged();
    }

    // AI suggestions

    private bool IsAiUsable(AppSettings settings) =>
        settings.SuggestionFields != SuggestionFields.None && _analyzers.Create(settings) is not null;

    private bool CanSuggest() => IsAiEnabled && !IsAnalyzing && (HasPages || HasImportedPreview);

    // Asks the AI again and replaces whatever is in the fields.
    [RelayCommand(CanExecute = nameof(CanSuggest))]
    private Task SuggestAsync() => SuggestCoreAsync(overwrite: true);

    private async Task SuggestCoreAsync(bool overwrite)
    {
        var settings = _settings.Current;
        var fields = settings.SuggestionFields;
        var analyzer = fields == SuggestionFields.None ? null : _analyzers.Create(settings);
        var image = Pages.Count > 0 ? Pages[0].Image : ImportedPreview;
        if (analyzer is null || image is null)
        {
            return;
        }

        _analysis?.Cancel();
        var analysis = _analysis = new CancellationTokenSource();
        var ct = analysis.Token;
        IsAnalyzing = true;
        try
        {
            var pageImage = analyzer.WantsFullImage
                ? image
                : await Task.Run(() => _tools.Downscale(image, AiImageMaxSide), ct);
            var hints = new AnalysisHints(
                CorrespondentSuggestions.ToList(), DocumentTypeSuggestions.ToList(), TagSuggestions.ToList(), fields);
            var suggestion = (await analyzer.AnalyzeAsync(pageImage, "image/jpeg", hints, ct)).Only(fields);
            if (ct.IsCancellationRequested)
            {
                return;
            }

            if (suggestion.IsEmpty)
            {
                Notice = new Notice(NoticeKind.Warning, "No suggestions for this document",
                    "The AI couldn't make out the details. You can fill them in by hand.");
                return;
            }

            Apply(suggestion, overwrite);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                Notice = new Notice(NoticeKind.Warning, "AI suggestions aren't available", ex.Message);
            }
        }
        finally
        {
            if (ReferenceEquals(_analysis, analysis))
            {
                IsAnalyzing = false;
            }
        }
    }

    private void Apply(DocumentSuggestion suggestion, bool overwrite)
    {
        if (suggestion.Title is not null && (overwrite || string.IsNullOrWhiteSpace(Title)))
        {
            Title = suggestion.Title;
        }

        if (suggestion.Date is { } date && (overwrite || DocumentDate is null))
        {
            DocumentDate = date.ToDateTime(TimeOnly.MinValue);
        }

        if (suggestion.Correspondent is not null && (overwrite || string.IsNullOrWhiteSpace(Correspondent)))
        {
            Correspondent = MatchExisting(suggestion.Correspondent, CorrespondentSuggestions);
        }

        if (suggestion.DocumentType is not null && (overwrite || string.IsNullOrWhiteSpace(DocumentType)))
        {
            DocumentType = MatchExisting(suggestion.DocumentType, DocumentTypeSuggestions);
        }

        foreach (var tag in suggestion.Tags)
        {
            AddTagCore(MatchExisting(tag, TagSuggestions));
        }

        WasSuggested = true;
    }

    // Uses the existing Paperless spelling when the AI's answer differs only in case.
    private static string MatchExisting(string value, IEnumerable<string> existing) =>
        existing.FirstOrDefault(e => e.Equals(value, StringComparison.OrdinalIgnoreCase)) ?? value;

    // Tags

    [RelayCommand]
    private void AddTag()
    {
        AddTagCore(NewTag);
        NewTag = "";
    }

    [RelayCommand]
    private void RemoveTag(string? tag)
    {
        if (tag is not null)
        {
            Tags.Remove(tag);
        }
    }

    private void AddTagCore(string? tag)
    {
        foreach (var part in (tag ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Tags.Any(t => t.Equals(part, StringComparison.OrdinalIgnoreCase)))
            {
                Tags.Add(MatchExisting(part, TagSuggestions));
            }
        }
    }

    // Paperless

    [RelayCommand]
    private void OpenSettings() => SettingsRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void DismissNotice() => Notice = null;

    [RelayCommand]
    private async Task RefreshPaperlessAsync()
    {
        var settings = _settings.Current;
        IsPaperlessConfigured = settings.IsPaperlessConfigured;
        if (!settings.IsPaperlessConfigured)
        {
            _connectedTo = "";
            PaperlessState = ConnectionState.NotConfigured;
            PaperlessStatusText = "Paperless-ngx isn't set up";
            PaperlessStatusDetail = null;
            ReplaceAll(CorrespondentSuggestions, []);
            ReplaceAll(DocumentTypeSuggestions, []);
            ReplaceAll(TagSuggestions, []);
            return;
        }

        var host = HostOf(settings.PaperlessUrl);
        var key = _pendingConnection = ConnectionKey(settings);
        PaperlessState = ConnectionState.Checking;
        PaperlessStatusText = $"Connecting to {host}…";
        PaperlessStatusDetail = null;
        try
        {
            var catalog = await _paperless.GetCatalogAsync(settings.PaperlessUrl, settings.PaperlessToken);
            if (!SameConnection(settings, _settings.Current))
            {
                return; // Settings changed while we were waiting; a newer refresh is on its way.
            }

            ReplaceAll(CorrespondentSuggestions, catalog.Correspondents);
            ReplaceAll(DocumentTypeSuggestions, catalog.DocumentTypes);
            ReplaceAll(TagSuggestions, catalog.Tags);
            _connectedTo = key;
            PaperlessState = ConnectionState.Connected;
            PaperlessStatusText = $"Connected to {host}";
        }
        catch (Exception ex)
        {
            _connectedTo = "";
            PaperlessState = ConnectionState.Failed;
            PaperlessStatusText = $"Can't reach {host}";
            PaperlessStatusDetail = ex.Message;
        }
        finally
        {
            if (_pendingConnection == key)
            {
                _pendingConnection = null;
            }
        }
    }

    private bool CanUpload() => HasDocument && IsPaperlessConfigured && !IsUploading && !IsScanning;

    [RelayCommand(CanExecute = nameof(CanUpload))]
    private async Task UploadAsync()
    {
        var settings = _settings.Current;
        if (!settings.IsPaperlessConfigured || !HasDocument)
        {
            return;
        }

        AddTag(); // Don't lose a tag that was typed but not confirmed with Enter.
        Notice = null;
        IsUploading = true;
        string? tempPdf = null;
        try
        {
            var title = Title.Trim();
            if (title.Length == 0)
            {
                title = HasImportedFile
                    ? Path.GetFileNameWithoutExtension(ImportedFilePath!)
                    : $"Scan {DateTime.Now:yyyy-MM-dd HH.mm}";
            }

            string path;
            string fileName;
            if (HasPages)
            {
                tempPdf = Path.Combine(Path.GetTempPath(), $"paperless-scan-{Guid.NewGuid():N}.pdf");
                await _tools.ExportPdfAsync(Pages.Select(p => p.Image).ToList(), tempPdf);
                path = tempPdf;
                fileName = FileNames.FromTitle(title) + ".pdf";
            }
            else
            {
                path = ImportedFilePath!;
                fileName = Path.GetFileName(path);
            }

            await _paperless.UploadAsync(settings.PaperlessUrl, settings.PaperlessToken, new PaperlessUpload
            {
                FilePath = path,
                FileName = fileName,
                Title = title,
                Created = DocumentDate is { } date ? DateOnly.FromDateTime(date) : null,
                Correspondent = NullIfBlank(Correspondent),
                DocumentType = NullIfBlank(DocumentType),
                Tags = Tags.ToList(),
            });

            ClearDocument();
            Notice = new Notice(NoticeKind.Success, "Uploaded to Paperless-ngx",
                $"“{title}” is being processed and will show up in Paperless shortly.");

            // The upload may have created new correspondents, types or tags.
            _ = RefreshPaperlessAsync();
        }
        catch (Exception ex)
        {
            Notice = new Notice(NoticeKind.Error, "Upload failed", ex.Message);
        }
        finally
        {
            IsUploading = false;
            TryDelete(tempPdf);
        }
    }

    private bool CanSavePdf() => HasPages && !IsScanning;

    [RelayCommand(CanExecute = nameof(CanSavePdf))]
    private async Task SavePdfAsync()
    {
        var suggested = FileNames.FromTitle(string.IsNullOrWhiteSpace(Title) ? $"Scan {DateTime.Now:yyyy-MM-dd}" : Title) + ".pdf";
        var path = await _platform.PickSavePathAsync(suggested);
        if (path is null)
        {
            return;
        }

        try
        {
            await _tools.ExportPdfAsync(Pages.Select(p => p.Image).ToList(), path);
            Notice = new Notice(NoticeKind.Success, "Saved", path);
        }
        catch (Exception ex)
        {
            Notice = new Notice(NoticeKind.Error, "Couldn't save the PDF", ex.Message);
        }
    }

    private void OnSettingsChanged()
    {
        var settings = _settings.Current;
        IsAiEnabled = IsAiUsable(settings);
        IsPaperlessConfigured = settings.IsPaperlessConfigured;

        /* Scan options are saved through the same service; only reconnect when
           the server or token changed. */
        var key = ConnectionKey(settings);
        if (key != _connectedTo && key != _pendingConnection)
        {
            _ = RefreshPaperlessAsync();
        }
    }

    private static bool SameConnection(AppSettings a, AppSettings b) => ConnectionKey(a) == ConnectionKey(b);

    private static string ConnectionKey(AppSettings settings) =>
        settings.IsPaperlessConfigured ? $"{settings.PaperlessUrl}\n{settings.PaperlessToken}" : "";

    private static string HostOf(string url) =>
        Uri.TryCreate(PaperlessClient.NormalizeBaseUrl(url), UriKind.Absolute, out var uri) ? uri.Authority : url;

    private static string? NullIfBlank(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void ReplaceAll(ObservableCollection<string> target, IReadOnlyList<string> items)
    {
        if (target.SequenceEqual(items))
        {
            return;
        }

        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }

    private static void TryDelete(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
