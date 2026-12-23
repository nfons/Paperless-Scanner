using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace PaperlessScanner.Core.Paperless;

/* API client for Paperless-ngx. It can test the connection, list correspondents/document types/tags, and upload a document. */
public sealed record PaperlessConnectionInfo(string? ServerVersion);

public sealed record PaperlessCatalog(
    IReadOnlyList<string> Correspondents,
    IReadOnlyList<string> DocumentTypes,
    IReadOnlyList<string> Tags)
{
    public static PaperlessCatalog Empty { get; } = new([], [], []);
}

public sealed record PaperlessUpload
{
    public required string FilePath { get; init; }
    public required string FileName { get; init; }
    public string? Title { get; init; }
    public DateOnly? Created { get; init; }
    public string? Correspondent { get; init; }
    public string? DocumentType { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
}

public sealed class PaperlessException(string message, Exception? inner = null) : Exception(message, inner);

public interface IPaperlessClient
{
    Task<PaperlessConnectionInfo> TestConnectionAsync(string url, string token, CancellationToken ct = default);

    Task<PaperlessCatalog> GetCatalogAsync(string url, string token, CancellationToken ct = default);

 
    /* Uploads a document. Correspondents, types and tags that don't exist yet
       are created first, since Paperless only accepts their IDs. */
    Task UploadAsync(string url, string token, PaperlessUpload upload, CancellationToken ct = default);
}

public sealed class PaperlessClient(HttpClient http) : IPaperlessClient
{
    private const string Correspondents = "correspondents";
    private const string DocumentTypes = "document_types";
    private const string Tags = "tags";

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan UploadTimeout = TimeSpan.FromMinutes(10);

    
    public static string NormalizeBaseUrl(string url)
    {
        var trimmed = url.Trim().TrimEnd('/');
        foreach (var suffix in new[] { "/api", "/dashboard" })
        {
            if (trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed[..^suffix.Length].TrimEnd('/');
            }
        }

        return trimmed;
    }

    // Validates a Paperless base URL. Returns null if valid, or an error message if invalid.
    public static string? ValidateBaseUrl(string url)
    {
        var normalized = NormalizeBaseUrl(url);
        if (normalized.Length == 0)
        {
            return "Enter the address of your Paperless-ngx server.";
        }

        if (!normalized.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !normalized.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return "Start the address with http:// or https://";
        }

        return Uri.TryCreate(normalized, UriKind.Absolute, out var uri) && uri.Host.Length > 0
            ? null
            : "This doesn't look like a valid address.";
    }

    public async Task<PaperlessConnectionInfo> TestConnectionAsync(string url, string token, CancellationToken ct = default)
    {
        using var request = CreateRequest(HttpMethod.Get, url, token, $"{Tags}/?page_size=1");
        using var response = await SendAsync(request, url, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, "connect", ct).ConfigureAwait(false);

        // Any web server can answer 200; make sure this one actually speaks the Paperless API.
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("results", out _))
            {
                throw new JsonException();
            }
        }
        catch (JsonException)
        {
            throw new PaperlessException(
                "The server answered, but not like Paperless-ngx. Check that the address points at your Paperless instance.");
        }

