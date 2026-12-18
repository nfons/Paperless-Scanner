using System.Runtime.InteropServices;
using SkiaSharp;

namespace PaperlessScanner.Core.Ai.Local;

/* Reads the text on a page image with Tesseract OCR
https://github.com/tesseract-ocr/tesseract
*/
public static class TesseractOcr
{
    private const string Language = "eng";

    // The folder the build copies the dylibs/DLLs into, per runtime identifier.
    public static string NativeDirectory { get; } =
        Path.Combine(AppContext.BaseDirectory, "tesseract", RuntimeInformation.RuntimeIdentifier);

    // Where eng.traineddata lives. Tesseract 5 takes the folder that contains the .traineddata files.
    public static string TessdataDirectory { get; } = Path.Combine(AppContext.BaseDirectory, "tessdata");

    private static readonly object LoadLock = new();
    private static bool _loadAttempted;
    private static string? _loadError;
    private static string? _version;
    private static string? _librarySource;

    static TesseractOcr()
    {
        NativeLibrary.SetDllImportResolver(typeof(TesseractOcr).Assembly, Resolve);
    }

    /* Loads the library and checks the language data, once. Throws AiException with a message
       that says what is missing. Cheap to call again afterwards. */
    public static void EnsureAvailable()
    {
        lock (LoadLock)
        {
            if (!_loadAttempted)
            {
                _loadAttempted = true;
                try
                {
                    _version = Marshal.PtrToStringUTF8(Native.TessVersion());
                }
                catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
                {
                    _loadError = $"The bundled Tesseract OCR library couldn't be loaded ({ex.GetType().Name}: {Shorten(ex.Message)}). " +
                                 $"Expected it in {NativeDirectory}.";
                }
            }

            if (_loadError is not null)
            {
                throw new AiException(_loadError);
            }

            if (!File.Exists(Path.Combine(TessdataDirectory, Language + ".traineddata")))
            {
                throw new AiException($"Tesseract's English language data is missing. Expected {Path.Combine(TessdataDirectory, Language + ".traineddata")}.");
            }
        }
    }

    // A one-line status for the settings page: version and where the library came from, or why it failed.
    public static string Describe()
    {
        try
        {
            EnsureAvailable();
            return $"Tesseract OCR {_version} ({_librarySource}) with English language data.";
        }
        catch (AiException ex)
        {
            return ex.Message;
        }
    }

    public static bool IsAvailable()
    {
        try
        {
            EnsureAvailable();
            return true;
        }
        catch (AiException)
        {
            return false;
        }
    }

    // OCRs a JPEG or PNG and returns the recognised text. Runs on a worker thread; it takes about a second.
    public static Task<string> RecognizeAsync(byte[] image, string mimeType, CancellationToken ct = default)
    {
        if (mimeType.ToLowerInvariant() is not ("image/jpeg" or "image/jpg" or "image/png"))
        {
            throw new AiException($"Tesseract can't read images of type {mimeType}.");
        }

        EnsureAvailable();
        return Task.Run(() => Recognize(image, ct), ct);
    }

    private static string Recognize(byte[] image, CancellationToken ct)
    {
        using var decoded = SKBitmap.Decode(image) ?? throw new AiException("The page image couldn't be decoded.");

        // Tesseract takes raw pixels; give it 8-bit RGBA rows, which it converts internally.
        using var rgba = decoded.ColorType == SKColorType.Rgba8888 && decoded.AlphaType == SKAlphaType.Unpremul
            ? decoded.Copy()
            : decoded.Copy(SKColorType.Rgba8888) ?? throw new AiException("The page image couldn't be converted for OCR.");

        ct.ThrowIfCancellationRequested();

        var api = Native.TessBaseAPICreate();
        if (api == IntPtr.Zero)
        {
            throw new AiException("Tesseract couldn't be started.");
        }

        try
        {
            if (Native.TessBaseAPIInit3(api, TessdataDirectory, Language) != 0)
            {
                throw new AiException($"Tesseract couldn't load the English language data from {TessdataDirectory}.");
            }

            Native.TessBaseAPISetPageSegMode(api, Native.PsmAuto);

            // The bitmap stays alive (and its pixels pinned) until the using block ends, after the text is read.
            Native.TessBaseAPISetImage(api, rgba.GetPixels(), rgba.Width, rgba.Height, 4, rgba.RowBytes);
            Native.TessBaseAPISetSourceResolution(api, 300); // Scans default to 300 dpi; stops Tesseract guessing.

            var textPtr = Native.TessBaseAPIGetUTF8Text(api);
            if (textPtr == IntPtr.Zero)
            {
                throw new AiException("Tesseract couldn't read the page.");
            }

            try
            {
                return (Marshal.PtrToStringUTF8(textPtr) ?? "").Trim();
            }
            finally
            {
                Native.TessDeleteText(textPtr);
            }
        }
        finally
        {
            Native.TessBaseAPIEnd(api);
            Native.TessBaseAPIDelete(api);
        }
    }

