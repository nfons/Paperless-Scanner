using System.Globalization;
using System.Text;
using System.Text.Json;
using PaperlessScanner.Core.Models;

namespace PaperlessScanner.Core.Ai;

// What the AI read off the first page. Any part may be missing.
public sealed record DocumentSuggestion(
    string? Title,
    DateOnly? Date,
    string? Correspondent,
    string? DocumentType,
    IReadOnlyList<string> Tags)
{
    public static DocumentSuggestion Empty { get; } = new(null, null, null, null, []);

    public bool IsEmpty => Title is null && Date is null && Correspondent is null && DocumentType is null && Tags.Count == 0;

    // Drops the details the user doesn't want the AI to fill in.
    public DocumentSuggestion Only(SuggestionFields fields) => new(
        fields.HasFlag(SuggestionFields.Title) ? Title : null,
        fields.HasFlag(SuggestionFields.Date) ? Date : null,
        fields.HasFlag(SuggestionFields.Correspondent) ? Correspondent : null,
        fields.HasFlag(SuggestionFields.DocumentType) ? DocumentType : null,
        fields.HasFlag(SuggestionFields.Tags) ? Tags : []);
}

/* Names that already exist in Paperless, so the AI reuses them instead of inventing
   near-duplicates, and which details to ask for. */
public sealed record AnalysisHints(
    IReadOnlyList<string> Correspondents,
    IReadOnlyList<string> DocumentTypes,
    IReadOnlyList<string> Tags,
    SuggestionFields Fields = SuggestionFields.All)
{
    public static AnalysisHints None { get; } = new([], [], []);
}

// An error whose message is safe to show to the user as-is.
public sealed class AiException(string message, Exception? inner = null) : Exception(message, inner);

public interface IDocumentAnalyzer
{
    Task<DocumentSuggestion> AnalyzeAsync(byte[] image, string mimeType, AnalysisHints hints, CancellationToken ct = default);

    // Checks the key, endpoint and model without spending tokens. Throws AiException on failure.
    Task TestAsync(CancellationToken ct = default);

    /* True when the analyzer should get the page at full resolution instead of a downscaled copy.
       Cloud vision models have size limits; local OCR reads small print better with every pixel. */
    bool WantsFullImage => false;
}

public interface IDocumentAnalyzerFactory
{
    // Returns null when no AI provider is configured.
    IDocumentAnalyzer? Create(AppSettings settings);
}

public sealed class DocumentAnalyzerFactory(HttpClient http, Local.LocalLlmEngine? localEngine = null, Local.LocalModelStore? localStore = null) : IDocumentAnalyzerFactory
{
    public const string OpenAiBaseUrl = "https://api.openai.com/v1";

    /* One engine for the app's lifetime: it keeps the model loaded between scans. Created lazily
       so tests and cloud-only setups never touch the native llama.cpp library. */
    private readonly Lazy<Local.LocalLlmEngine> _localEngine = new(() => localEngine ?? new Local.LocalLlmEngine());
    private readonly Local.LocalModelStore _localStore = localStore ?? new Local.LocalModelStore();

    public IDocumentAnalyzer? Create(AppSettings settings) => settings.AiProvider switch
    {
        AiProvider.Local =>
            new LocalLlmAnalyzer(_localEngine.Value, _localStore, Local.LocalModels.Resolve(settings.LocalModel)),
        AiProvider.Claude when settings.ClaudeApiKey.Trim().Length > 0 =>
            new ClaudeAnalyzer(http, settings.ClaudeApiKey,
                OrDefault(settings.ClaudeModel, AppSettings.DefaultClaudeModel)),
        AiProvider.OpenAi when settings.OpenAiApiKey.Trim().Length > 0 =>
            new OpenAiCompatibleAnalyzer(http, OpenAiBaseUrl, settings.OpenAiApiKey,
                OrDefault(settings.OpenAiModel, AppSettings.DefaultOpenAiModel), "OpenAI"),
        AiProvider.Gemini when settings.GeminiApiKey.Trim().Length > 0 =>
            new GeminiAnalyzer(http, settings.GeminiApiKey,
                OrDefault(settings.GeminiModel, AppSettings.DefaultGeminiModel)),
        AiProvider.Custom when settings.CustomEndpoint.Trim().Length > 0 && settings.CustomModel.Trim().Length > 0 =>
            new OpenAiCompatibleAnalyzer(http, settings.CustomEndpoint, settings.CustomApiKey,
                settings.CustomModel.Trim(), "The custom endpoint"),
        _ => null,
    };

    private static string OrDefault(string value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}

public static class AnalysisPrompt
{
    private const int MaxNamesPerList = 150;

