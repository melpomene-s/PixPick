using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PixPick.Modules.Imaging;

namespace PixPick.Modules.Histogram;

public sealed class HistogramData
{
    public int[] Luma { get; } = new int[256];

    public void NormalizeInPlace()
    {
        var max = Math.Max(1, Luma.Max());
        for (var i = 0; i < 256; i++)
        {
            Luma[i] = (int)(Luma[i] * 100.0 / max);
        }
    }
}

public sealed class HistogramPixelBuffer
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required int Stride { get; init; }
    public required byte[] Pixels { get; init; }
}

public sealed class HistogramResult
{
    public required int Index { get; init; }
    public required long Generation { get; init; }
    public required HistogramData JpegHistogram { get; init; }
    public HistogramData? RawHistogram { get; init; }
    public RawHistogramStatus RawStatus { get; init; } = RawHistogramStatus.None;
    public bool HasRaw => RawHistogram is not null;
}

public enum RawHistogramStatus
{
    None = 0,
    Loading = 1,
    Ready = 2,
    Failed = 3
}

public static class HistogramComputer
{
    public static HistogramPixelBuffer CapturePixels(BitmapSource source)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        converted.Freeze();

        var stride = converted.PixelWidth * 4;
        var buffer = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(buffer, stride, 0);

        return new HistogramPixelBuffer
        {
            Width = converted.PixelWidth,
            Height = converted.PixelHeight,
            Stride = stride,
            Pixels = buffer
        };
    }

    public static HistogramData FromPixels(HistogramPixelBuffer pixelBuffer)
    {
        var histogram = new HistogramData();
        for (var y = 0; y < pixelBuffer.Height; y++)
        {
            var rowStart = y * pixelBuffer.Stride;
            for (var x = 0; x < pixelBuffer.Width; x++)
            {
                var offset = rowStart + x * 4;
                var b = pixelBuffer.Pixels[offset];
                var g = pixelBuffer.Pixels[offset + 1];
                var r = pixelBuffer.Pixels[offset + 2];

                var luma = (int)(0.299 * r + 0.587 * g + 0.114 * b);
                histogram.Luma[MathCompat.Clamp(luma, 0, 255)]++;
            }
        }

        histogram.NormalizeInPlace();
        return histogram;
    }

    public static HistogramData FromBitmap(BitmapSource source)
    {
        return FromPixels(CapturePixels(source));
    }

    public static HistogramData FromJpegFile(string jpegPath)
    {
        var decoder = new WicJpegDecoder();
        var bitmap = decoder.DecodeJpeg(jpegPath, 1200);
        return FromBitmap(bitmap);
    }
}


