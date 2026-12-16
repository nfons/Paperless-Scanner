#:package LLamaSharp@0.30.0
#:package LLamaSharp.Backend.Cpu@0.30.0
#:property PublishAot=false

/* Debug script: summarizes a text document (for example the output of Ocr.cs) with a small
   instruction-tuned language model that runs entirely on this machine via llama.cpp.

   Run from the repository root:
     dotnet run debug/Summarize.cs -- debug/scan.txt
     dotnet run debug/Summarize.cs -- "Some text to summarize"
     dotnet run debug/Ocr.cs -- debug/ocrtest.jpg --raw | dotnet run debug/Summarize.cs

   Options:
     --model <path|small|medium>  GGUF model file, or a preset (default: medium)
                                  small  = Qwen2.5 0.5B Instruct, ~490 MB download, fast, rougher
                                  medium = Qwen2.5 1.5B Instruct, ~1.1 GB download, better summaries
     --max-tokens <n>             Longest summary to generate (default 300)
     --temperature <t>            0 = deterministic, higher = more varied (default 0.2)
     --prompt <text>              Replace the summarizing instruction with your own
     --raw                        Print only the summary, no progress or stats

   The model is downloaded once to ~/Library/Application Support/PaperlessScanner/models
   (%LOCALAPPDATA%\PaperlessScanner\models on Windows). Nothing is sent anywhere after that. */

using System.Diagnostics;
using System.Text;
using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;

