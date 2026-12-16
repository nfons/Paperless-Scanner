#:package Microsoft.ML.Tokenizers@3.0.0

/* Debug script: summarizes a text document with the Hugging Face model arnir0/Tiny-LLM.

   Run from the repository root:
     dotnet run debug/Summarize.cs -- path/to/document.txt
     dotnet run debug/Summarize.cs -- "Some text to summarize"
     type document.txt | dotnet run debug/Summarize.cs

   Options: --max-tokens 80  --temperature 0.7  --top-k 40  --seed 1

   The model (26 MB) is downloaded on first run to
   %LOCALAPPDATA%/PaperlessScanner/models/Tiny-LLM. It is a one-layer Llama model, small
   enough that the whole forward pass is written out below; no native libraries needed. */

using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Microsoft.ML.Tokenizers;

const string Repo = "https://huggingface.co/arnir0/Tiny-LLM/resolve/main/";
const int ContextLength = 1024;
const int Eos = 2;

// Arguments
var maxTokens = 80;
var temperature = 0.7f;
var topK = 40;
int? seed = null;
var inputParts = new List<string>();
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--max-tokens": maxTokens = int.Parse(args[++i]); break;
        case "--temperature": temperature = float.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
        case "--top-k": topK = int.Parse(args[++i]); break;
        case "--seed": seed = int.Parse(args[++i]); break;
        case "-h" or "--help":
            Console.WriteLine("Usage: dotnet run debug/Summarize.cs -- <file or text> [--max-tokens N] [--temperature T] [--top-k K] [--seed S]");
            return 0;
        default: inputParts.Add(args[i]); break;
    }
}

// Input: a file path, literal text, or stdin.
string text;
if (inputParts.Count == 1 && File.Exists(inputParts[0]))
{
    text = File.ReadAllText(inputParts[0]);
}
else if (inputParts.Count > 0)
{
    text = string.Join(' ', inputParts);
}
else if (Console.IsInputRedirected)
{
    text = Console.In.ReadToEnd();
}
else
{
    Console.Error.WriteLine("Give a file path or some text, or pipe text in. --help shows the options.");
    return 1;
}

text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
if (text.Length == 0)
{
    Console.Error.WriteLine("The input is empty.");
    return 1;
}

// Model files
var modelDir = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PaperlessScanner", "models", "Tiny-LLM");
Directory.CreateDirectory(modelDir);
using (var http = new HttpClient())
{
    foreach (var name in new[] { "tokenizer.model", "model.safetensors" })
    {
        var path = Path.Combine(modelDir, name);
        if (File.Exists(path))
        {
            continue;
        }

        Console.Error.WriteLine($"Downloading {name}...");
        var bytes = await http.GetByteArrayAsync(Repo + name);
        await File.WriteAllBytesAsync(path + ".part", bytes);
        File.Move(path + ".part", path, overwrite: true);
    }
}

LlamaTokenizer tokenizer;
using (var stream = File.OpenRead(Path.Combine(modelDir, "tokenizer.model")))
{
    tokenizer = LlamaTokenizer.Create(stream, addBeginOfSentence: true, addEndOfSentence: false);
}

var model = TinyLlama.Load(Path.Combine(modelDir, "model.safetensors"));

/* The model only continues text, so the "summary" is whatever it writes after a cue.
   Long documents are cut to fit the 1024-token context. */
const string Cue = "\n\nIn summary,";
var cueIds = tokenizer.EncodeToIds(Cue, addBeginningOfSentence: false, addEndOfSentence: false);
var docIds = tokenizer.EncodeToIds(text).ToList();
var room = ContextLength - maxTokens - cueIds.Count;
if (room < 16)
{
    Console.Error.WriteLine($"--max-tokens is too large for the model's {ContextLength}-token context.");
    return 1;
}

if (docIds.Count > room)
{
    Console.Error.WriteLine($"Input is {docIds.Count} tokens; only the first {room} are used.");
    docIds.RemoveRange(room, docIds.Count - room);
}

var prompt = docIds.Concat(cueIds).ToList();
Console.Error.WriteLine($"Prompt: {prompt.Count} tokens. Generating up to {maxTokens}...");

var random = seed is { } s ? new Random(s) : new Random();
float[] logits = [];
for (var i = 0; i < prompt.Count; i++)
{
    // Only the last prompt token's scores are needed.
    logits = model.Step(prompt[i], wantScores: i == prompt.Count - 1);
}

