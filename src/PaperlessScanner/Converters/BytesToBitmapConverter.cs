using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media.Imaging;

namespace PaperlessScanner.Converters;

/* Turns image bytes into a bitmap. Pass a width as the converter parameter
   to decode a thumbnail instead. */
public sealed class BytesToBitmapConverter : IValueConverter
{
    public static BytesToBitmapConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not byte[] { Length: > 0 } bytes)
        {
            return null;
        }

        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            return parameter is string text && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var width)
                ? Bitmap.DecodeToWidth(stream, width)
                : new Bitmap(stream);
        }
        catch (Exception)
        {
            // An undecodable image simply shows as empty rather than taking the window down.
            return null;
        }
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