        var version = response.Headers.TryGetValues("X-Version", out var values) ? values.FirstOrDefault() : null;
        return new PaperlessConnectionInfo(version);
    }

    public async Task<PaperlessCatalog> GetCatalogAsync(string url, string token, CancellationToken ct = default)
    {
        var correspondents = await ListAsync(url, token, Correspondents, ct).ConfigureAwait(false);
        var documentTypes = await ListAsync(url, token, DocumentTypes, ct).ConfigureAwait(false);
        var tags = await ListAsync(url, token, Tags, ct).ConfigureAwait(false);
        return new PaperlessCatalog(Names(correspondents), Names(documentTypes), Names(tags));

        static IReadOnlyList<string> Names(Dictionary<string, int> items) =>
            items.Keys.OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task UploadAsync(string url, string token, PaperlessUpload upload, CancellationToken ct = default)
    {
        int? correspondentId = string.IsNullOrWhiteSpace(upload.Correspondent)
            ? null
            : await ResolveAsync(url, token, Correspondents, upload.Correspondent, ct).ConfigureAwait(false);
        int? documentTypeId = string.IsNullOrWhiteSpace(upload.DocumentType)
            ? null
            : await ResolveAsync(url, token, DocumentTypes, upload.DocumentType, ct).ConfigureAwait(false);

        var tagIds = new List<int>();
        var tagNames = upload.Tags.Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        if (tagNames.Count > 0)
        {
            var existing = await ListAsync(url, token, Tags, ct).ConfigureAwait(false);
            foreach (var name in tagNames)
            {
                tagIds.Add(existing.TryGetValue(name.Trim(), out var id)
                    ? id
                    : await CreateAsync(url, token, Tags, name.Trim(), ct).ConfigureAwait(false));
            }
        }

        await using var file = File.OpenRead(upload.FilePath);
        using var form = new MultipartFormDataContent();
        var fileContent = new StreamContent(file);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue(MimeTypeFor(upload.FileName));
        form.Add(fileContent, "document", upload.FileName);

        if (!string.IsNullOrWhiteSpace(upload.Title))
        {
            form.Add(new StringContent(upload.Title.Trim()), "title");
        }

        if (upload.Created is { } created)
        {
            form.Add(new StringContent(created.ToString("yyyy-MM-dd")), "created");
        }

        if (correspondentId is { } c)
        {
            form.Add(new StringContent(c.ToString()), "correspondent");
        }

        if (documentTypeId is { } d)
        {
            form.Add(new StringContent(d.ToString()), "document_type");
        }

        foreach (var tagId in tagIds.Distinct())
        {
            form.Add(new StringContent(tagId.ToString()), "tags");
        }

        using var request = CreateRequest(HttpMethod.Post, url, token, "documents/post_document/");
        request.Content = form;
        using var response = await SendAsync(request, url, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, "upload the document", ct).ConfigureAwait(false);
    }

    private async Task<int> ResolveAsync(string url, string token, string resource, string name, CancellationToken ct)
    {
        var existing = await ListAsync(url, token, resource, ct).ConfigureAwait(false);
        return existing.TryGetValue(name.Trim(), out var id)
            ? id
            : await CreateAsync(url, token, resource, name.Trim(), ct).ConfigureAwait(false);
    }

    private async Task<Dictionary<string, int>> ListAsync(string url, string token, string resource, CancellationToken ct)
    {
        var items = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        string? next = $"{resource}/?page_size=250";
        var absolute = false;

        // Bounded so a misbehaving server can't keep us paging forever.
        for (var page = 0; next is not null && page < 200; page++)
        {
            using var request = absolute
                ? CreateAbsoluteRequest(HttpMethod.Get, next, token)
                : CreateRequest(HttpMethod.Get, url, token, next);
            using var response = await SendAsync(request, url, ct).ConfigureAwait(false);
            await EnsureSuccessAsync(response, $"read {resource.Replace('_', ' ')}", ct).ConfigureAwait(false);

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (doc.RootElement.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in results.EnumerateArray())
                {
                    if (item.TryGetProperty("name", out var nameEl) && nameEl.GetString() is { Length: > 0 } itemName &&
                        item.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var itemId))
                    {
                        items.TryAdd(itemName, itemId);
                    }
                }
            }

            next = doc.RootElement.TryGetProperty("next", out var nextEl) && nextEl.ValueKind == JsonValueKind.String
                ? KeepOnConfiguredServer(nextEl.GetString(), url)
                : null;
            absolute = true;
        }

        return items;
    }

    private async Task<int> CreateAsync(string url, string token, string resource, string name, CancellationToken ct)
    {
        using var request = CreateRequest(HttpMethod.Post, url, token, $"{resource}/");
        request.Content = new StringContent(
            JsonSerializer.Serialize(new Dictionary<string, string> { ["name"] = name }), Encoding.UTF8, "application/json");
        using var response = await SendAsync(request, url, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, $"create \"{name}\"", ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        return doc.RootElement.GetProperty("id").GetInt32();
    }


    private static string? KeepOnConfiguredServer(string? next, string url)
    {
        if (string.IsNullOrEmpty(next) || !Uri.TryCreate(next, UriKind.Absolute, out var nextUri))
        {
            return null;
        }

        var marker = nextUri.PathAndQuery.IndexOf("/api/", StringComparison.Ordinal);
        return marker < 0 ? null : NormalizeBaseUrl(url) + nextUri.PathAndQuery[marker..];
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string url, string token, string path) =>
        CreateAbsoluteRequest(method, $"{NormalizeBaseUrl(url)}/api/{path}", token);

    private static HttpRequestMessage CreateAbsoluteRequest(HttpMethod method, string absoluteUrl, string token)
    {
        if (!Uri.TryCreate(absoluteUrl, UriKind.Absolute, out var uri))
        {
            throw new PaperlessException("The Paperless-ngx address isn't valid. Check it in Settings.");
        }

        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Token", token.Trim());
        request.Headers.Accept.ParseAdd("application/json");
        return request;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, string url, CancellationToken ct)
    {
        // Lookups should fail fast when the server is unreachable; only the upload itself may take a while.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(request.Content is MultipartFormDataContent ? UploadTimeout : RequestTimeout);
        try
        {
            return await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new PaperlessException(
                $"Couldn't reach {NormalizeBaseUrl(url)}. Check the address and that the server is running.", ex);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new PaperlessException($"{NormalizeBaseUrl(url)} took too long to respond.", ex);
        }
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, string action, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var detail = await ReadErrorDetailAsync(response, ct).ConfigureAwait(false);
        var message = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized =>
                "Paperless-ngx rejected the API token. Copy a fresh one from your Paperless profile.",
            HttpStatusCode.Forbidden =>
                $"This API token isn't allowed to {action}. Check the user's permissions in Paperless-ngx.",
            HttpStatusCode.NotFound =>
                "No Paperless-ngx API was found at this address. Check the server address.",
            _ => $"Paperless-ngx couldn't {action} (HTTP {(int)response.StatusCode}).",
        };

        throw new PaperlessException(detail is null ? message : $"{message} {detail}");
    }

    private static async Task<string?> ReadErrorDetailAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound)
        {
            return null;
        }

        try
        {
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            var parts = new List<string>();
            Collect(doc.RootElement, parts);
            var text = string.Join(" ", parts.Where(p => p.Length > 0));
            return text.Length == 0 ? null : text.Length > 300 ? text[..300] + "…" : text;
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or IOException)
        {
            return null;
        }

        static void Collect(JsonElement element, List<string> parts)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.String:
                    parts.Add(element.GetString() ?? "");
                    break;
                case JsonValueKind.Array:
                    foreach (var item in element.EnumerateArray())
                    {
                        Collect(item, parts);
                    }

                    break;
                case JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject())
                    {
                        Collect(property.Value, parts);
                    }

                    break;
            }
        }
    }

    private static string MimeTypeFor(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".tif" or ".tiff" => "image/tiff",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".txt" => "text/plain",
        _ => "application/octet-stream",
    };
}