var generated = new List<int>();
var printed = "";
Console.Write("In summary, ");
while (generated.Count < maxTokens)
{
    var next = Sampler.Pick(logits, generated, temperature, topK, random);
    if (next == Eos)
    {
        break;
    }

    generated.Add(next);
    var soFar = tokenizer.Decode(generated);
    if (soFar.Length > printed.Length)
    {
        Console.Write(soFar[printed.Length..]);
        printed = soFar;
    }

    // Stop at the end of a sentence once there is a reasonable amount of text.
    if (generated.Count >= 25 && soFar.TrimEnd() is [.., '.' or '!' or '?'])
    {
        break;
    }

    logits = model.Step(next);
}

Console.WriteLine();
return 0;

static class Sampler
{
    // Temperature + top-k sampling, with a penalty on tokens already used so it doesn't loop.
    public static int Pick(float[] logits, List<int> recent, float temperature, int topK, Random random)
    {
        var scores = (float[])logits.Clone();
        foreach (var id in recent.TakeLast(64).Distinct())
        {
            scores[id] = scores[id] > 0 ? scores[id] / 1.3f : scores[id] * 1.3f;
        }

        if (temperature <= 0 || topK <= 1)
        {
            return Array.IndexOf(scores, scores.Max());
        }

        var best = Enumerable.Range(0, scores.Length).OrderByDescending(i => scores[i]).Take(topK).ToArray();
        var max = scores[best[0]];
        var weights = best.Select(i => Math.Exp((scores[i] - max) / temperature)).ToArray();
        var roll = random.NextDouble() * weights.Sum();
        for (var i = 0; i < best.Length; i++)
        {
            roll -= weights[i];
            if (roll <= 0)
            {
                return best[i];
            }
        }

        return best[^1];
    }
}

/* arnir0/Tiny-LLM: a Llama model with one layer, hidden size 192, two attention heads
   sharing one key/value head (head size 96), and a 1024-wide SwiGLU MLP. */
sealed class TinyLlama
{
    private const int Hidden = 192;
    private const int Heads = 2;
    private const int HeadDim = Hidden / Heads;
    private const int Mlp = 1024;
    private const int Vocab = 32000;
    private const float NormEps = 1e-5f;

    private readonly float[] _embed, _q, _k, _v, _o, _gate, _up, _down, _norm1, _norm2, _normOut, _head;

    // Keys and values of every token seen so far, so each step only computes the new one.
    private readonly List<float[]> _keys = [];
    private readonly List<float[]> _values = [];

    private TinyLlama(Dictionary<string, float[]> t)
    {
        _embed = t["model.embed_tokens.weight"];
        _q = t["model.layers.0.self_attn.q_proj.weight"];
        _k = t["model.layers.0.self_attn.k_proj.weight"];
        _v = t["model.layers.0.self_attn.v_proj.weight"];
        _o = t["model.layers.0.self_attn.o_proj.weight"];
        _gate = t["model.layers.0.mlp.gate_proj.weight"];
        _up = t["model.layers.0.mlp.up_proj.weight"];
        _down = t["model.layers.0.mlp.down_proj.weight"];
        _norm1 = t["model.layers.0.input_layernorm.weight"];
        _norm2 = t["model.layers.0.post_attention_layernorm.weight"];
        _normOut = t["model.norm.weight"];
        _head = t["lm_head.weight"];

        Expect(_embed, Vocab * Hidden, "embed_tokens");
        Expect(_q, Hidden * Hidden, "q_proj");
        Expect(_k, HeadDim * Hidden, "k_proj");
        Expect(_v, HeadDim * Hidden, "v_proj");
        Expect(_gate, Mlp * Hidden, "gate_proj");
        Expect(_head, Vocab * Hidden, "lm_head");
    }

    private static void Expect(float[] tensor, int length, string name)
    {
        if (tensor.Length != length)
        {
            throw new InvalidDataException($"{name} has {tensor.Length} values, expected {length}. Is this the right model?");
        }
    }

    // Reads a .safetensors file: an 8-byte header length, a JSON index, then the raw tensors.
    public static TinyLlama Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var headerLength = (int)BinaryPrimitives.ReadUInt64LittleEndian(bytes);
        using var header = JsonDocument.Parse(bytes.AsMemory(8, headerLength));
        var tensors = new Dictionary<string, float[]>();
        foreach (var entry in header.RootElement.EnumerateObject())
        {
            if (entry.Name == "__metadata__")
            {
                continue;
            }

            var dtype = entry.Value.GetProperty("dtype").GetString();
            var offsets = entry.Value.GetProperty("data_offsets");
            var data = bytes.AsSpan(8 + headerLength + (int)offsets[0].GetInt64(), (int)(offsets[1].GetInt64() - offsets[0].GetInt64()));
            var values = dtype switch
            {
                "F16" => new float[data.Length / 2],
                "F32" => new float[data.Length / 4],
                _ => throw new InvalidDataException($"Tensor {entry.Name} has unsupported type {dtype}."),
            };
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = dtype == "F16"
                    ? (float)BinaryPrimitives.ReadHalfLittleEndian(data[(i * 2)..])
                    : BinaryPrimitives.ReadSingleLittleEndian(data[(i * 4)..]);
            }

