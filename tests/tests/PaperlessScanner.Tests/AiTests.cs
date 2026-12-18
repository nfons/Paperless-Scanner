using System.Net;
using System.Text.Json;
using PaperlessScanner.Core.Ai;
using PaperlessScanner.Core.Ai.Local;
using PaperlessScanner.Core.Models;

namespace PaperlessScanner.Tests;

public class LocalLlmTests
{
    [Fact]
    public void Chat_prompt_uses_the_app_prompt_in_chatml_layout()
    {
        var hints = new AnalysisHints(["Northwind Energy"], [], [], SuggestionFields.Title | SuggestionFields.Correspondent);
        var prompt = LocalLlmEngine.BuildChatMlPrompt(AnalysisPrompt.System, AnalysisPrompt.Build(hints), "INVOICE 2026");

        Assert.StartsWith("<|im_start|>system\n" + AnalysisPrompt.System + "<|im_end|>\n<|im_start|>user\n", prompt);
        Assert.Contains("\"title\"", prompt);
        Assert.Contains("\"correspondent\"", prompt);
        Assert.DoesNotContain("\"date\"", prompt); // Only the requested fields are asked for.
        Assert.Contains("Northwind Energy", prompt);
        Assert.Contains("---\nINVOICE 2026\n---<|im_end|>\n", prompt);
        Assert.EndsWith("<|im_start|>assistant\n", prompt);
    }

    [Fact]
    public void Grammar_only_allows_the_requested_keys()
    {
        var gbnf = SuggestionGrammar.Build(SuggestionFields.Title | SuggestionFields.Tags);

        var root = gbnf.Split('\n')[0];
        Assert.Equal("root ::= \"{\" ws title \",\" ws tags ws \"}\"", root);
        Assert.Contains("iso-date ::=", gbnf);
        Assert.Contains("char{1,90}", gbnf); // a little over the prompt's 60 so titles end on a word; trimmed afterwards
        Assert.Contains("{0,2}", gbnf);      // at most three tags

        Assert.Equal("root ::= \"{\" ws \"}\"", SuggestionGrammar.Build(SuggestionFields.None).Split('\n')[0]);
    }

    [Fact]
    public void Grounding_drops_values_the_document_does_not_contain()
    {
        const string page = "COMMERCIAL   INVOICE / RECEIPT\nNorthwind Optical Supply Ltd.\nBill To Apex Imaging Labs\nInvoice No. INV-2026-0849 Total due $178.61";
        var hints = new AnalysisHints(["Acme Utilities"], [], ["billing"]);
        var fromModel = new DocumentSuggestion(
            "Electricity bill March 2026", new DateOnly(2026, 12, 15), "Northwind Optical Supply Ltd.", "Invoice",
            ["Electricity bill", "billing", "optical"]);

        var grounded = SuggestionGrounding.Apply(fromModel, page, hints);

        // The prompt's example title is rejected ("bill" alone isn't a majority) and the heading stands in.
        Assert.Equal("COMMERCIAL INVOICE / RECEIPT", grounded.Title);
        Assert.Equal("Northwind Optical Supply Ltd.", grounded.Correspondent); // on the page
        Assert.Equal(["billing", "optical"], grounded.Tags);               // one from Paperless, one from the page
        Assert.Equal(new DateOnly(2026, 12, 15), grounded.Date);           // dates are left alone
        Assert.Equal("Invoice", grounded.DocumentType);

        var fromHints = SuggestionGrounding.Apply(fromModel with { Correspondent = "Acme Utilities", Title = "Invoice INV-2026-0849" }, page, hints);
        Assert.Equal("Acme Utilities", fromHints.Correspondent);          // known to Paperless, even if not on the page
        Assert.Equal("Invoice INV-2026-0849", fromHints.Title);

        Assert.Null(SuggestionGrounding.FirstLine("123\n---\n  "));

        // A title is only produced when one was asked for.
        var noTitle = SuggestionGrounding.Apply(fromModel with { Title = null }, page,
            hints with { Fields = SuggestionFields.Date | SuggestionFields.Tags });
        Assert.Null(noTitle.Title);

        // Long titles are cut at a word boundary, never mid-word.
        Assert.Equal("Northwind Optical Supply Ltd. Invoice for Optical Scanner",
            SuggestionGrounding.Shorten("Northwind Optical Supply Ltd. Invoice for Optical Scanner, Cleaning Kits", 60));
        Assert.Equal(60, SuggestionGrounding.Shorten(new string('A', 80), 60).Length);
    }

