using PaperlessScanner.Core.Models;

namespace PaperlessScanner.Core.Scanning;

/* Id: unique across connection types.
   Name: as reported by the device.
   Connection: how the app reaches it, e.g. "WIA" or "AirScan". */
public sealed record ScannerDevice(string Id, string Name, string Connection)
{
    public string DisplayName => $"{Name}  ·  {Connection}";
}

public sealed record ScanRequest(
    ScannerDevice Device,
    ScanSource Source,
    int Dpi,
    ScanColorMode ColorMode,
    ScanPaperSize PaperSize);

// One scanned sheet side, held as an encoded JPEG.
public sealed record ScannedPage(byte[] Jpeg);

// An error whose message is safe to show to the user as-is.
public sealed class ScannerException(string message, Exception? inner = null) : Exception(message, inner);

public interface IScannerService
{
    // Streams scanners as they are discovered; network devices can take a few seconds to answer.
    IAsyncEnumerable<ScannerDevice> FindDevicesAsync(CancellationToken ct = default);

    // Streams pages as they come off the scanner. Completes when the feeder is empty or the flatbed pass is done.
    IAsyncEnumerable<ScannedPage> ScanAsync(ScanRequest request, CancellationToken ct = default);
}

public interface IPageTools
{
    Task ExportPdfAsync(IReadOnlyList<byte[]> jpegPages, string path, CancellationToken ct = default);

    // Returns the JPEG rotated 90° clockwise.
    byte[] RotateClockwise(byte[] jpeg);

    // Returns a JPEG no larger than maxSide pixels on its longest side, for sending to an AI model.
    byte[] Downscale(byte[] image, int maxSide);
}
