using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PixPick.Modules.Imaging;

public interface IJpegDecoder
{
    BitmapSource DecodeJpeg(string path, int targetLongSide);
    BitmapSource DecodeJpeg(byte[] encodedBytes, int targetLongSide);
}

public sealed class WicJpegDecoder : IJpegDecoder
{
    public BitmapSource DecodeJpeg(string path, int targetLongSide)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return DecodeJpeg(stream, targetLongSide);
    }

    public BitmapSource DecodeJpeg(byte[] encodedBytes, int targetLongSide)
    {
        using var stream = new MemoryStream(encodedBytes, writable: false);
        return DecodeJpeg(stream, targetLongSide);
    }

    private static BitmapSource DecodeJpeg(Stream stream, int targetLongSide)
    {
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        BitmapSource source = frame;
        var orientation = ReadOrientation(frame.Metadata as BitmapMetadata);
        source = ApplyOrientation(source, orientation);

        if (targetLongSide > 0)
        {
            source = Resize(source, targetLongSide);
        }

        // Materialize pixels on decode thread to avoid deferred transform cost on UI thread,
        // especially for portrait images that require EXIF rotation.
        return MaterializeBgra32(source);
    }

    private static ushort ReadOrientation(BitmapMetadata? metadata)
    {
        try
        {
            if (metadata is null)
            {
                return 1;
            }

            var value = metadata.GetQuery("/app1/ifd/{ushort=274}");
            if (value is ushort orientation)
            {
                return orientation;
            }

            return 1;
        }
        catch
        {
            return 1;
        }
    }

    private static BitmapSource ApplyOrientation(BitmapSource source, ushort orientation)
    {
        if (orientation == 1)
        {
            return source;
        }

        Transform transform = orientation switch
        {
            3 => new RotateTransform(180),
            6 => new RotateTransform(90),
            8 => new RotateTransform(270),
            _ => Transform.Identity
        };

        if (transform == Transform.Identity)
        {
            return source;
        }

        var transformed = new TransformedBitmap(source, transform);
        transformed.Freeze();
        return transformed;
    }

    private static BitmapSource Resize(BitmapSource source, int targetLongSide)
    {
        var longSide = Math.Max(source.PixelWidth, source.PixelHeight);
        if (longSide <= targetLongSide)
        {
            return source;
        }

        var scale = (double)targetLongSide / longSide;
        var transform = new ScaleTransform(scale, scale);
        var resized = new TransformedBitmap(source, transform);
        resized.Freeze();
        return resized;
    }

    private static BitmapSource MaterializeBgra32(BitmapSource source)
    {
        var converted = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

        var stride = converted.PixelWidth * 4;
        var pixels = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);

        var materialized = BitmapSource.Create(
            converted.PixelWidth,
            converted.PixelHeight,
            converted.DpiX <= 0 ? 96 : converted.DpiX,
            converted.DpiY <= 0 ? 96 : converted.DpiY,
            PixelFormats.Bgra32,
            null,
            pixels,
            stride);
        materialized.Freeze();
        return materialized;
    }
}

