using System.Net;
using PaperlessScanner.Core.Paperless;

namespace PaperlessScanner.Tests;

public class PaperlessClientTests
{
    private const string Url = "https://paperless.example.com";
    private const string Token = "secret-token";

    [Theory]
    [InlineData("https://p.example.com/", "https://p.example.com")]
    [InlineData("  http://nas:8010/api/ ", "http://nas:8010")]
    [InlineData("https://p.example.com/dashboard", "https://p.example.com")]
    [InlineData("https://example.com/paperless", "https://example.com/paperless")]
    public void NormalizeBaseUrl_reduces_pasted_addresses_to_the_server_root(string input, string expected) =>
        Assert.Equal(expected, PaperlessClient.NormalizeBaseUrl(input));

    [Theory]
    [InlineData("https://paperless.example.com", true)]
    [InlineData("http://192.168.1.20:8000", true)]
    [InlineData("paperless.example.com", false)]
    [InlineData("", false)]
    [InlineData("https://", false)]
    public void ValidateBaseUrl_requires_a_scheme_and_host(string input, bool valid) =>
        Assert.Equal(valid, PaperlessClient.ValidateBaseUrl(input) is null);

    [Fact]
    public async Task TestConnection_reports_the_server_version()
    {
        var handler = new StubHandler((_, _) =>
        {
            var response = StubHandler.Json("""{"count":0,"next":null,"results":[]}""");
            response.Headers.Add("X-Version", "2.14.7");
            return response;
        });

        var info = await new PaperlessClient(new HttpClient(handler)).TestConnectionAsync(Url + "/", Token);

        Assert.Equal("2.14.7", info.ServerVersion);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://paperless.example.com/api/tags/?page_size=1", request.Uri.ToString());
        Assert.Equal("Token secret-token", request.Request.Headers.Authorization!.ToString());
    }

    [Fact]
    public async Task TestConnection_explains_a_rejected_token()
    {
        var handler = new StubHandler((_, _) => StubHandler.Json("""{"detail":"Invalid token."}""", HttpStatusCode.Unauthorized));

        var ex = await Assert.ThrowsAsync<PaperlessException>(
            () => new PaperlessClient(new HttpClient(handler)).TestConnectionAsync(Url, Token));

        Assert.Contains("rejected the API token", ex.Message);
    }

    [Fact]
    public async Task TestConnection_rejects_a_server_that_is_not_paperless()
    {
        var handler = new StubHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>Welcome to nginx</html>") });

        var ex = await Assert.ThrowsAsync<PaperlessException>(
            () => new PaperlessClient(new HttpClient(handler)).TestConnectionAsync(Url, Token));

        Assert.Contains("not like Paperless-ngx", ex.Message);
    }

    [Fact]
    public async Task TestConnection_explains_an_unreachable_server()
    {
        var handler = new StubHandler((_, _) => throw new HttpRequestException("No such host"));

        var ex = await Assert.ThrowsAsync<PaperlessException>(
            () => new PaperlessClient(new HttpClient(handler)).TestConnectionAsync(Url, Token));

        Assert.Contains("Couldn't reach https://paperless.example.com", ex.Message);
    }

    [Fact]
    public async Task GetCatalog_follows_paging_on_the_configured_server()
    {
        // Behind a reverse proxy Paperless reports "next" with its internal host name.
        var handler = new StubHandler((request, _) => request.RequestUri!.PathAndQuery switch
        {
            "/api/tags/?page_size=250" => StubHandler.Json(
                """{"next":"http://internal:8000/api/tags/?page=2&page_size=250","results":[{"id":1,"name":"taxes"}]}"""),
            "/api/tags/?page=2&page_size=250" => StubHandler.Json("""{"next":null,"results":[{"id":2,"name":"Home"}]}"""),
            "/api/correspondents/?page_size=250" => StubHandler.Json("""{"next":null,"results":[{"id":7,"name":"Northwind"}]}"""),
            _ => StubHandler.Json("""{"next":null,"results":[]}"""),
        });

        var catalog = await new PaperlessClient(new HttpClient(handler)).GetCatalogAsync(Url, Token);

        Assert.Equal(["Home", "taxes"], catalog.Tags);
        Assert.Equal(["Northwind"], catalog.Correspondents);
        Assert.Empty(catalog.DocumentTypes);
        Assert.All(handler.Requests, r => Assert.Equal("paperless.example.com", r.Uri.Host));
    }

