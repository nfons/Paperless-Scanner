using System.Text;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;

namespace PaperlessScanner.Core.Ai;

/// <summary>Anthropic Claude via the official SDK (Messages API).</summary>
public sealed class ClaudeAnalyzer(HttpClient http, string apiKey, string model) : IDocumentAnalyzer
{
    // Room for the model's thinking as well as the short JSON reply.
    private const int MaxTokens = 16000;

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(2);

    private readonly AnthropicClient _client = new()
    {
        ApiKey = apiKey.Trim(),
        HttpClient = http,
        Timeout = RequestTimeout,
    };

    public async Task<DocumentSuggestion> AnalyzeAsync(byte[] image, string mimeType, AnalysisHints hints, CancellationToken ct = default)
    {
        var parameters = new MessageCreateParams
        {
            Model = model,
            MaxTokens = MaxTokens,
            System = AnalysisPrompt.System,
            Messages =
            [
                new UserMessageParam
                {
                    Content = new List<ContentBlockParam>
                    {
                        new ImageBlockParam
                        {
                            Source = new Base64ImageSource
                            {
                                Data = Convert.ToBase64String(image),
                                MediaType = ToMediaType(mimeType),
                            },
                        },
                        new TextBlockParam { Text = AnalysisPrompt.Build(hints) },
                    },
                },
            ],
        };

        var response = await RunAsync(() => _client.Messages.Create(parameters, ct), ct).ConfigureAwait(false);

        if (response.StopReason == StopReason.Refusal)
        {
            throw new AiException("Claude declined to read this document.");
        }

        var text = new StringBuilder();
        foreach (var block in response.Content)
        {
            if (block.TryPickText(out var t))
            {
                text.Append(t.Text);
            }
        }

        return SuggestionParser.Parse(text.ToString());
    }

    public Task TestAsync(CancellationToken ct = default) =>
        RunAsync(() => _client.Models.Retrieve(model, cancellationToken: ct), ct);

    private static MediaType ToMediaType(string mimeType) => mimeType.ToLowerInvariant() switch
    {
        "image/jpeg" or "image/jpg" => MediaType.ImageJpeg,
        "image/png" => MediaType.ImagePng,
        "image/gif" => MediaType.ImageGif,
        "image/webp" => MediaType.ImageWebP,
        _ => throw new AiException($"Claude can't read images of type {mimeType}."),
    };

    /// <summary>Runs an SDK call and turns its failures into messages that can be shown as-is.</summary>
    private async Task<T> RunAsync<T>(Func<Task<T>> call, CancellationToken ct)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (AnthropicUnauthorizedException ex)
        {
            throw new AiException("Claude rejected the API key.", ex);
        }
        catch (AnthropicForbiddenException ex)
        {
            throw new AiException("This API key isn't allowed to do that. Check its workspace in the Claude Console.", ex);
        }
        catch (AnthropicNotFoundException ex)
        {
            throw new AiException($"Claude doesn't know the model \"{model}\", or this key can't use it.", ex);
        }
        catch (AnthropicRateLimitException ex)
        {
            throw new AiException("Claude is rate-limiting this key or it has reached its spend limit.", ex);
        }
        catch (AnthropicContentTooLargeException ex)
        {
            throw new AiException("The scanned page is too large for Claude.", ex);
        }
        catch (Anthropic5xxException ex)
        {
            throw new AiException("Claude is having trouble right now. Try again in a moment.", ex);
        }
        catch (AnthropicApiException ex)
        {
            throw new AiException($"Claude returned an error (HTTP {(int)ex.StatusCode}). {Shorten(ex.Message)}", ex);
        }
        catch (AnthropicIOException ex)
        {
            throw new AiException("Couldn't reach Claude. Check your internet connection.", ex);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new AiException("Claude took too long to respond.", ex);
        }
        catch (AnthropicServiceException ex)
        {
            throw new AiException($"Claude sent a reply this app couldn't read. {Shorten(ex.Message)}", ex);
        }
    }

    private static string Shorten(string message) => message.Length > 240 ? message[..240] + "…" : message;
}