    [Theory]
    [InlineData("small", "small")]
    [InlineData("MEDIUM", "medium")]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("gigantic", null)]
    public void Model_keys_resolve_case_insensitively_and_fall_back_to_the_default(string? key, string? expected)
    {
        Assert.Equal(expected ?? AppSettings.DefaultLocalModel, LocalModels.Resolve(key).Key);
        Assert.Equal(AppSettings.DefaultLocalModel, LocalModels.Default.Key);
    }

    [Fact]
    public void Model_store_reports_missing_files_and_rejects_non_gguf_files()
    {
        var dir = Path.Combine(Path.GetTempPath(), "paperless-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LocalModelStore(dir);
            var model = LocalModels.Default;
            Assert.False(store.IsDownloaded(model));

            Directory.CreateDirectory(dir);
            File.WriteAllText(store.PathFor(model), "not a model");
            Assert.False(store.IsDownloaded(model));

            File.WriteAllBytes(store.PathFor(model), "GGUF\0\0\0\0"u8.ToArray());
            Assert.True(store.IsDownloaded(model));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Unsupported_image_types_are_refused_before_tesseract_runs()
    {
        var ex = await Assert.ThrowsAsync<AiException>(() => TesseractOcr.RecognizeAsync([1, 2, 3], "image/tiff"));

        Assert.Contains("image/tiff", ex.Message);
    }

    [Fact]
    public void Bundled_tesseract_ships_with_the_build()
    {
        Assert.True(Directory.Exists(TesseractOcr.NativeDirectory), $"No native folder at {TesseractOcr.NativeDirectory}");
        Assert.True(File.Exists(Path.Combine(TesseractOcr.TessdataDirectory, "eng.traineddata")));
        Assert.True(TesseractOcr.IsAvailable(), TesseractOcr.Describe());
        Assert.StartsWith("Tesseract OCR 5.", TesseractOcr.Describe());
        // The copy next to the app must win over anything installed system-wide.
        Assert.Contains("(bundled)", TesseractOcr.Describe());
    }

    [Fact]
    public async Task Bundled_tesseract_reads_printed_text()
    {
        // Draw a few lines of text the way a clean 300 dpi scan would look.
        using var bitmap = new SkiaSharp.SKBitmap(1400, 500);
        using (var canvas = new SkiaSharp.SKCanvas(bitmap))
        using (var font = new SkiaSharp.SKFont(SkiaSharp.SKTypeface.Default, 48))
        using (var paint = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.Black, IsAntialias = true })
        {
            canvas.Clear(SkiaSharp.SKColors.White);
            canvas.DrawText("INVOICE 2026-0849", 60, 120, SkiaSharp.SKTextAlign.Left, font, paint);
            canvas.DrawText("Northwind Energy", 60, 220, SkiaSharp.SKTextAlign.Left, font, paint);
            canvas.DrawText("Total due 178.61", 60, 320, SkiaSharp.SKTextAlign.Left, font, paint);
        }

        using var png = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        var text = await TesseractOcr.RecognizeAsync(png.ToArray(), "image/png");

        Assert.Contains("INVOICE", text);
        Assert.Contains("Northwind", text);
        Assert.Contains("178.61", text);
    }

    [Fact]
    public void Local_analyzer_wants_the_full_resolution_page()
    {
        var analyzer = new DocumentAnalyzerFactory(new HttpClient()).Create(new AppSettings { AiProvider = AiProvider.Local })!;

        Assert.IsType<LocalLlmAnalyzer>(analyzer);
        Assert.True(analyzer.WantsFullImage);
        Assert.False(((IDocumentAnalyzer)new FakeAnalyzer()).WantsFullImage);
    }
}

public class SuggestionParserTests
{
    [Fact]
    public void Parses_a_plain_json_reply()
    {
        var suggestion = SuggestionParser.Parse(
            """{"title":"Electricity bill March 2026","date":"2026-03-14","correspondent":"Northwind Energy","document_type":"Invoice","tags":["utilities","home"]}""");

        Assert.Equal("Electricity bill March 2026", suggestion.Title);
        Assert.Equal(new DateOnly(2026, 3, 14), suggestion.Date);
        Assert.Equal("Northwind Energy", suggestion.Correspondent);
        Assert.Equal("Invoice", suggestion.DocumentType);
        Assert.Equal(["utilities", "home"], suggestion.Tags);
    }

