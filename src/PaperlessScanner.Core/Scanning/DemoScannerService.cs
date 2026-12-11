using System.Runtime.CompilerServices;
using PaperlessScanner.Core.Models;
using SkiaSharp;

namespace PaperlessScanner.Core.Scanning;


/* A fake scanner service that generates demo pages instead of talking to a real scanner...I want to use this largely for macos testing
  sucked having to use a real scanner for testing, and I don't have one hooked up to my mac. */
 */
public sealed class DemoScannerService : IScannerService
{
    private int _documentNumber;

    public async IAsyncEnumerable<ScannerDevice> FindDevicesAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        await Task.Delay(400, ct).ConfigureAwait(false);
        yield return new ScannerDevice("demo:flatbed", "Demo Scanner 3000", "Demo");
        await Task.Delay(600, ct).ConfigureAwait(false);
        yield return new ScannerDevice("demo:network", "Office MFP (network)", "Demo");
    }

    public async IAsyncEnumerable<ScannedPage> ScanAsync(ScanRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var pageCount = request.Source is ScanSource.Feeder or ScanSource.Duplex ? 3 : 1;
        var document = Interlocked.Increment(ref _documentNumber);
        for (var page = 1; page <= pageCount; page++)
        {
            await Task.Delay(900, ct).ConfigureAwait(false);
            yield return new ScannedPage(DrawPage(document, page, pageCount, request.ColorMode));
        }
    }

/* its all fake shit yo! */
    private static byte[] DrawPage(int document, int page, int pageCount, ScanColorMode colorMode)
    {
        const int width = 1240;
        const int height = 1754;
        var accent = colorMode == ScanColorMode.Color ? new SKColor(0x1F, 0x6F, 0xEB) : new SKColor(0x33, 0x33, 0x33);

        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            using var ink = new SKPaint { Color = new SKColor(0x22, 0x22, 0x22), IsAntialias = true };
            using var faint = new SKPaint { Color = new SKColor(0xC9, 0xCD, 0xD4), IsAntialias = true };
            using var brand = new SKPaint { Color = accent, IsAntialias = true };
            using var heading = new SKFont(SKTypeface.Default, 54);
            using var body = new SKFont(SKTypeface.Default, 30);

            canvas.DrawRect(0, 0, width, 26, brand);
            canvas.DrawText("Northwind Energy", 110, 170, SKTextAlign.Left, heading, brand);
            canvas.DrawText($"Invoice {2026000 + document}", 110, 250, SKTextAlign.Left, body, ink);
            canvas.DrawText("Statement date: 2026-11-28", 110, 296, SKTextAlign.Left, body, ink);
            canvas.DrawText($"Page {page} of {pageCount}", width - 110, 250, SKTextAlign.Right, body, ink);

            // Grey bars standing in for paragraphs of text.
            var y = 400f;
            var random = new Random(document * 31 + page);
            for (var line = 0; line < 26; line++)
            {
                var lineWidth = line % 6 == 5 ? 380 : 780 + random.Next(240);
                canvas.DrawRoundRect(110, y, lineWidth, 16, 8, 8, faint);
                y += line % 6 == 5 ? 78 : 42;
            }

            canvas.DrawText("Amount due: $84.20", 110, height - 150, SKTextAlign.Left, heading, ink);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 88);
        return data.ToArray();
    }
}