            tensors[entry.Name] = values;
        }

        return new TinyLlama(tensors);
    }

    // Feeds one token and returns the scores for the token that follows it.
    public float[] Step(int token, bool wantScores = true)
    {
        var position = _keys.Count;
        var x = _embed.AsSpan(token * Hidden, Hidden).ToArray();

        // Attention
        var h = RmsNorm(x, _norm1);
        var q = MatVec(_q, Hidden, h);
        var k = MatVec(_k, HeadDim, h);
        var v = MatVec(_v, HeadDim, h);
        Rotate(k, position);
        _keys.Add(k);
        _values.Add(v);

        var attended = new float[Hidden];
        var scores = new float[position + 1];
        for (var head = 0; head < Heads; head++)
        {
            var qh = q.AsSpan(head * HeadDim, HeadDim);
            Rotate(qh, position);
            var max = float.NegativeInfinity;
            for (var j = 0; j <= position; j++)
            {
                scores[j] = Dot(qh, _keys[j]) / MathF.Sqrt(HeadDim);
                max = MathF.Max(max, scores[j]);
            }

            var sum = 0f;
            for (var j = 0; j <= position; j++)
            {
                scores[j] = MathF.Exp(scores[j] - max);
                sum += scores[j];
            }

            var outHead = attended.AsSpan(head * HeadDim, HeadDim);
            for (var j = 0; j <= position; j++)
            {
                var weight = scores[j] / sum;
                var vj = _values[j];
                for (var d = 0; d < HeadDim; d++)
                {
                    outHead[d] += weight * vj[d];
                }
            }
        }

        Add(x, MatVec(_o, Hidden, attended));

        // MLP: down(silu(gate(h)) * up(h))
        h = RmsNorm(x, _norm2);
        var gate = MatVec(_gate, Mlp, h);
        var up = MatVec(_up, Mlp, h);
        for (var i = 0; i < Mlp; i++)
        {
            gate[i] = gate[i] / (1 + MathF.Exp(-gate[i])) * up[i];
        }

        Add(x, MatVec(_down, Hidden, gate));

        return wantScores ? MatVec(_head, Vocab, RmsNorm(x, _normOut)) : [];
    }

    // Rotary position embedding, in the half-split layout the Hugging Face Llama code uses.
    private static void Rotate(Span<float> x, int position)
    {
        var half = x.Length / 2;
        for (var i = 0; i < half; i++)
        {
            var angle = position * MathF.Pow(10000f, -2f * i / x.Length);
            var (sin, cos) = MathF.SinCos(angle);
            var (a, b) = (x[i], x[i + half]);
            x[i] = a * cos - b * sin;
            x[i + half] = b * cos + a * sin;
        }
    }

    private static float[] RmsNorm(float[] x, float[] weight)
    {
        var scale = 1f / MathF.Sqrt(Dot(x, x) / x.Length + NormEps);
        var result = new float[x.Length];
        for (var i = 0; i < x.Length; i++)
        {
            result[i] = x[i] * scale * weight[i];
        }

        return result;
    }

    // weights is rows x columns, row-major, where columns = x.Length.
    private static float[] MatVec(float[] weights, int rows, ReadOnlySpan<float> x)
    {
        var result = new float[rows];
        for (var r = 0; r < rows; r++)
        {
            result[r] = Dot(weights.AsSpan(r * x.Length, x.Length), x);
        }

        return result;
    }

    private static void Add(float[] target, float[] delta)
    {
        for (var i = 0; i < target.Length; i++)
        {
            target[i] += delta[i];
        }
    }

    private static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var sum = Vector<float>.Zero;
        var i = 0;
        for (; i <= a.Length - Vector<float>.Count; i += Vector<float>.Count)
        {
            sum += new Vector<float>(a[i..]) * new Vector<float>(b[i..]);
        }

        var total = Vector.Sum(sum);
        for (; i < a.Length; i++)
        {
            total += a[i] * b[i];
        }

        return total;
    }
}