    [Fact]
    public void Tolerates_code_fences_and_chatter_around_the_json()
    {
        var suggestion = SuggestionParser.Parse(
            "Sure! Here is the result:\n```json\n{\"title\": \"Lease agreement\", \"date\": null, \"tags\": []}\n```\nLet me know if you need more.");

        Assert.Equal("Lease agreement", suggestion.Title);
        Assert.Null(suggestion.Date);
        Assert.Empty(suggestion.Tags);
    }

    [Fact]
    public void Treats_a_bare_filename_reply_as_the_title()
    {
        // What the old prompt produced, and what small local models still tend to answer.
        var suggestion = SuggestionParser.Parse("\"Water_Bill_2026\"\n");

        Assert.Equal("Water Bill 2026", suggestion.Title);
    }

    [Theory]
    [InlineData("""{"title":"x","date":"14 March 2026"}""")]
    [InlineData("""{"title":"x","date":"0001-01-01"}""")]
    [InlineData("""{"title":"x","date":42}""")]
    public void Ignores_dates_it_cannot_trust(string reply) => Assert.Null(SuggestionParser.Parse(reply).Date);

    [Fact]
    public void Drops_placeholder_values_and_duplicate_tags()
    {
        var suggestion = SuggestionParser.Parse(
            """{"title":"  ","correspondent":"null","document_type":"Unknown","tags":["Tax","tax","", 5]}""");

        Assert.Null(suggestion.Title);
        Assert.Null(suggestion.Correspondent);
        Assert.Null(suggestion.DocumentType);
        Assert.Equal(["Tax"], suggestion.Tags);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{ broken json }")]
    public void Unusable_replies_give_an_empty_suggestion(string? reply) =>
        Assert.True(SuggestionParser.Parse(reply).IsEmpty);

    [Fact]
    public void Prompt_offers_existing_paperless_names_for_reuse()
    {
        var prompt = AnalysisPrompt.Build(new AnalysisHints(["Northwind Energy"], ["Invoice"], ["utilities"]));

        Assert.Contains("Existing correspondents", prompt);
        Assert.Contains("\"Northwind Energy\"", prompt);
        Assert.Contains("\"utilities\"", prompt);
        Assert.DoesNotContain("Existing", AnalysisPrompt.Build(AnalysisHints.None));
    }

    [Fact]
    public void Prompt_only_asks_for_the_details_that_are_turned_on()
    {
        var prompt = AnalysisPrompt.Build(new AnalysisHints(
            ["Northwind Energy"], ["Invoice"], ["utilities"], SuggestionFields.Title | SuggestionFields.Tags));

        Assert.Contains("\"title\"", prompt);
        Assert.Contains("\"tags\"", prompt);
        Assert.Contains("\"utilities\"", prompt);
        Assert.DoesNotContain("\"date\"", prompt);
        Assert.DoesNotContain("\"correspondent\"", prompt);
        Assert.DoesNotContain("\"document_type\"", prompt);
        Assert.DoesNotContain("Northwind Energy", prompt);
        Assert.DoesNotContain("Existing document types", prompt);
    }
}

public class AnalyzerTests
{
    private static readonly byte[] Image = [1, 2, 3];

    private const string ChatReply =
        """{"choices":[{"message":{"role":"assistant","content":"{\"title\":\"Car insurance renewal\",\"date\":\"2026-05-02\"}"}}]}""";

    [Fact]
    public async Task OpenAi_sends_the_image_to_chat_completions_and_parses_the_reply()
    {
        var handler = new StubHandler((_, _) => StubHandler.Json(ChatReply));
        var analyzer = new DocumentAnalyzerFactory(new HttpClient(handler)).Create(
            new AppSettings { AiProvider = AiProvider.OpenAi, OpenAiApiKey = "sk-test" })!;

        var suggestion = await analyzer.AnalyzeAsync(Image, "image/jpeg", AnalysisHints.None);

        Assert.Equal("Car insurance renewal", suggestion.Title);
        Assert.Equal(new DateOnly(2026, 5, 2), suggestion.Date);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://api.openai.com/v1/chat/completions", request.Uri.ToString());
        Assert.Equal("Bearer sk-test", request.Request.Headers.Authorization!.ToString());
        using var body = JsonDocument.Parse(request.Body);
        Assert.Equal("gpt-4o-mini", body.RootElement.GetProperty("model").GetString());
        var imageUrl = body.RootElement.GetProperty("messages")[1].GetProperty("content")[1]
            .GetProperty("image_url").GetProperty("url").GetString();
        Assert.Equal("data:image/jpeg;base64,AQID", imageUrl);
    }