var opts = Options.Parse(args);
if (opts is null)
{
    Console.Error.WriteLine("usage: dotnet run debug/Summarize.cs -- <file or text> [--model path|small|medium] [--max-tokens N] [--temperature T] [--prompt text] [--raw]");
    return 2;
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

var modelPath = await Models.ResolveAsync(opts.Model, quiet: opts.Raw);
if (modelPath is null)
{
    return 1;
}

if (!opts.Raw)
{
    Console.Error.WriteLine($"Model:  {Path.GetFileName(modelPath)}");
    Console.Error.WriteLine($"Input:  {text.Length} chars");
}

// llama.cpp is chatty on stderr; keep that noise out of the debug output.
NativeLogConfig.llama_log_set((_, _) => { });

var modelParams = new ModelParams(modelPath)
{
    ContextSize = 8192,
    GpuLayerCount = 99, // Uses Metal on Apple Silicon; harmless on machines without a GPU backend.
};

var sw = Stopwatch.StartNew();
using var weights = await LLamaWeights.LoadFromFileAsync(modelParams);
var loadTime = sw.Elapsed;

/* Qwen2.5 uses the ChatML format. Building it by hand keeps the script independent of
   how the SDK's chat-template helpers happen to behave in a given version. */
var instruction = opts.Prompt ??
    "Summarize the following document in one short paragraph of three to five sentences, written as " +
    "prose (no headings, no bullet points, no field lists). Say what kind of document it is, who it is " +
    "from and to, and the most important facts such as the date, the total amount, the main reference " +
    "number and what the reader is being asked to do. Do not invent anything that isn't in the text. " +
    "The text came from OCR, so ignore stray characters.";

var prompt = new StringBuilder()
    .Append("<|im_start|>system\nYou are a careful assistant that summarizes documents.<|im_end|>\n")
    .Append("<|im_start|>user\n").Append(instruction).Append("\n\n---\n").Append(text).Append("\n---<|im_end|>\n")
    .Append("<|im_start|>assistant\n")
    .ToString();

var executor = new StatelessExecutor(weights, modelParams);
var inference = new InferenceParams
{
    MaxTokens = opts.MaxTokens,
    AntiPrompts = ["<|im_end|>", "<|endoftext|>"],
    SamplingPipeline = new DefaultSamplingPipeline
    {
        Temperature = opts.Temperature,
        Seed = 1,
    },
};

if (!opts.Raw)
{
    Console.Error.WriteLine($"Loaded in {loadTime.TotalSeconds:N1}s. Summarizing...");
    Console.Error.WriteLine();
}

sw.Restart();
var summary = new StringBuilder();
await foreach (var piece in executor.InferAsync(prompt, inference))
{
    summary.Append(piece);
    Console.Write(piece);
}

var output = StripStopTokens(summary.ToString()).Trim();
if (!output.EndsWith('\n'))
{
    Console.WriteLine();
}

if (!opts.Raw)
{
    Console.Error.WriteLine();
    Console.Error.WriteLine($"Done in {sw.Elapsed.TotalSeconds:N1}s. {output.Length} chars.");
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

static string StripStopTokens(string s)
{
    foreach (var stop in new[] { "<|im_end|>", "<|endoftext|>" })
    {
        var i = s.IndexOf(stop, StringComparison.Ordinal);
        if (i >= 0)
        {
            s = s[..i];
        }
    }
    return s;
}

sealed record Options(IReadOnlyList<string> Input, string Model, int MaxTokens, float Temperature, string? Prompt, bool Raw)
{
    public static Options? Parse(string[] args)
    {
        var input = new List<string>();
        var model = "medium";
        var maxTokens = 300;
        var temperature = 0.2f;
        var raw = false;
        string? customPrompt = null;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--model": model = Next(args, ref i) ?? model; break;
                case "--max-tokens": maxTokens = int.TryParse(Next(args, ref i), out var n) ? n : maxTokens; break;
                case "--temperature":
                    temperature = float.TryParse(Next(args, ref i), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : temperature;
                    break;
                case "--prompt": customPrompt = Next(args, ref i); break;
                case "--raw": raw = true; break;
                case "-h" or "--help": return null;
                default: input.Add(args[i]); break;
            }
        }

        return new Options(input, model, maxTokens, temperature, customPrompt, raw);
    }

    private static string? Next(string[] args, ref int i) => ++i < args.Length ? args[i] : null;
}

static class Models
{
    private static readonly Dictionary<string, (string Url, string File)> Presets = new(StringComparer.OrdinalIgnoreCase)
    {
        ['xsmall'] = ("https://huggingface.co/Qwen/Qwen2.5-0.25B-Instruct-GGUF/resolve/main/qwen2.5-0.25b-instruct-q4_k_m.gguf", "qwen2.5-0.25b-instruct-q4_k_m.gguf"), // this will be a tiny one
        ["small"] = ("https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct-GGUF/resolve/main/qwen2.5-0.5b-instruct-q4_k_m.gguf", "qwen2.5-0.5b-instruct-q4_k_m.gguf"),
        ["medium"] = ("https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/main/qwen2.5-1.5b-instruct-q4_k_m.gguf", "qwen2.5-1.5b-instruct-q4_k_m.gguf"),
    };

    public static string Directory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PaperlessScanner", "models");

    // A preset name is downloaded on first use; anything else is treated as a path to a .gguf file.
    public static async Task<string?> ResolveAsync(string model, bool quiet)
    {
        if (!Presets.TryGetValue(model, out var preset))
        {
            if (File.Exists(model))
            {
                return model;
            }

            Console.Error.WriteLine($"Model not found: {model}. Pass a .gguf file path, or one of: {string.Join(", ", Presets.Keys)}.");
            return null;
        }

        System.IO.Directory.CreateDirectory(Directory);
        var path = Path.Combine(Directory, preset.File);
        if (File.Exists(path))
        {
            return path;
        }

        try
        {
            await DownloadAsync(preset.Url, path, quiet);
        }
        catch (HttpRequestException ex)
        {
            Console.Error.WriteLine($"Couldn't download the model: {ex.Message}");
            return null;
        }

        return path;
    }

    private static async Task DownloadAsync(string url, string path, bool quiet)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength;
        if (!quiet)
        {
            Console.Error.WriteLine($"Downloading {Path.GetFileName(path)} ({(total ?? 0) / 1e6:N0} MB) to {Directory} ...");
        }

        var temp = path + ".part";
        await using (var source = await response.Content.ReadAsStreamAsync())
        await using (var target = File.Create(temp))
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

        File.Move(temp, path, overwrite: true);
    }
}
