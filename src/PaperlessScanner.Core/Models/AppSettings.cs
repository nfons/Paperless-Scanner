namespace PaperlessScanner.Core.Models;

public enum AiProvider
{
    None,
    Claude,
    OpenAi,
    Gemini,
    Custom,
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


/// Everything the app persists between runs
public sealed record AppSettings
{
    public const string DefaultClaudeModel = "claude-opus-5-5";
    public const string DefaultOpenAiModel = "gpt-4o-mini";
    public const string DefaultGeminiModel = "gemini-2.5-pro";

    // Paperless-ngx
    public string PaperlessUrl { get; init; } = "";
    public string PaperlessToken { get; init; } = "";

    // AI assistant
    public AiProvider AiProvider { get; init; } = AiProvider.None;
    public bool AutoSuggest { get; init; } = true;
    public string ClaudeApiKey { get; init; } = "";
    public string ClaudeModel { get; init; } = DefaultClaudeModel;
    public string OpenAiApiKey { get; init; } = "";
    public string OpenAiModel { get; init; } = DefaultOpenAiModel;
    public string GeminiApiKey { get; init; } = "";
    public string GeminiModel { get; init; } = DefaultGeminiModel;
    public string CustomEndpoint { get; init; } = "";
    public string CustomModel { get; init; } = "";
    public string CustomApiKey { get; init; } = "";

    // Scanning (remembered from the scan page)
    public string LastScannerId { get; init; } = "";
    public ScanSource Source { get; init; } = ScanSource.Auto;
    public int Dpi { get; init; } = 300;
    public ScanColorMode ColorMode { get; init; } = ScanColorMode.Color;
    public ScanPaperSize PaperSize { get; init; } = ScanPaperSize.Letter;

    // Appearance
    public AppTheme Theme { get; init; } = AppTheme.System;

    public bool IsPaperlessConfigured =>
        !string.IsNullOrWhiteSpace(PaperlessUrl) && !string.IsNullOrWhiteSpace(PaperlessToken);
}