    /* Finds the native library. The bundled copy is loaded by full path; on Windows its leptonica
       dependency is loaded first so the loader can satisfy tesseract55.dll's import by name. */
    private static IntPtr Resolve(string libraryName, System.Reflection.Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (libraryName != Native.LibraryName)
        {
            return IntPtr.Zero;
        }

        if (Directory.Exists(NativeDirectory))
        {
            if (OperatingSystem.IsWindows())
            {
                foreach (var dependency in Directory.EnumerateFiles(NativeDirectory, "leptonica*.dll"))
                {
                    NativeLibrary.TryLoad(dependency, out _);
                }
            }

            var pattern = OperatingSystem.IsWindows() ? "tesseract*.dll"
                : OperatingSystem.IsMacOS() ? "libtesseract*.dylib"
                : "libtesseract.so*";
            foreach (var candidate in Directory.EnumerateFiles(NativeDirectory, pattern).Order(StringComparer.Ordinal))
            {
                if (NativeLibrary.TryLoad(candidate, out var handle))
                {
                    _librarySource = "bundled";
                    return handle;
                }
            }
        }

        // Fall back to a system-wide install, for development builds without the bundled files.
        string[] systemNames = OperatingSystem.IsWindows() ? ["tesseract55.dll", "tesseract.dll"]
            : OperatingSystem.IsMacOS() ? ["libtesseract.5.dylib", "/opt/homebrew/lib/libtesseract.5.dylib", "/usr/local/lib/libtesseract.5.dylib"]
            : ["libtesseract.so.5", "libtesseract.so"];
        foreach (var name in systemNames)
        {
            if (NativeLibrary.TryLoad(name, out var handle))
            {
                _librarySource = "installed on this computer";
                return handle;
            }
        }

        return IntPtr.Zero;
    }

    private static string Shorten(string message) => message.Length > 200 ? message[..200] + "…" : message;

    // The handful of C API functions needed. Names and signatures are stable across Tesseract 4 and 5.
    private static class Native
    {
        public const string LibraryName = "tesseract";
        public const int PsmAuto = 3;

        [DllImport(LibraryName)] public static extern IntPtr TessVersion();
        [DllImport(LibraryName)] public static extern IntPtr TessBaseAPICreate();
        [DllImport(LibraryName)] public static extern void TessBaseAPIDelete(IntPtr handle);
        [DllImport(LibraryName)] public static extern void TessBaseAPIEnd(IntPtr handle);
        [DllImport(LibraryName, CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
        public static extern int TessBaseAPIInit3(IntPtr handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string datapath, [MarshalAs(UnmanagedType.LPUTF8Str)] string language);
        [DllImport(LibraryName)] public static extern void TessBaseAPISetPageSegMode(IntPtr handle, int mode);
        [DllImport(LibraryName)] public static extern void TessBaseAPISetImage(IntPtr handle, IntPtr imagedata, int width, int height, int bytesPerPixel, int bytesPerLine);
        [DllImport(LibraryName)] public static extern void TessBaseAPISetSourceResolution(IntPtr handle, int ppi);
        [DllImport(LibraryName)] public static extern IntPtr TessBaseAPIGetUTF8Text(IntPtr handle);
        [DllImport(LibraryName)] public static extern void TessDeleteText(IntPtr text);
    }
}
