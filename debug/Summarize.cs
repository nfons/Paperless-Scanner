#:package LLamaSharp@0.30.0
#:package LLamaSharp.Backend.Cpu@0.30.0
#:project ../src/PaperlessScanner.Core/PaperlessScanner.Core.csproj
#:property PublishAot=false

/* Debug script: runs the app's document-analysis prompt over a text document (for example the
   output of Ocr.cs) with a small language model that runs entirely on this machine via llama.cpp.

   The prompt is the one PaperlessScanner.Core sends to Claude, OpenAI and Gemini
   (AnalysisPrompt.System + AnalysisPrompt.Build), so the model is asked for the same JSON the app
   expects: title, date, correspondent, document_type and tags. The reply is then run through the
   app's SuggestionParser and the parsed fields are shown. The one difference from the app is that
   the model sees OCR text here instead of the page image.

   Everything runs locally. The only network access is a one-time download of the model file
   into ~/Library/Application Support/PaperlessScanner/models (%LOCALAPPDATA%\PaperlessScanner\models
   on Windows). Inference loads that file in-process; no text is ever sent anywhere.
   Set PAPERLESS_OFFLINE=1 to refuse even the download and fail if a model is missing.

   Run from the repository root:
     dotnet run debug/Summarize.cs -- debug/scan.txt
     dotnet run debug/Summarize.cs -- "Some text to summarize"
     dotnet run debug/Ocr.cs -- debug/ocrtest.jpg --raw | dotnet run debug/Summarize.cs
     dotnet run debug/Summarize.cs -- --model xsmall --download-only

   Options:
     --model <preset|path>  Which model to use (default: medium)
                              xsmall = HuggingFaceTB/SmolLM2-360M, ~390 MB. A base model, not
                                       instruction-tuned, so it gets the same prompt as plain text
                                       followed by an opening "{" and continues from there.
                              small  = Qwen2.5 0.5B Instruct, ~490 MB, fast, rougher summaries
                              medium = Qwen2.5 1.5B Instruct, ~1.1 GB, better summaries
                              or the path to any .gguf file (assumed to take ChatML prompts;
                              add --plain for a base model that just continues text)
     --download-only        Fetch the model into the local models folder and exit
     --max-tokens <n>       Longest reply to generate (default 300)
     --temperature <t>      0 = deterministic, higher = more varied (default 0.2)
     --prompt <text>        Replace the app's user-turn instruction with your own (the system
                            prompt from Core is kept)
     --plain                Treat a custom .gguf as a base model (no chat template)
     --raw                  Print only the model's reply, no progress, stats or parsed fields */

using System.Diagnostics;
using System.Text;
using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;
using PaperlessScanner.Core.Ai;

var opts = Options.Parse(args);
if (opts is null)
{
    Console.Error.WriteLine("usage: dotnet run debug/Summarize.cs -- <file or text> [--model xsmall|small|medium|path] [--download-only] [--max-tokens N] [--temperature T] [--prompt text] [--plain] [--raw]");
    return 2;
}

var spec = Models.Describe(opts.Model, opts.Plain);
if (spec is null)
{
    Console.Error.WriteLine($"Model not found: {opts.Model}. Pass a .gguf file path, or one of: {string.Join(", ", Models.PresetNames)}.");
    return 1;
}

var modelPath = await Models.EnsureLocalAsync(spec, quiet: opts.Raw);
if (modelPath is null)
{
    return 1;
}

if (opts.DownloadOnly)
{
    Console.Error.WriteLine($"Model ready at {modelPath}");
    return 0;
}

var text = ReadInput(opts.Input);
if (text is null)
{
    Console.Error.WriteLine("Give a file path or some text, or pipe text in. --help shows the options.");
    return 1;
}

text = NormalizeWhitespace(text);
if (text.Length == 0)
{
    Console.Error.WriteLine("The input is empty.");
    return 1;
}

if (!opts.Raw)
{
    Console.Error.WriteLine($"Model:  {spec.Name} ({Path.GetFileName(modelPath)}, {spec.Context} token context)");
    Console.Error.WriteLine($"Local:  {modelPath}");
    Console.Error.WriteLine($"Input:  {text.Length} chars");
}