    [Fact]
    public async Task Upload_sends_metadata_and_creates_names_that_do_not_exist_yet()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("scan.pdf"), "%PDF-test");
        var handler = new StubHandler((request, _) => (request.Method.Method, request.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/correspondents/") => StubHandler.Json("""{"next":null,"results":[{"id":7,"name":"Northwind Energy"}]}"""),
            ("GET", "/api/document_types/") => StubHandler.Json("""{"next":null,"results":[]}"""),
            ("POST", "/api/document_types/") => StubHandler.Json("""{"id":31,"name":"Invoice"}""", HttpStatusCode.Created),
            ("GET", "/api/tags/") => StubHandler.Json("""{"next":null,"results":[{"id":3,"name":"Utilities"}]}"""),
            ("POST", "/api/tags/") => StubHandler.Json("""{"id":44,"name":"2026"}""", HttpStatusCode.Created),
            ("POST", "/api/documents/post_document/") => StubHandler.Json("\"task-uuid\""),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        });

        await new PaperlessClient(new HttpClient(handler)).UploadAsync(Url, Token, new PaperlessUpload
        {
            FilePath = dir.File("scan.pdf"),
            FileName = "Electricity bill.pdf",
            Title = "Electricity bill",
            Created = new DateOnly(2026, 11, 28),
            Correspondent = "northwind energy", // matched case-insensitively
            DocumentType = "Invoice",
            Tags = ["utilities", "2026"],
        });

        var upload = handler.Requests.Single(r => r.Uri.AbsolutePath == "/api/documents/post_document/");
        Assert.Contains("name=document; filename=\"Electricity bill.pdf\"", upload.Body);
        Assert.Contains("%PDF-test", upload.Body);
        Assert.Equal("Electricity bill", Field(upload.Body, "title"));
        Assert.Equal("2026-11-28", Field(upload.Body, "created"));
        Assert.Equal("7", Field(upload.Body, "correspondent"));
        Assert.Equal("31", Field(upload.Body, "document_type"));
        Assert.Equal(["3", "44"], Fields(upload.Body, "tags"));

        var createdType = handler.Requests.Single(r => r.Method == HttpMethod.Post && r.Uri.AbsolutePath == "/api/document_types/");
        Assert.Equal("""{"name":"Invoice"}""", createdType.Body);

        // Paperless (Django REST Framework) reads a body without Content-Length as empty and answers 400.
        var createIndex = handler.Requests.IndexOf(createdType);
        Assert.Equal(createdType.Body.Length, handler.ContentLengths[createIndex]);
        Assert.DoesNotContain(handler.Requests, r => r.Method == HttpMethod.Post && r.Uri.AbsolutePath == "/api/correspondents/");
    }

    [Fact]
    public async Task Upload_without_metadata_only_sends_the_file()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("scan.pdf"), "%PDF-test");
        var handler = new StubHandler((_, _) => StubHandler.Json("\"task-uuid\""));

        await new PaperlessClient(new HttpClient(handler)).UploadAsync(Url, Token,
            new PaperlessUpload { FilePath = dir.File("scan.pdf"), FileName = "scan.pdf" });

        var request = Assert.Single(handler.Requests);
        Assert.Empty(Fields(request.Body, "title"));
        Assert.Empty(Fields(request.Body, "tags"));
    }

    [Fact]
    public async Task Upload_surfaces_the_reason_paperless_gives_for_a_failure()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("scan.pdf"), "%PDF-test");
        var handler = new StubHandler((_, _) =>
            StubHandler.Json("""{"document":["File type application/x-foo not supported"]}""", HttpStatusCode.BadRequest));

        var ex = await Assert.ThrowsAsync<PaperlessException>(() => new PaperlessClient(new HttpClient(handler)).UploadAsync(
            Url, Token, new PaperlessUpload { FilePath = dir.File("scan.pdf"), FileName = "scan.pdf" }));

        Assert.Contains("HTTP 400", ex.Message);
        Assert.Contains("File type application/x-foo not supported", ex.Message);
    }

    private static string Field(string multipartBody, string name) => Assert.Single(Fields(multipartBody, name));

    private static List<string> Fields(string multipartBody, string name)
    {
        var values = new List<string>();
        var marker = $"name={name}\r\n\r\n";
        var index = 0;
        while ((index = multipartBody.IndexOf(marker, index, StringComparison.Ordinal)) >= 0)
        {
            var start = index + marker.Length;
            var end = multipartBody.IndexOf("\r\n", start, StringComparison.Ordinal);
            values.Add(multipartBody[start..end]);
            index = end;
        }

        return values;
    }
}
