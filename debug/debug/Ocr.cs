#!/usr/bin/env dotnet
#:package Anthropic@13.18.0
#:property PublishAot=false

/* OCR debug script: reads an image (jpg/png/gif/webp) or a PDF and prints the text found in it.

   Run from the repo root:
       dotnet run debug/Ocr.cs -- debug/ocrtest.jpg
       dotnet run debug/Ocr.cs -- debug/ocrtest.pdf --out debug/ocrtest.txt
       dotnet run debug/Ocr.cs -- debug/ocrtest.jpg --engine tesseract

   Engines:
       claude     (default) Sends the file to Claude, the same way the app does, and asks for a
                  verbatim transcription. PDFs go straight to the API; nothing is rendered locally.
                  Key lookup order: --key, ANTHROPIC_API_KEY, then the app's settings.json.
       tesseract  Shells out to the `tesseract` CLI (brew install tesseract). PDFs also need
                  `pdftoppm` (brew install poppler) to rasterise the pages first.

   Options:
       --engine tesseract|claude   OCR engine (default: tesseract)
       --model <id>                Claude model (default: app settings, else claude-opus-5-5)
       --key <api-key>             Anthropic API key
       --lang <code>               Tesseract language (default: eng)
       --dpi <n>                   Rasterisation DPI for tesseract + PDF (default: 300)
       --out <path>                Also write the text to this file
       --raw                       Print only the text, no headers or stats
*/

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Anthropic;
using Anthropic.Models.Messages;

var opts = Options.Parse(args);
if (opts is null)
{
    Console.Error.WriteLine("usage: dotnet run debug/Ocr.cs -- <image-or-pdf> [--engine tesseract|claude] [--model id] [--key key] [--lang eng] [--dpi 300] [--out file.txt] [--raw]");
    return 2;
}

if (!File.Exists(opts.Path))
{
    Console.Error.WriteLine($"File not found: {opts.Path}");
    return 1;
}

var mime = MimeOf(opts.Path);
if (mime is null)
{
    Console.Error.WriteLine($"Unsupported file type: {Path.GetExtension(opts.Path)}. Use jpg, png, gif, webp or pdf.");
    return 1;
}

var bytes = await File.ReadAllBytesAsync(opts.Path);
if (!opts.Raw)
{
    Console.WriteLine($"File:   {Path.GetFullPath(opts.Path)}");
    Console.WriteLine($"Type:   {mime}  ({bytes.Length / 1024.0:N1} KB)");
    Console.WriteLine($"Engine: {opts.Engine}");
}

var sw = Stopwatch.StartNew();
OcrResult result;
try
{
    result = opts.Engine switch
    {
        "claude" => await ClaudeOcr.RunAsync(bytes, mime, opts),
        "tesseract" => await TesseractOcr.RunAsync(opts.Path, mime, opts),
        _ => throw new OcrException($"Unknown engine \"{opts.Engine}\". Use tesseract or claude."),
    };
}
catch (OcrException ex)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    return 1;
}
sw.Stop();

if (opts.Raw)
{
    Console.Write(result.Text);
}
else
{
    Console.WriteLine(result.Details);
    Console.WriteLine($"Time:   {sw.Elapsed.TotalSeconds:N1}s");
    Console.WriteLine();
    Console.WriteLine("---------------- OCR TEXT ----------------");
    Console.WriteLine(result.Text);
    Console.WriteLine("------------------------------------------");
    Console.WriteLine($"{result.Text.Length} chars, {result.Text.Split('\n').Length} lines");
}

if (opts.Out is not null)
{
    await File.WriteAllTextAsync(opts.Out, result.Text);
    if (!opts.Raw)
    {
        Console.WriteLine($"Wrote {Path.GetFullPath(opts.Out)}");
    }
}

return 0;

static string? MimeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
{
    ".jpg" or ".jpeg" => "image/jpeg",
    ".png" => "image/png",
    ".gif" => "image/gif",
    ".webp" => "image/webp",
    ".pdf" => "application/pdf",
    _ => null,
};

sealed record OcrResult(string Text, string Details);

sealed class OcrException(string message) : Exception(message);

sealed record Options(string Path, string Engine, string? Model, string? Key, string Lang, int Dpi, string? Out, bool Raw)
{
    public static Options? Parse(string[] args)
    {
        string? path = null, engine = "tesseract", model = null, key = null, lang = "eng", output = null;
        int dpi = 300;
        bool raw = false;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--engine": engine = Next(args, ref i)?.ToLowerInvariant(); break;
                case "--model": model = Next(args, ref i); break;
                case "--key": key = Next(args, ref i); break;
                case "--lang": lang = Next(args, ref i) ?? lang; break;
                case "--dpi": dpi = int.TryParse(Next(args, ref i), out var d) ? d : dpi; break;
                case "--out": output = Next(args, ref i); break;
                case "--raw": raw = true; break;
                case "-h" or "--help": return null;
                default:
                    if (args[i].StartsWith("--", StringComparison.Ordinal) || path is not null)
                    {
                        return null;
                    }
                    path = args[i];
                    break;
            }
        }

        return path is null || engine is null ? null : new Options(path, engine, model, key, lang, dpi, output, raw);
    }

    private static string? Next(string[] args, ref int i) => ++i < args.Length ? args[i] : null;
}

// Claude vision OCR, mirroring src/PaperlessScanner.Core/Ai/ClaudeAnalyzer.cs but asking for the raw text.
static class ClaudeOcr
{
    private const string DefaultModel = "claude-opus-5-5";

    private const string Prompt =
        "Transcribe ALL the text in this document exactly as written, in reading order. " +
        "Keep line breaks and rough layout (tables as aligned columns). " +
        "Do not summarise, translate, correct spelling, or add commentary. " +
        "If there are several pages, separate them with a line containing only '=== Page N ==='. " +
        "If part of the text is unreadable, write [illegible] in its place.";