// llama.cpp is chatty on stderr; keep that noise out of the debug output.
NativeLogConfig.llama_log_set((_, _) => { });

var modelParams = new ModelParams(modelPath)
{
    ContextSize = (uint)spec.Context,
    GpuLayerCount = 99, // Uses Metal on Apple Silicon; harmless on machines without a GPU backend.
};

var sw = Stopwatch.StartNew();
using var weights = await LLamaWeights.LoadFromFileAsync(modelParams);
var loadTime = sw.Elapsed;

// Long documents are cut so the prompt and the answer both fit in the model's context.
var overhead = 400; // system prompt, instructions and chat markup
var room = spec.Context - opts.MaxTokens - overhead;
if (room < 32)
{
    Console.Error.WriteLine($"--max-tokens {opts.MaxTokens} leaves no room for input in a {spec.Context}-token context.");
    return 1;
}

var tokenCount = weights.Tokenize(text, add_bos: false, special: false, Encoding.UTF8).Length;
if (tokenCount > room)
{
    text = text[..(int)((long)text.Length * room / tokenCount)];
    if (!opts.Raw)
    {
        Console.Error.WriteLine($"Input is {tokenCount} tokens; only the first ~{room} fit and are used.");
    }
}

/* Same prompt the app sends to Claude, OpenAI and Gemini (see Core/Ai/DocumentAnalysis.cs).
   AnalysisHints.None means no existing Paperless names are offered for reuse. */
var systemPrompt = AnalysisPrompt.System;
var instruction = opts.Prompt ?? AnalysisPrompt.Build(AnalysisHints.None);

/* Chat models get a ChatML prompt (Qwen2.5's format), built by hand so the script doesn't depend
   on how the SDK's template helpers behave. A base model only continues text, so it gets the same
   system prompt, instructions and document as plain text, then an opening brace to continue from. */
string prompt;
string[] stops;
var basePrefix = "";
if (spec.Chat)
{
    prompt = new StringBuilder()
        .Append("<|im_start|>system\n").Append(systemPrompt).Append("<|im_end|>\n")
        .Append("<|im_start|>user\n").Append(instruction).Append("\n\n---\n").Append(text).Append("\n---<|im_end|>\n")
        .Append("<|im_start|>assistant\n")
        .ToString();
    stops = ["<|im_end|>", "<|endoftext|>"];
}
else
{
    basePrefix = "{";
    prompt = systemPrompt + "\n\n" + instruction + "\n\n---\n" + text + "\n---\n\n" + basePrefix;
    stops = ["}"]; // The reply has one object and no nested objects, so the first brace closes it.
}

var executor = new StatelessExecutor(weights, modelParams);
var inference = new InferenceParams
{
    MaxTokens = opts.MaxTokens,
    AntiPrompts = stops,
    SamplingPipeline = new DefaultSamplingPipeline
    {
        Temperature = opts.Temperature,
        Seed = 1,
        // Base models loop easily; discourage repeating recent tokens.
        RepeatPenalty = spec.Chat ? 1.0f : 1.3f,
    },
};

if (!opts.Raw)
{
    Console.Error.WriteLine($"Loaded in {loadTime.TotalSeconds:N1}s. Asking the model...");
    Console.Error.WriteLine();
}

Console.Write(basePrefix);

sw.Restart();
var reply = new StringBuilder();
await foreach (var piece in executor.InferAsync(prompt, inference))
{
    reply.Append(piece);
    Console.Write(piece);
}

var raw = reply.ToString();
var output = basePrefix + StripStops(raw, stops).Trim();
if (basePrefix.Length > 0 && raw.Contains('}'))
{
    output += "}";
    Console.Write("}");
}

Console.WriteLine();

