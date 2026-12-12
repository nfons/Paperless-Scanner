using System.Runtime.CompilerServices;
using System.Threading.Channels;
using NAPS2.Images;
using NAPS2.Images.Skia;
using NAPS2.Scan;
using NAPS2.Scan.Exceptions;
using PaperlessScanner.Core.Models;

namespace PaperlessScanner.Core.Scanning;

/* Scanner access through NAPS2.Sdk. ... thank the gods for this:

https://github.com/cyanfish/naps2
*/

public sealed class Naps2ScannerService : IScannerService, IDisposable
{
    private const int JpegQuality = 90;

    private readonly ScanningContext _context = new(new SkiaImageContext());
    private readonly Dictionary<string, ScanDevice> _knownDevices = new();
    private readonly object _gate = new();

    private static IReadOnlyList<(Driver Driver, string Label)> PlatformDrivers
    {
        get
        {
            if (OperatingSystem.IsWindows())
            {
                return [(Driver.Wia, "WIA"), (Driver.Escl, "AirScan")];
            }

            if (OperatingSystem.IsMacOS())
            {
                /* NAPS2.Sdk from NuGet only seem to work with airscan. idk why, dont ask me why. too lazy to solve beyond it working */
                return [(Driver.Escl, "AirScan")];
            }

            return [(Driver.Sane, "SANE"), (Driver.Escl, "AirScan")];
        }
    }

    public async IAsyncEnumerable<ScannerDevice> FindDevicesAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        var channel = Channel.CreateUnbounded<ScannerDevice>();
        var failures = new List<Exception>();
        var seen = new HashSet<string>();
        var drivers = PlatformDrivers;

        var searches = drivers.Select(entry => Task.Run(async () =>
        {
            try
            {
                var controller = new ScanController(_context);
                await foreach (var device in controller.GetDevices(entry.Driver, ct).ConfigureAwait(false))
                {
                    var id = $"{entry.Driver}:{device.ID}";
                    lock (_gate)
                    {
                        _knownDevices[id] = device;
                        // dedupe dupes list it once per search.
                        if (!seen.Add(id))
                        {
                            continue;
                        }
                    }

                    await channel.Writer.WriteAsync(new ScannerDevice(id, device.Name, entry.Label), ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                // One driver being unavailable  shouldnt hide all.
                lock (failures)
                {
                    failures.Add(ex);
                }
            }
        }, ct)).ToArray();

        _ = Task.WhenAll(searches).ContinueWith(_ => channel.Writer.TryComplete(), TaskScheduler.Default);

        var found = 0;
        await foreach (var device in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            found++;
            yield return device;
        }

        ct.ThrowIfCancellationRequested();
        if (found == 0 && failures.Count == drivers.Count)
        {
            throw new ScannerException($"Couldn't search for scanners: {failures[0].Message}", failures[0]);
        }
    }

    public async IAsyncEnumerable<ScannedPage> ScanAsync(ScanRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        ScanDevice? device;
        lock (_gate)
        {
            _knownDevices.TryGetValue(request.Device.Id, out device);
        }

        if (device is null)
        {
            throw new ScannerException($"{request.Device.Name} is no longer available. Refresh the scanner list and try again.");
        }

        var options = new ScanOptions
        {
            Device = device,
            Driver = device.Driver,
            PaperSource = request.Source switch
            {
                ScanSource.Flatbed => PaperSource.Flatbed,
                ScanSource.Feeder => PaperSource.Feeder,
                ScanSource.Duplex => PaperSource.Duplex,
                _ => PaperSource.Auto,
            },
            Dpi = request.Dpi,
            BitDepth = request.ColorMode switch
            {
                ScanColorMode.Grayscale => BitDepth.Grayscale,
                ScanColorMode.BlackAndWhite => BitDepth.BlackAndWhite,
                _ => BitDepth.Color,
            },
            PageSize = request.PaperSize switch
            {
                ScanPaperSize.A4 => PageSize.A4,
                ScanPaperSize.Legal => PageSize.Legal,
                _ => PageSize.Letter,
            },
            Quality = JpegQuality,
        };

        var controller = new ScanController(_context);
        await using var pages = controller.Scan(options, ct).GetAsyncEnumerator(ct);
        while (true)
        {
            ScannedPage page;
            try
            {
                if (!await pages.MoveNextAsync().ConfigureAwait(false))
                {
                    break;
                }

                using var image = pages.Current;
                using var stream = image.SaveToMemoryStream(ImageFileFormat.Jpeg, new ImageSaveOptions { Quality = JpegQuality });
                page = new ScannedPage(stream.ToArray());
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw Translate(ex, request);
            }

            yield return page;
        }
    }

    public void Dispose() => _context.Dispose();

    private static ScannerException Translate(Exception ex, ScanRequest request)
    {
        var name = request.Device.Name;
        var message = ex switch
        {
            DeviceFeederEmptyException => "The document feeder is empty. Load your pages, or switch the source to Flatbed.",
            NoFeederSupportException => $"{name} has no document feeder. Switch the source to Flatbed.",
            NoDuplexSupportException => $"{name} can't scan both sides. Switch the source to Feeder or Flatbed.",
            DeviceOfflineException or DeviceNotFoundException => $"{name} isn't responding. Check that it is switched on and connected.",
            DeviceBusyException => $"{name} is busy. Wait for it to finish and try again.",
            DeviceWarmingUpException => $"{name} is still warming up. Try again in a moment.",
            DevicePaperJamException => $"{name} reports a paper jam.",
            DeviceCoverOpenException => $"{name} reports that its cover is open.",
            DeviceCommunicationException => $"Lost the connection to {name}. Check the cable or network and try again.",
            DriverNotSupportedException => $"{request.Device.Connection} scanning isn't available on this computer.",
            ScanDriverException => $"The scan failed: {ex.Message}",
            _ => $"The scan failed: {ex.Message}",
        };
        return new ScannerException(message, ex);
    }
}
