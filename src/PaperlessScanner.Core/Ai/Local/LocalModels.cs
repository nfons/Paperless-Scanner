namespace PaperlessScanner.Core.Ai.Local;

/* A language model the Local LLM provider can run. Url is where the GGUF file is fetched from,
   once; FileName is what it is saved as in the models folder. */
public sealed record LocalModel(string Key, string Label, string Description, string Url, string FileName, long ApproxBytes)
{
    public string SizeText => $"{ApproxBytes / 1_000_000:N0} MB";
}

/* The models offered in Settings. Both are instruction-tuned Qwen2.5 builds published by Qwen on
   Hugging Face...This should be Runnable on low quality pcs. IDK, I tested on m2 Mac and a Strong Win machine

   I tested few models and Qwen2.5 is the best one for now. It is fast and accurate. Ideally I Want this smallest file */
public static class LocalModels
{
    public static IReadOnlyList<LocalModel> Catalog { get; } =
    [
        new("medium", "Standard", "Qwen2.5 1.5B. Recommended: reliable on invoices, letters and receipts.",
            "https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/main/qwen2.5-1.5b-instruct-q4_k_m.gguf",
            "qwen2.5-1.5b-instruct-q4_k_m.gguf", 1_117_000_000),
        new("small", "Compact", "Qwen2.5 0.5B. Half the download and faster, but misses details more often.",
            "https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct-GGUF/resolve/main/qwen2.5-0.5b-instruct-q4_k_m.gguf",
            "qwen2.5-0.5b-instruct-q4_k_m.gguf", 491_000_000),
    ];

    public static LocalModel Default => Resolve(Models.AppSettings.DefaultLocalModel);

    // Falls back to the default for unknown or empty keys so an old settings file keeps working.
    public static LocalModel Resolve(string? key) =>
        Catalog.FirstOrDefault(m => string.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase))
        ?? Catalog.First(m => m.Key == Models.AppSettings.DefaultLocalModel);
}

/* Keeps model files on local disk and fetches one the first time it is needed. Inference never
   touches the network: llama.cpp maps the file into memory and runs in-process. */
public sealed class LocalModelStore
{
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    public LocalModelStore(string? directory = null)
    {
        Directory = directory ?? DefaultDirectory;
    }

    public static string DefaultDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PaperlessScanner", "models");

    public string Directory { get; }

    public string PathFor(LocalModel model) => Path.Combine(Directory, model.FileName);

    public bool IsDownloaded(LocalModel model) => File.Exists(PathFor(model)) && LooksLikeGguf(PathFor(model));

    /* Returns the local path, downloading first when needed. progress reports 0..1 while downloading. */
    public async Task<string> EnsureAsync(LocalModel model, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var path = PathFor(model);
        if (File.Exists(path))
        {
            if (LooksLikeGguf(path))
            {
                return path;
            }

            // Exit if busted, so we don't try to load a corrupt file. The next run will redownload it.
            File.Delete(path);
        }

        System.IO.Directory.CreateDirectory(Directory);
        var temp = path + ".part";
        try
        {
            using var response = await Http.GetAsync(model.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? model.ApproxBytes;

            await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var target = File.Create(temp))
            {
                var buffer = new byte[1 << 20];
                long done = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    done += read;
                    progress?.Report(Math.Min(1, (double)done / total));
                }
            }

            if (!LooksLikeGguf(temp))
            {
                throw new AiException("The downloaded model file isn't a GGUF model. Try again later.");
            }

            File.Move(temp, path, overwrite: true);
            return path;
        }
        catch (HttpRequestException ex)
        {
            throw new AiException($"Couldn't download the {model.Label} model from Hugging Face. Check your internet connection. ({ex.Message})", ex);
        }
        catch (IOException ex)
        {
            throw new AiException($"Couldn't save the model to {Directory}: {ex.Message}", ex);
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
            catch (IOException)
            {
            }
        }
    }

    // Every GGUF file starts with the ASCII magic "GGUF".
    private static bool LooksLikeGguf(string path)
    {
        try
        {
            using var f = File.OpenRead(path);
            Span<byte> magic = stackalloc byte[4];
            return f.Read(magic) == 4 && magic.SequenceEqual("GGUF"u8);
        }
        catch (IOException)
        {
            return false;
        }
    }
}