if (!opts.Raw)
{
    Console.Error.WriteLine();
    Console.Error.WriteLine($"Done in {sw.Elapsed.TotalSeconds:N1}s. {output.Length} chars.");

    // What the app would make of this reply.
    var suggestion = SuggestionParser.Parse(output);
    Console.Error.WriteLine();
    Console.Error.WriteLine("Parsed by the app's SuggestionParser:");
    Console.Error.WriteLine($"  Title:          {suggestion.Title ?? "(none)"}");
    Console.Error.WriteLine($"  Date:           {suggestion.Date?.ToString("yyyy-MM-dd") ?? "(none)"}");
    Console.Error.WriteLine($"  Correspondent:  {suggestion.Correspondent ?? "(none)"}");
    Console.Error.WriteLine($"  Document type:  {suggestion.DocumentType ?? "(none)"}");
    Console.Error.WriteLine($"  Tags:           {(suggestion.Tags.Count > 0 ? string.Join(", ", suggestion.Tags) : "(none)")}");
}

return 0;

static string? ReadInput(IReadOnlyList<string> parts)
{
    if (parts.Count == 1 && File.Exists(parts[0]))
    {
        return File.ReadAllText(parts[0]);
    }

    if (parts.Count > 0)
    {
        return string.Join(' ', parts);
    }

    return Console.IsInputRedirected ? Console.In.ReadToEnd() : null;
}

