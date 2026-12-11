using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace PaperlessScanner.Core.Ai;

/// <summary>
/// Talks to OpenAI's chat completions API, or anything that mimics it (Ollama, LM Studio, vLLM, ...).
/// </summary>
public sealed class OpenAiCompatibleAnalyzer(HttpClient http, string baseUrl, string? apiKey, string model, string providerName)
    : IDocumentAnalyzer
{
    private readonly string _baseUrl = NormalizeBaseUrl(baseUrl);

    /// <summary>Accepts a base URL with or without a trailing slash or a pasted "/chat/completions".</summary>
    public static string NormalizeBaseUrl(string url)
    {
        var trimmed = url.Trim().TrimEnd('/');
        const string suffix = "/chat/completions";
        return trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? trimmed[..^suffix.Length] : trimmed;
    }

    public async Task<DocumentSuggestion> AnalyzeAsync(byte[] image, string mimeType, AnalysisHints hints, CancellationToken ct = default)
    {
        // Deliberately no max_tokens / temperature / response_format: newer OpenAI models reject
        // some of them and self-hosted servers reject others. The prompt asks for JSON and the
        // parser is lenient.
        var body = new
        {
            model,
            messages = new object[]
            {
                new { role = "system", content = AnalysisPrompt.System },
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new { type = "text", text = AnalysisPrompt.Build(hints) },
                        new
                        {
                            type = "image_url",
                            image_url = new { url = $"data:{mimeType};base64,{Convert.ToBase64String(image)}" },
                        },
                    },
                },
            },
        };

        using var request = CreateRequest(HttpMethod.Post, "chat/completions");
        request.Content = JsonContent.Create(body);
        using var response = await SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);

        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var content = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content");
            return SuggestionParser.Parse(content.ValueKind == JsonValueKind.String ? content.GetString() : null);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or IndexOutOfRangeException or InvalidOperationException)
        {
            throw new AiException($"{providerName} sent a reply this app couldn't read.", ex);
        }
    }

    public async Task TestAsync(CancellationToken ct = default)
    {
        using var request = CreateRequest(HttpMethod.Get, "models");
        using var response = await SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);

        // If the server lists its models, catch a mistyped model name now rather than after the first scan.
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                var ids = data.EnumerateArray()
                    .Select(m => m.TryGetProperty("id", out var id) ? id.GetString() : null)
                    .OfType<string>()
                    .ToList();
                var known = ids.Any(id =>
                    id.Equals(model, StringComparison.OrdinalIgnoreCase) ||
                    id.StartsWith(model + ":", StringComparison.OrdinalIgnoreCase));
                if (ids.Count > 0 && !known)
                {
                    throw new AiException($"Connected, but the model \"{model}\" isn't available there.");
                }
            }
        }
        catch (JsonException)
        {
            // Not every compatible server implements /models faithfully; a 2xx is good enough.
        }
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        if (!Uri.TryCreate($"{_baseUrl}/{path}", UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new AiException("The endpoint URL isn't valid. It should look like http://localhost:11434/v1");
        }

        var request = new HttpRequestMessage(method, uri);
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        }

        return request;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            return await http.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new AiException($"Couldn't reach {request.RequestUri!.GetLeftPart(UriPartial.Authority)}.", ex);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new AiException($"{providerName} took too long to respond.", ex);
        }
    }

    private async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var detail = await AiErrors.ReadMessageAsync(response, ct).ConfigureAwait(false);
        var message = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => $"{providerName} rejected the API key.",
            HttpStatusCode.NotFound => $"{providerName} doesn't know the model \"{model}\", or the endpoint URL is wrong.",
            HttpStatusCode.TooManyRequests => $"{providerName} is rate-limiting this key or it is out of credit.",
            _ => $"{providerName} returned an error (HTTP {(int)response.StatusCode}).",
        };
        throw new AiException(detail is null ? message : $"{message} {detail}");
    }
}

internal static class AiErrors
{
    /// <summary>Pulls the human-readable message out of an OpenAI- or Google-style error body.</summary>
    public static async Task<string?> ReadMessageAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("error", out var error))
            {
                var message = error.ValueKind == JsonValueKind.String
                    ? error.GetString()
                    : error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var m) &&
                      m.ValueKind == JsonValueKind.String
                        ? m.GetString()
                        : null;
                if (!string.IsNullOrWhiteSpace(message))
                {
                    return message.Length > 240 ? message[..240] + "…" : message;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or IOException)
        {
        }

        return null;
    }
}
