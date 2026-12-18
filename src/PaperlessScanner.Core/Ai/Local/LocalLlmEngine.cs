using System.Text;
using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;

namespace PaperlessScanner.Core.Ai.Local;

/* Runs a GGUF chat model in-process through llama.cpp. */
public sealed class LocalLlmEngine : IDisposable
{
    private const uint ContextSize = 8192;

    // Room for the system prompt, instructions and chat markup when trimming the document.
    private const int PromptOverheadTokens = 400;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private LLamaWeights? _weights;
    private ModelParams? _params;
    private string? _loadedPath;

    static LocalLlmEngine()
    {
        // too noisy. get rid of it until we have a better logging system.
        NativeLogConfig.llama_log_set((_, _) => { });
    }

    // Loads the model if it isn't already, so the first real request doesn't pay for it.
    public async Task WarmUpAsync(string modelPath, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await LoadAsync(modelPath, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /* Sends a system prompt, an instruction and a document through the model as a ChatML chat
       (the format Qwen2.5 was trained on) and returns the assistant's reply. Long documents are
       cut so prompt and reply both fit in the context window.

       gbnf, when given, is a llama.cpp grammar (root rule "root") that constrains every token the
       model emits. Small models drift off format without it; with it the reply is valid by construction. */
    public async Task<string> ChatAsync(string systemPrompt, string instruction, string document, string modelPath, int maxTokens, string? gbnf = null, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var weights = await LoadAsync(modelPath, ct).ConfigureAwait(false);

            var room = (int)ContextSize - maxTokens - PromptOverheadTokens;
            var tokenCount = weights.Tokenize(document, add_bos: false, special: false, Encoding.UTF8).Length;
            if (tokenCount > room && room > 0)
            {
                document = document[..(int)((long)document.Length * room / tokenCount)];
            }

            var prompt = BuildChatMlPrompt(systemPrompt, instruction, document);
            var inference = new InferenceParams
            {
                MaxTokens = maxTokens,
                AntiPrompts = Stops,
                SamplingPipeline = new DefaultSamplingPipeline
                {
                    Temperature = 0.2f,
                    Seed = 1,
                    Grammar = gbnf is null ? null : new Grammar(gbnf, "root"),
                },
            };

            var reply = new StringBuilder();
            var executor = new StatelessExecutor(weights, _params!);
            await foreach (var piece in executor.InferAsync(prompt, inference, ct).ConfigureAwait(false))
            {
                reply.Append(piece);
            }

            return StripStops(reply.ToString());
        }
        catch (Exception ex) when (ex is not (AiException or OperationCanceledException))
        {
            throw new AiException($"The local model failed: {ex.Message}", ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static readonly string[] Stops = ["<|im_end|>", "<|endoftext|>"];

    // Public so the prompt layout can be unit-tested without a model.
    public static string BuildChatMlPrompt(string systemPrompt, string instruction, string document) =>
        new StringBuilder()
            .Append("<|im_start|>system\n").Append(systemPrompt).Append("<|im_end|>\n")
            .Append("<|im_start|>user\n").Append(instruction).Append("\n\n---\n").Append(document).Append("\n---<|im_end|>\n")
            .Append("<|im_start|>assistant\n")
            .ToString();

    private async Task<LLamaWeights> LoadAsync(string modelPath, CancellationToken ct)
    {
        if (_weights is not null && _loadedPath == modelPath)
        {
            return _weights;
        }

        _weights?.Dispose();
        _weights = null;
        _loadedPath = null;

        try
        {
            _params = new ModelParams(modelPath)
            {
                ContextSize = ContextSize,
                GpuLayerCount = 99, // Metal on Apple Silicon; ignored where there is no GPU backend.
            };
            _weights = await LLamaWeights.LoadFromFileAsync(_params, ct).ConfigureAwait(false);
            _loadedPath = modelPath;
            return _weights;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new AiException($"Couldn't load the local model from {modelPath}: {ex.Message}", ex);
        }
    }

    private static string StripStops(string s)
    {
        foreach (var stop in Stops)
        {
            var i = s.IndexOf(stop, StringComparison.Ordinal);
            if (i >= 0)
            {
                s = s[..i];
            }
        }

        return s.Trim();
    }

    public void Dispose()
    {
        _weights?.Dispose();
        _weights = null;
        _gate.Dispose();
    }
}
