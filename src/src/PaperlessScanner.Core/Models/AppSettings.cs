using System.Text.Json.Serialization;

namespace PaperlessScanner.Core.Models;

public enum AiProvider
{
    None,
    Claude,
    OpenAi,
    Gemini,
    Custom,
    // Tesseract OCR plus a small llama.cpp model, all on this computer.
    Local,
}

// Which document details the AI is allowed to fill in.
[Flags]
public enum SuggestionFields
{
    None = 0,
    Title = 1,
    Date = 2,
    Correspondent = 4,
    DocumentType = 8,
    Tags = 16,
    All = Title | Date | Correspondent | DocumentType | Tags,
}

public enum AppTheme
{
    System,
    Light,
    Dark,
}

public enum ScanSource
{
    Auto,
    Flatbed,
    Feeder,
    Duplex,
}

public enum ScanColorMode
{
    Color,
    Grayscale,
    BlackAndWhite,
}

public enum ScanPaperSize
{
    Letter,
    A4,
    Legal,
}


// Everything the app persists between runs
public sealed record AppSettings
{
    public const string DefaultClaudeModel = "claude-opus-5-5";
    public const string DefaultOpenAiModel = "gpt-4o-mini";
    public const string DefaultGeminiModel = "gemini-2.5-pro";
    public const string DefaultLocalModel = "medium"; // A key in LocalModels.Catalog.

    // Paperless-ngx
    public string PaperlessUrl { get; init; } = "";
    public string PaperlessToken { get; init; } = "";

    // AI assistant
    public AiProvider AiProvider { get; init; } = AiProvider.None;
    public bool AutoSuggest { get; init; } = true;
    public bool SuggestTitle { get; init; } = true;
    public bool SuggestDate { get; init; } = true;
    public bool SuggestCorrespondent { get; init; } = true;
    public bool SuggestDocumentType { get; init; } = true;
    public bool SuggestTags { get; init; } = true;
    public string ClaudeApiKey { get; init; } = "";
    public string ClaudeModel { get; init; } = DefaultClaudeModel;
    public string OpenAiApiKey { get; init; } = "";
    public string OpenAiModel { get; init; } = DefaultOpenAiModel;
    public string GeminiApiKey { get; init; } = "";
    public string GeminiModel { get; init; } = DefaultGeminiModel;
    public string CustomEndpoint { get; init; } = "";
    public string CustomModel { get; init; } = "";
    public string CustomApiKey { get; init; } = "";
    public string LocalModel { get; init; } = DefaultLocalModel;

    // Scanning (remembered from the scan page)
    public string LastScannerId { get; init; } = "";
    public ScanSource Source { get; init; } = ScanSource.Auto;
    public int Dpi { get; init; } = 300;
    public ScanColorMode ColorMode { get; init; } = ScanColorMode.Color;
    public ScanPaperSize PaperSize { get; init; } = ScanPaperSize.Letter;

    // Appearance
    public AppTheme Theme { get; init; } = AppTheme.System;

    [JsonIgnore]
    public SuggestionFields SuggestionFields =>
        (SuggestTitle ? SuggestionFields.Title : 0)
        | (SuggestDate ? SuggestionFields.Date : 0)
        | (SuggestCorrespondent ? SuggestionFields.Correspondent : 0)
        | (SuggestDocumentType ? SuggestionFields.DocumentType : 0)
        | (SuggestTags ? SuggestionFields.Tags : 0);

    public bool IsPaperlessConfigured =>
        !string.IsNullOrWhiteSpace(PaperlessUrl) && !string.IsNullOrWhiteSpace(PaperlessToken);
}
