using PaperlessScanner.Core.Ai.Local;

namespace PaperlessScanner.Core.Ai;

/* Everything on this computer: the bundled Tesseract reads the page into text, then a small
   llama.cpp model is asked the same questions the cloud providers get (AnalysisPrompt) and its JSON
   reply is parsed the same way. The model file is fetched from Hugging Face the first time it is needed. */
public sealed class LocalLlmAnalyzer(LocalLlmEngine engine, LocalModelStore store, LocalModel model) : IDocumentAnalyzer
{
    // Enough for the JSON object plus a little slack if the model is wordy.
    private const int MaxReplyTokens = 400;

    // Downscaling helps cloud vision models stay under size limits; OCR wants every pixel it can get.
    public bool WantsFullImage => true;

    public LocalModel Model { get; } = model;

    // Reported while the model file is being downloaded, 0..1. Null when not interested.
    public IProgress<double>? DownloadProgress { get; set; }

    public async Task<DocumentSuggestion> AnalyzeAsync(byte[] image, string mimeType, AnalysisHints hints, CancellationToken ct = default)
    {
        var text = await TesseractOcr.RecognizeAsync(image, mimeType, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(text))
        {
            return DocumentSuggestion.Empty;
        }

        var modelPath = await store.EnsureAsync(Model, DownloadProgress, ct).ConfigureAwait(false);

        /* Same prompt as the cloud providers, plus one line small models need: without it they
           tend to copy the prompt's example title instead of reading the page. The grammar then
           guarantees the reply is the requested JSON object and nothing else. */
        var instruction = AnalysisPrompt.Build(hints) +
            "\nUse only names, words and numbers that appear in the document itself; the examples in these instructions are not from it.";
        var reply = await engine.ChatAsync(AnalysisPrompt.System, instruction, text, modelPath, MaxReplyTokens,
            SuggestionGrammar.Build(hints.Fields), ct).ConfigureAwait(false);

        return SuggestionGrounding.Apply(SuggestionParser.Parse(reply), text, hints);
    }

    /* Checks the bundled Tesseract loads, fetches the model if needed and loads it. Unlike the cloud
       providers this can take a while the first time, which is why it reports download progress. */
    public async Task TestAsync(CancellationToken ct = default)
    {
        TesseractOcr.EnsureAvailable();

        var modelPath = await store.EnsureAsync(Model, DownloadProgress, ct).ConfigureAwait(false);
        await engine.WarmUpAsync(modelPath, ct).ConfigureAwait(false);
    }
}
