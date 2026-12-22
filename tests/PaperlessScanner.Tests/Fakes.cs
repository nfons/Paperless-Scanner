using System.Net;
using System.Runtime.CompilerServices;
using PaperlessScanner.Core.Ai;
using PaperlessScanner.Core.Models;
using PaperlessScanner.Core.Paperless;
using PaperlessScanner.Core.Scanning;
using PaperlessScanner.Core.Services;
using PaperlessScanner.Core.ViewModels;

namespace PaperlessScanner.Tests;

internal sealed class InMemorySettings(AppSettings? initial = null) : ISettingsService
{
    public AppSettings Current { get; private set; } = initial ?? new AppSettings();

    public event EventHandler? Changed;

    public int Saves { get; private set; }

    public void Update(AppSettings settings)
    {
        if (settings == Current)
        {
            return;
        }

        Current = settings;
        Saves++;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

internal sealed class FakeScanner : IScannerService
{
    public List<ScannerDevice> Devices { get; } = [new("fake:1", "Fake Scanner", "Test")];
    public List<byte[]> PagesToReturn { get; } = [];
    public Exception? ScanError { get; set; }
    public bool WaitForCancellation { get; set; }
    public ScanRequest? LastRequest { get; private set; }

    public async IAsyncEnumerable<ScannerDevice> FindDevicesAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (var device in Devices)
        {
            await Task.Yield();
            yield return device;
        }
    }

    public async IAsyncEnumerable<ScannedPage> ScanAsync(ScanRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        LastRequest = request;
        foreach (var page in PagesToReturn)
        {
            await Task.Yield();
            yield return new ScannedPage(page);
        }

        if (WaitForCancellation)
        {
            await Task.Delay(Timeout.Infinite, ct);
        }

        if (ScanError is not null)
        {
            throw ScanError;
        }
    }
}

internal sealed class FakePageTools : IPageTools
{
    public int Exports { get; private set; }
    public int Rotations { get; private set; }

    public Task ExportPdfAsync(IReadOnlyList<byte[]> jpegPages, string path, CancellationToken ct = default)
    {
        Exports++;
        File.WriteAllBytes(path, [.. "%PDF-fake"u8]);
        return Task.CompletedTask;
    }

    public byte[] RotateClockwise(byte[] jpeg)
    {
        Rotations++;
        return [.. jpeg, 0xFF];
    }

    public byte[] Downscale(byte[] image, int maxSide) => image;
}

internal sealed class FakePaperless : IPaperlessClient
{
    public PaperlessCatalog Catalog { get; set; } = PaperlessCatalog.Empty;
    public Exception? Error { get; set; }
    public List<PaperlessUpload> Uploads { get; } = [];
    public string? UploadedFileContent { get; private set; }
    public int CatalogRequests { get; private set; }

    public Task<PaperlessConnectionInfo> TestConnectionAsync(string url, string token, CancellationToken ct = default) =>
        Error is null ? Task.FromResult(new PaperlessConnectionInfo("2.14.7")) : Task.FromException<PaperlessConnectionInfo>(Error);

    public Task<PaperlessCatalog> GetCatalogAsync(string url, string token, CancellationToken ct = default)
    {
        CatalogRequests++;
        return Error is null ? Task.FromResult(Catalog) : Task.FromException<PaperlessCatalog>(Error);
    }

    public Task UploadAsync(string url, string token, PaperlessUpload upload, CancellationToken ct = default)
    {
        if (Error is not null)
        {
            return Task.FromException(Error);
        }

        Uploads.Add(upload);
        UploadedFileContent = File.ReadAllText(upload.FilePath);
        return Task.CompletedTask;
    }
}

internal sealed class FakeAnalyzer(DocumentSuggestion? suggestion = null, Exception? error = null) : IDocumentAnalyzer
{
    public int Calls { get; private set; }
    public AnalysisHints? LastHints { get; private set; }

    public Task<DocumentSuggestion> AnalyzeAsync(byte[] image, string mimeType, AnalysisHints hints, CancellationToken ct = default)
    {
        Calls++;
        LastHints = hints;
        return error is null
            ? Task.FromResult(suggestion ?? DocumentSuggestion.Empty)
            : Task.FromException<DocumentSuggestion>(error);
    }

    public Task TestAsync(CancellationToken ct = default) => error is null ? Task.CompletedTask : Task.FromException(error);
}

internal sealed class FakeAnalyzerFactory(IDocumentAnalyzer? analyzer = null) : IDocumentAnalyzerFactory
{
    /// <summary>Mirrors the real factory: no analyzer unless a provider is selected.</summary>
    public IDocumentAnalyzer? Create(AppSettings settings) =>
        settings.AiProvider == AiProvider.None ? null : analyzer;
}

internal sealed class FakePlatform : IPlatformService
{
    public string? DocumentToPick { get; set; }
    public string? SavePath { get; set; }
    public string? OpenedFolder { get; private set; }

    public Task<string?> PickDocumentAsync() => Task.FromResult(DocumentToPick);

    public Task<string?> PickSavePathAsync(string suggestedFileName) => Task.FromResult(SavePath);

    public void OpenFolder(string folderPath) => OpenedFolder = folderPath;
}

/// <summary>Answers HTTP requests from a script and records what was sent.</summary>
internal sealed class StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<(HttpMethod Method, Uri Uri, string Body, HttpRequestMessage Request)> Requests { get; } = [];

    // Content-Length as it was before the body was read here; reading buffers it and fills the length in.
    public List<long?> ContentLengths { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ContentLengths.Add(request.Content?.Headers.ContentLength);
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        Requests.Add((request.Method, request.RequestUri!, body, request));
        return respond(request, body);
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
}

internal sealed class TempDir : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("paperless-scanner-tests-").FullName;

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
