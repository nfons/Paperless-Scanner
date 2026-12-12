using NAPS2.Images;
using NAPS2.Images.Skia;
using NAPS2.ImportExport;
using NAPS2.Pdf;
using NAPS2.Scan;
using SkiaSharp;

namespace PaperlessScanner.Core.Scanning;

// Image and PDF helpers that work on encoded page bytes, independent of any scanner.
public sealed class PageTools : IPageTools, IDisposable
{
    private const int JpegQuality = 90;

    private readonly ScanningContext _context = new(new SkiaImageContext());

    public async Task ExportPdfAsync(IReadOnlyList<byte[]> jpegPages, string path, CancellationToken ct = default)
    {
        if (jpegPages.Count == 0)
        {
            throw new InvalidOperationException("There are no pages to export.");
        }

        var importer = new ImageImporter(_context);
        var images = new List<ProcessedImage>();
        try
        {
            foreach (var jpeg in jpegPages)
            {
                ct.ThrowIfCancellationRequested();
                using var stream = new MemoryStream(jpeg, writable: false);
                await foreach (var image in importer.Import(stream).WithCancellation(ct).ConfigureAwait(false))
                {
                    images.Add(image);
                }
            }

            var exported = await new PdfExporter(_context).Export(path, images).ConfigureAwait(false);
            if (!exported)
            {
                throw new IOException("The PDF couldn't be written.");
            }
        }
        finally
        {
            foreach (var image in images)
            {
                image.Dispose();
            }
        }
    }

    public byte[] RotateClockwise(byte[] jpeg)
    {
        using var source = Decode(jpeg);
        using var rotated = new SKBitmap(source.Height, source.Width);
        using (var canvas = new SKCanvas(rotated))
        {
            canvas.Translate(rotated.Width, 0);
            canvas.RotateDegrees(90);
            using var sourceImage = SKImage.FromBitmap(source);
            canvas.DrawImage(sourceImage, 0, 0, SKSamplingOptions.Default);
        }

        return Encode(rotated);
    }

    public byte[] Downscale(byte[] image, int maxSide)
    {
        using var source = Decode(image);
        var longest = Math.Max(source.Width, source.Height);
        if (longest <= maxSide)
        {
            return Encode(source);
        }

        var scale = (double)maxSide / longest;
        var info = new SKImageInfo(
            Math.Max(1, (int)Math.Round(source.Width * scale)),
            Math.Max(1, (int)Math.Round(source.Height * scale)));
        using var resized = source.Resize(info, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
                            ?? throw new InvalidOperationException("The page image couldn't be resized.");
        return Encode(resized, quality: 85);
    }

    public void Dispose() => _context.Dispose();

    private static SKBitmap Decode(byte[] bytes) =>
        SKBitmap.Decode(bytes) ?? throw new InvalidOperationException("The page image couldn't be read.");

    private static byte[] Encode(SKBitmap bitmap, int quality = JpegQuality)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality);
        return data.ToArray();
    }
}