    public const string System =
        "You file scanned paper documents into a document archive. You are shown the first page of a document. " +
        "Reply with a single JSON object and nothing else.";

    public static string Build(AnalysisHints hints)
    {
        var sb = new StringBuilder();
        var fields = hints.Fields;
        bool Wants(SuggestionFields field) => fields.HasFlag(field);

        sb.AppendLine("Read this document and describe it as JSON with exactly these keys:");
        if (Wants(SuggestionFields.Title))
        {
            sb.AppendLine("- \"title\": a short, human-readable title of at most 60 characters, such as \"Electricity bill March 2026\". No file extension.");
        }

        if (Wants(SuggestionFields.Date))
        {
            sb.AppendLine("- \"date\": the date printed on the document as YYYY-MM-DD, or null if none is visible.");
        }

        if (Wants(SuggestionFields.Correspondent))
        {
            sb.AppendLine("- \"correspondent\": the person or organisation that issued the document, or null.");
        }

        if (Wants(SuggestionFields.DocumentType))
        {
            sb.AppendLine("- \"document_type\": the kind of document (for example Invoice, Letter, Receipt, Contract), or null.");
        }

        if (Wants(SuggestionFields.Tags))
        {
            sb.AppendLine("- \"tags\": up to 3 short topical tags as an array of strings; an empty array if unsure.");
        }

        if (Wants(SuggestionFields.Correspondent))
        {
            AppendList(sb, "correspondents", hints.Correspondents);
        }

        if (Wants(SuggestionFields.DocumentType))
        {
            AppendList(sb, "document types", hints.DocumentTypes);
        }

        if (Wants(SuggestionFields.Tags))
        {
            AppendList(sb, "tags", hints.Tags);
        }

        sb.Append("Return only the JSON object.");
        return sb.ToString();
    }

    private static void AppendList(StringBuilder sb, string label, IReadOnlyList<string> names)
    {
        if (names.Count == 0)
        {
            return;
        }

        sb.Append("Existing ").Append(label).Append(" (reuse one of these, spelled exactly, when it fits): ");
        sb.AppendLine(JsonSerializer.Serialize(names.Take(MaxNamesPerList)));
    }
}

public static class SuggestionParser
{
    private const int MaxTitleLength = 120;

    private static readonly string[] DateFormats = ["yyyy-MM-dd", "yyyy/MM/dd", "yyyy-M-d", "yyyyMMdd"];

    /* Parses a model reply, ignoring code fences and text around the JSON.
       A reply with no JSON is used as the title (small local models do this). */
    public static DocumentSuggestion Parse(string? reply)
    {
        if (string.IsNullOrWhiteSpace(reply))
        {
            return DocumentSuggestion.Empty;
        }

        var start = reply.IndexOf('{');
        var end = reply.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            try
            {
                using var doc = JsonDocument.Parse(reply[start..(end + 1)]);
                var root = doc.RootElement;
                return new DocumentSuggestion(
                    CleanTitle(GetString(root, "title")),
                    ParseDate(GetString(root, "date")),
                    CleanName(GetString(root, "correspondent")),
                    CleanName(GetString(root, "document_type") ?? GetString(root, "documentType")),
                    GetStrings(root, "tags"));
            }
            catch (JsonException)
            {
                return DocumentSuggestion.Empty;
            }
        }

        var firstLine = reply.Trim().Split('\n')[0];
        return DocumentSuggestion.Empty with { Title = CleanTitle(firstLine.Replace('_', ' ')) };
    }

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static IReadOnlyList<string> GetStrings(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return el.EnumerateArray()
            .Where(i => i.ValueKind == JsonValueKind.String)
            .Select(i => CleanName(i.GetString()))
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(5)
            .ToList();
    }

    private static string? CleanTitle(string? value)
    {
        var cleaned = CleanName(value);
        if (cleaned is null)
        {
            return null;
        }

        return cleaned.Length <= MaxTitleLength ? cleaned : cleaned[..MaxTitleLength].TrimEnd();
    }

    private static string? CleanName(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var cleaned = new string(value.Where(c => !char.IsControl(c)).ToArray()).Trim().Trim('"', '\'', '`').Trim();
        return cleaned.Length == 0 || cleaned.Equals("null", StringComparison.OrdinalIgnoreCase) ||
               cleaned.Equals("none", StringComparison.OrdinalIgnoreCase) || cleaned.Equals("unknown", StringComparison.OrdinalIgnoreCase)
            ? null
            : cleaned;
    }

    private static DateOnly? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        if (text.Length > 10 && text[10] == 'T')
        {
            text = text[..10];
        }

        if (!DateOnly.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return null;
        }

        // Guard against hallucinated or mis-OCR'd years.
        return date.Year is >= 1900 and <= 2100 ? date : null;
    }
}
