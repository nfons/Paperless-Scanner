using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace PaperlessScanner.Core.Ai;

/// <summary>Google Gemini via the Generative Language REST API.</summary>
public sealed class GeminiAnalyzer(HttpClient http, string apiKey, string model) : IDocumentAnalyzer
{
    private const string BaseUrl = "https://generativelanguage.googleapis.com/v1beta";

    public async Task<DocumentSuggestion> AnalyzeAsync(byte[] image, string mimeType, AnalysisHints hints, CancellationToken ct = default)
    {
        var body = new
        {
            system_instruction = new { parts = new object[] { new { text = AnalysisPrompt.System } } },
            contents = new object[]
            {
                new
                {
                    role = "user",
                    parts = new object[]
                    {
                        new { text = AnalysisPrompt.Build(hints) },
                        new { inline_data = new { mime_type = mimeType, data = Convert.ToBase64String(image) } },
                    },
                },
            },
            generationConfig = new { responseMimeType = "application/json" },
        };

        using var request = CreateRequest(HttpMethod.Post, $"models/{Uri.EscapeDataString(model)}:generateContent");
        request.Content = JsonContent.Create(body);
        using var response = await SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);

        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var text = new StringBuilder();
            if (doc.RootElement.TryGetProperty("candidates", out var candidates) && candidates.GetArrayLength() > 0 &&
                candidates[0].TryGetProperty("content", out var content) &&
                content.TryGetProperty("parts", out var parts))
            {
                foreach (var part in parts.EnumerateArray())
                {
                    if (part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                    {
                        text.Append(t.GetString());
                    }
                }
            }

            return SuggestionParser.Parse(text.ToString());
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new AiException("Gemini sent a reply this app couldn't read.", ex);
        }
    }

    public async Task TestAsync(CancellationToken ct = default)
    {
        using var request = CreateRequest(HttpMethod.Get, $"models/{Uri.EscapeDataString(model)}");
        using var response = await SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, $"{BaseUrl}/{path}");
        // Header rather than ?key= so the key never ends up in logs or proxies that record URLs.
        request.Headers.Add("x-goog-api-key", apiKey.Trim());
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
            throw new AiException("Couldn't reach Google Gemini. Check your internet connection.", ex);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new AiException("Gemini took too long to respond.", ex);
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
            // Google answers 400 "API key not valid" rather than 401 for a bad key.
            HttpStatusCode.BadRequest when detail?.Contains("API key", StringComparison.OrdinalIgnoreCase) == true =>
                "Gemini rejected the API key.",
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "Gemini rejected the API key.",
            HttpStatusCode.NotFound => $"Gemini doesn't know the model \"{model}\".",
            HttpStatusCode.TooManyRequests => "Gemini is rate-limiting this key or it is out of quota.",
            _ => $"Gemini returned an error (HTTP {(int)response.StatusCode}).",
        };
        throw new AiException(detail is null || message.Contains("rejected") ? message : $"{message} {detail}");
    }
}