// Collapses runs of blanks but keeps paragraph breaks, which help the model see structure.
static string NormalizeWhitespace(string s)
{
    var paragraphs = s.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
        .Select(p => string.Join(' ', p.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
        .Where(p => p.Length > 0);
    return string.Join("\n\n", paragraphs);
}

static string StripStops(string s, string[] stops)
{
    foreach (var stop in stops)
    {
        var i = s.IndexOf(stop, StringComparison.Ordinal);
        if (i >= 0)
        {
            s = s[..i];
        }
    }
    return s;
}

sealed record Options(IReadOnlyList<string> Input, string Model, bool DownloadOnly, int MaxTokens, float Temperature, string? Prompt, bool Plain, bool Raw)
{
    public static Options? Parse(string[] args)
    {
        var input = new List<string>();
        var model = "medium";
        var maxTokens = 300;
        var temperature = 0.2f;
        bool downloadOnly = false, plain = false, raw = false;
        string? customPrompt = null;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--model": model = Next(args, ref i) ?? model; break;
                case "--download-only": downloadOnly = true; break;
                case "--max-tokens": maxTokens = int.TryParse(Next(args, ref i), out var n) ? n : maxTokens; break;
                case "--temperature":
                    temperature = float.TryParse(Next(args, ref i), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : temperature;
                    break;
                case "--prompt": customPrompt = Next(args, ref i); break;
                case "--plain": plain = true; break;
                case "--raw": raw = true; break;
                case "-h" or "--help": return null;
                default: input.Add(args[i]); break;
            }
        }

        return new Options(input, model, downloadOnly, maxTokens, temperature, customPrompt, plain, raw);
    }

    private static string? Next(string[] args, ref int i) => ++i < args.Length ? args[i] : null;
}

/* Name: shown to the user. Url: where the GGUF is fetched from, once. File: its name in the local
   models folder (null when the user gave a path). Chat: true for instruction-tuned models that take
   ChatML, false for base models that only continue text. Context: the model's token window. */
sealed record ModelSpec(string Name, string? Url, string? File, bool Chat, int Context);

static class Models
{
    private static readonly Dictionary<string, ModelSpec> Presets = new(StringComparer.OrdinalIgnoreCase)
    {
        // HuggingFaceTB/SmolLM2-360M (https://huggingface.co/HuggingFaceTB/SmolLM2-360M), the base
        // model, in GGUF form. QuantFactory/SmolLM2-360M-GGUF is a conversion of that repo's weights;
        // Q8_0 is near-lossless. It is not instruction-tuned, so it only continues text.
        ["xsmall"] = new("SmolLM2-360M",
            "https://huggingface.co/QuantFactory/SmolLM2-360M-GGUF/resolve/main/SmolLM2-360M.Q8_0.gguf",
            "smollm2-360m-q8_0.gguf", Chat: false, Context: 8192),
        ["small"] = new("Qwen2.5-0.5B-Instruct",
            "https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct-GGUF/resolve/main/qwen2.5-0.5b-instruct-q4_k_m.gguf",
            "qwen2.5-0.5b-instruct-q4_k_m.gguf", Chat: true, Context: 8192),
        ["medium"] = new("Qwen2.5-1.5B-Instruct",
            "https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/main/qwen2.5-1.5b-instruct-q4_k_m.gguf",
            "qwen2.5-1.5b-instruct-q4_k_m.gguf", Chat: true, Context: 8192),
    };

    public static IEnumerable<string> PresetNames => Presets.Keys;

    public static string Directory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PaperlessScanner", "models");

    // A preset name, or a path to a .gguf file the user already has.
    public static ModelSpec? Describe(string model, bool plain)
    {
        if (Presets.TryGetValue(model, out var preset))
        {
            return preset;
        }

        return System.IO.File.Exists(model)
            ? new ModelSpec(Path.GetFileNameWithoutExtension(model), Url: null, File: Path.GetFullPath(model), Chat: !plain, Context: 4096)
            : null;
    }

    /* Returns the path of a GGUF file on local disk, downloading a preset the first time it is used.
       Inference never touches the network: llama.cpp maps this file into memory and runs in-process. */
    public static async Task<string?> EnsureLocalAsync(ModelSpec spec, bool quiet)
    {
        var path = spec.Url is null ? spec.File! : Path.Combine(Directory, spec.File!);

        if (System.IO.File.Exists(path))
        {
            if (!LooksLikeGguf(path))
            {
                Console.Error.WriteLine($"{path} is not a GGUF file. Delete it and run again to re-download.");
                return null;
            }

            return path;
        }

        if (spec.Url is null)
        {
            Console.Error.WriteLine($"Model file not found: {path}");
            return null;
        }

        if (Environment.GetEnvironmentVariable("PAPERLESS_OFFLINE") is "1" or "true")
        {
            Console.Error.WriteLine($"PAPERLESS_OFFLINE is set and {spec.Name} is not downloaded yet. Run once without it, or use --download-only, to fetch it into {Directory}.");
            return null;
        }

        System.IO.Directory.CreateDirectory(Directory);
        try
        {
            await DownloadAsync(spec.Url, path, quiet);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
        {
            Console.Error.WriteLine($"Couldn't download the model: {ex.Message}");
            return null;
        }

        if (!LooksLikeGguf(path))
        {
            Console.Error.WriteLine($"Downloaded file at {path} is not a GGUF file. Check the URL in the preset table.");
            System.IO.File.Delete(path);
            return null;
        }

        return path;
    }

    // Every GGUF file starts with the ASCII magic "GGUF".
    private static bool LooksLikeGguf(string path)
    {
        try
        {
            using var f = System.IO.File.OpenRead(path);
            Span<byte> magic = stackalloc byte[4];
            return f.Read(magic) == 4 && magic.SequenceEqual("GGUF"u8);
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static async Task DownloadAsync(string url, string path, bool quiet)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength;
        if (!quiet)
        {
            Console.Error.WriteLine($"One-time download of {Path.GetFileName(path)} ({(total ?? 0) / 1e6:N0} MB) to {Directory} ...");
        }

        var temp = path + ".part";
        await using (var source = await response.Content.ReadAsStreamAsync())
        await using (var target = System.IO.File.Create(temp))
        {
            var buffer = new byte[1 << 20];
            long done = 0;
            var lastReport = Stopwatch.StartNew();
            int read;
            while ((read = await source.ReadAsync(buffer)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read));
                done += read;
                if (!quiet && total is { } t && lastReport.Elapsed.TotalSeconds >= 2)
                {
                    Console.Error.Write($"\r  {done * 100 / t,3}%  {done / 1e6:N0} / {t / 1e6:N0} MB");
                    lastReport.Restart();
                }
            }
        }

        if (!quiet)
        {
            Console.Error.WriteLine("\r  100%  done.                          ");
        }

        System.IO.File.Move(temp, path, overwrite: true);
    }
}