    [Fact]
    public async Task Custom_endpoint_is_used_as_given_and_needs_no_key()
    {
        var handler = new StubHandler((_, _) => StubHandler.Json(ChatReply));
        var analyzer = new DocumentAnalyzerFactory(new HttpClient(handler)).Create(new AppSettings
        {
            AiProvider = AiProvider.Custom,
            CustomEndpoint = "http://localhost:11434/v1/",
            CustomModel = "llava",
        })!;

        await analyzer.AnalyzeAsync(Image, "image/jpeg", AnalysisHints.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("http://localhost:11434/v1/chat/completions", request.Uri.ToString());
        Assert.Null(request.Request.Headers.Authorization);
        Assert.Contains("\"model\":\"llava\"", request.Body);
    }

    [Fact]
    public async Task Gemini_sends_the_key_in_a_header_and_parses_the_reply()
    {
        var handler = new StubHandler((_, _) => StubHandler.Json(
            """{"candidates":[{"content":{"parts":[{"text":"{\"title\":\"Dentist receipt\","},{"text":"\"tags\":[\"health\"]}"}]}}]}"""));
        var analyzer = new DocumentAnalyzerFactory(new HttpClient(handler)).Create(
            new AppSettings { AiProvider = AiProvider.Gemini, GeminiApiKey = "gem-key" })!;

        var suggestion = await analyzer.AnalyzeAsync(Image, "image/jpeg", AnalysisHints.None);

        Assert.Equal("Dentist receipt", suggestion.Title);
        Assert.Equal(["health"], suggestion.Tags);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-pro:generateContent", request.Uri.ToString());
        Assert.Equal("gem-key", request.Request.Headers.GetValues("x-goog-api-key").Single());
        Assert.DoesNotContain("gem-key", request.Uri.ToString());
        Assert.Contains("\"data\":\"AQID\"", request.Body);
    }

    private const string ClaudeReply =
        """
        {"id":"msg_01","type":"message","role":"assistant","model":"claude-opus-5-5",
         "content":[{"type":"thinking","thinking":"","signature":"sig"},
                    {"type":"text","text":"{\"title\":\"Water bill\",\"date\":\"2026-03-01\",\"tags\":[\"utilities\"]}"}],
         "stop_reason":"end_turn","stop_sequence":null,
         "usage":{"input_tokens":10,"output_tokens":20}}
        """;

    private static IDocumentAnalyzer Claude(StubHandler handler, string model = "") =>
        new DocumentAnalyzerFactory(new HttpClient(handler)).Create(
            new AppSettings { AiProvider = AiProvider.Claude, ClaudeApiKey = "sk-ant-test", ClaudeModel = model })!;

    [Fact]
    public async Task Claude_sends_the_image_to_the_messages_api_and_parses_the_reply()
    {
        var handler = new StubHandler((_, _) => StubHandler.Json(ClaudeReply));

        var suggestion = await Claude(handler).AnalyzeAsync(Image, "image/jpeg", AnalysisHints.None);

        Assert.Equal("Water bill", suggestion.Title);
        Assert.Equal(new DateOnly(2026, 3, 1), suggestion.Date);
        Assert.Equal(["utilities"], suggestion.Tags);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://api.anthropic.com/v1/messages", request.Uri.GetLeftPart(UriPartial.Path));
        Assert.Equal("Bearer sk-ant-test", request.Request.Headers.Authorization!.ToString());
        using var body = JsonDocument.Parse(request.Body);
        Assert.Equal("claude-opus-5-5", body.RootElement.GetProperty("model").GetString());
        var source = body.RootElement.GetProperty("messages")[0].GetProperty("content")[0].GetProperty("source");
        Assert.Equal("image/jpeg", source.GetProperty("media_type").GetString());
        Assert.Equal("AQID", source.GetProperty("data").GetString());
    }

    [Fact]
    public async Task Claude_errors_become_readable_messages()
    {
        var unauthorized = new StubHandler((_, _) => StubHandler.Json(
            """{"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key"}}""", HttpStatusCode.Unauthorized));
        var ex = await Assert.ThrowsAsync<AiException>(() => Claude(unauthorized).AnalyzeAsync(Image, "image/jpeg", AnalysisHints.None));
        Assert.Equal("Claude rejected the API key.", ex.Message);

        var refused = new StubHandler((_, _) => StubHandler.Json(
            ClaudeReply.Replace("\"end_turn\"", "\"refusal\"")));
        ex = await Assert.ThrowsAsync<AiException>(() => Claude(refused).AnalyzeAsync(Image, "image/jpeg", AnalysisHints.None));
        Assert.Equal("Claude declined to read this document.", ex.Message);
    }

    [Fact]
    public async Task Claude_test_looks_the_model_up_without_sending_a_message()
    {
        var found = new StubHandler((_, _) => StubHandler.Json(
            """{"id":"claude-haiku-5-5","type":"model","display_name":"Claude Haiku 5.5","created_at":"2026-01-01T00:00:00Z"}"""));
        await Claude(found, "claude-haiku-5-5").TestAsync();
        var request = Assert.Single(found.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://api.anthropic.com/v1/models/claude-haiku-5-5", request.Uri.GetLeftPart(UriPartial.Path));

        var missing = new StubHandler((_, _) => StubHandler.Json(
            """{"type":"error","error":{"type":"not_found_error","message":"model: claude-typo"}}""", HttpStatusCode.NotFound));
        var ex = await Assert.ThrowsAsync<AiException>(() => Claude(missing, "claude-typo").TestAsync());
        Assert.Contains("doesn't know the model \"claude-typo\"", ex.Message);
    }

    [Fact]
    public void Claude_is_only_created_when_it_has_a_key()
    {
        var factory = new DocumentAnalyzerFactory(new HttpClient());
        Assert.Null(factory.Create(new AppSettings { AiProvider = AiProvider.Claude, OpenAiApiKey = "sk" }));
        Assert.IsType<ClaudeAnalyzer>(factory.Create(new AppSettings { AiProvider = AiProvider.Claude, ClaudeApiKey = "sk-ant" }));
    }

    [Fact]
    public async Task A_rejected_key_becomes_a_readable_error()
    {
        var handler = new StubHandler((_, _) => StubHandler.Json(
            """{"error":{"message":"Incorrect API key provided."}}""", HttpStatusCode.Unauthorized));
        var analyzer = new OpenAiCompatibleAnalyzer(new HttpClient(handler), DocumentAnalyzerFactory.OpenAiBaseUrl, "bad", "gpt-4o-mini", "OpenAI");

        var ex = await Assert.ThrowsAsync<AiException>(() => analyzer.AnalyzeAsync(Image, "image/jpeg", AnalysisHints.None));

        Assert.StartsWith("OpenAI rejected the API key.", ex.Message);
    }

    [Fact]
    public async Task Test_catches_a_model_the_server_does_not_have()
    {
        var handler = new StubHandler((_, _) => StubHandler.Json("""{"data":[{"id":"llava:latest"},{"id":"moondream:latest"}]}"""));
        var http = new HttpClient(handler);

        await new OpenAiCompatibleAnalyzer(http, "http://localhost:11434/v1", null, "llava", "The custom endpoint").TestAsync();
        var ex = await Assert.ThrowsAsync<AiException>(
            () => new OpenAiCompatibleAnalyzer(http, "http://localhost:11434/v1", null, "lava", "The custom endpoint").TestAsync());

        Assert.Contains("\"lava\" isn't available", ex.Message);
    }

    [Theory]
    [InlineData(AiProvider.None, "sk", "gem", "http://x/v1", "m", false)]
    [InlineData(AiProvider.OpenAi, "", "gem", "http://x/v1", "m", false)]
    [InlineData(AiProvider.OpenAi, "sk", "", "", "", true)]
    [InlineData(AiProvider.Gemini, "sk", "", "", "", false)]
    [InlineData(AiProvider.Custom, "", "", "http://x/v1", "", false)]
    [InlineData(AiProvider.Custom, "", "", "http://x/v1", "llava", true)]
    [InlineData(AiProvider.Local, "", "", "", "", true)]
    public void Factory_only_creates_an_analyzer_for_a_completely_configured_provider(
        AiProvider provider, string openAiKey, string geminiKey, string endpoint, string model, bool expected)
    {
        var settings = new AppSettings
        {
            AiProvider = provider,
            OpenAiApiKey = openAiKey,
            GeminiApiKey = geminiKey,
            CustomEndpoint = endpoint,
            CustomModel = model,
        };

        Assert.Equal(expected, new DocumentAnalyzerFactory(new HttpClient()).Create(settings) is not null);
    }
}