    public static async Task<OcrResult> RunAsync(byte[] bytes, string mime, Options opts)
    {
        var settings = AppSettingsFile.Load();
        var apiKey = FirstNonEmpty(opts.Key, Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY"), settings.ClaudeApiKey)
            ?? throw new OcrException($"No Anthropic API key. Pass --key, set ANTHROPIC_API_KEY, or configure Claude in the app ({AppSettingsFile.Path}).");
        var model = FirstNonEmpty(opts.Model, settings.ClaudeModel) ?? DefaultModel;

        var client = new AnthropicClient { ApiKey = apiKey.Trim(), Timeout = TimeSpan.FromMinutes(3) };

        ContentBlockParam fileBlock = mime == "application/pdf"
            ? new DocumentBlockParam { Source = new Base64PdfSource { Data = Convert.ToBase64String(bytes) } }
            : new ImageBlockParam
            {
                Source = new Base64ImageSource { Data = Convert.ToBase64String(bytes), MediaType = ToMediaType(mime) },
            };

        var parameters = new MessageCreateParams
        {
            Model = model,
            MaxTokens = 16000,
            Messages =
            [
                new UserMessageParam
                {
                    Content = new List<ContentBlockParam> { fileBlock, new TextBlockParam { Text = Prompt } },
                },
            ],
        };

        Message response;
        try
        {
            response = await client.Messages.Create(parameters);
        }
        catch (Exception ex) when (ex is not OcrException)
        {
            throw new OcrException($"Claude call failed: {ex.GetType().Name}: {ex.Message}");
        }

        if (response.StopReason == StopReason.Refusal)
        {
            throw new OcrException("Claude declined to read this document.");
        }

        var text = new StringBuilder();
        foreach (var block in response.Content)
        {
            if (block.TryPickText(out var t))
            {
                text.Append(t.Text);
            }
        }

        var details = $"Model:  {response.Model}\nTokens: {response.Usage.InputTokens} in / {response.Usage.OutputTokens} out\nStop:   {response.StopReason}";
        return new OcrResult(text.ToString().TrimEnd(), details);
    }

    private static MediaType ToMediaType(string mime) => mime switch
    {
        "image/jpeg" => MediaType.ImageJpeg,
        "image/png" => MediaType.ImagePng,
        "image/gif" => MediaType.ImageGif,
        "image/webp" => MediaType.ImageWebP,
        _ => throw new OcrException($"Claude can't read {mime}."),
    };

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
}

// Local OCR through the tesseract CLI. PDFs are rasterised with pdftoppm (poppler) first.
static class TesseractOcr
{
    public static async Task<OcrResult> RunAsync(string path, string mime, Options opts)
    {
        if (!OnPath("tesseract"))
        {
            throw new OcrException("tesseract is not installed. On macOS: brew install tesseract");
        }

        var pages = new List<string>();
        string? tempDir = null;
        try
        {
            if (mime == "application/pdf")
            {
                if (!OnPath("pdftoppm"))
                {
                    throw new OcrException("PDF input needs pdftoppm to rasterise pages. On macOS: brew install poppler");
                }

                tempDir = Directory.CreateTempSubdirectory("ocr-debug-").FullName;
                await Exec("pdftoppm", ["-r", opts.Dpi.ToString(), "-png", path, Path.Combine(tempDir, "page")]);
                pages.AddRange(Directory.GetFiles(tempDir, "page*.png").Order(StringComparer.Ordinal));
                if (pages.Count == 0)
                {
                    throw new OcrException("pdftoppm produced no pages.");
                }
            }
            else
            {
                pages.Add(path);
            }

            var text = new StringBuilder();
            for (var i = 0; i < pages.Count; i++)
            {
                if (pages.Count > 1)
                {
                    text.AppendLine($"=== Page {i + 1} ===");
                }
                text.AppendLine((await Exec("tesseract", [pages[i], "stdout", "-l", opts.Lang])).TrimEnd());
            }

            var version = (await Exec("tesseract", ["--version"])).Split('\n')[0].Trim();
            return new OcrResult(text.ToString().TrimEnd(), $"Tool:   {version}\nLang:   {opts.Lang}\nPages:  {pages.Count}");
        }
        finally
        {
            if (tempDir is not null)
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { /* best effort */ }
            }
        }
    }

    private static bool OnPath(string exe) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator)
            .Any(dir => File.Exists(Path.Combine(dir, exe))
                || (OperatingSystem.IsWindows() && File.Exists(Path.Combine(dir, exe + ".exe"))));

    private static async Task<string> Exec(string exe, string[] args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var proc = Process.Start(psi) ?? throw new OcrException($"Couldn't start {exe}.");
        var stdout = proc.StandardOutput.ReadToEndAsync();
        var stderr = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        if (proc.ExitCode != 0)
        {
            throw new OcrException($"{exe} exited with {proc.ExitCode}: {(await stderr).Trim()}");
        }
        return await stdout;
    }
}

/* Reads the app's settings.json so the script uses the same Claude key and model the app does.
   Mirrors SettingsStore: camelCase JSON in ~/Library/Application Support/PaperlessScanner (or %APPDATA%). */
static class AppSettingsFile
{
    public static string Path { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PaperlessScanner", "settings.json");

    public sealed record Values(string? ClaudeApiKey, string? ClaudeModel);

    public static Values Load()
    {
        try
        {
            if (!File.Exists(Path))
            {
                return new Values(null, null);
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(Path));
            return new Values(Str(doc, "claudeApiKey"), Str(doc, "claudeModel"));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new Values(null, null);
        }
    }

    private static string? Str(JsonDocument doc, string name) =>
        doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
