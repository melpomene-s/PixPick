using System.IO;
using System.Windows.Media.Imaging;

namespace PixPick.Modules.Marking;

public sealed class JpegExifXmpRatingService
{
    private static readonly string[] XmpRatingQueries =
    [
        "/xmp/xmp:Rating"
    ];

    private static readonly string[] XmpRatingPercentQueries =
    [
        "/xmp/MicrosoftPhoto:RatingPercent"
    ];

    private static readonly string[] LegacyXmpMicrosoftRatingQueries =
    [
        "/xmp/MicrosoftPhoto:Rating"
    ];

    private static readonly string[] ExifRatingQueries =
    [
        "/app1/ifd/{ushort=18246}",
        "/app1/ifd/exif:{uint=18246}"
    ];

    private static readonly string[] ExifRatingPercentQueries =
    [
        "/app1/ifd/{ushort=18249}",
        "/app1/ifd/exif:{uint=18249}"
    ];

    public bool TryWriteRating(string jpegPath, int? rating)
    {
        if (string.IsNullOrWhiteSpace(jpegPath) || !File.Exists(jpegPath))
        {
            return false;
        }

        if (TryWriteInPlace(jpegPath, rating))
        {
            return true;
        }

        return TryWriteByReencode(jpegPath, rating);
    }

    private bool TryWriteInPlace(string jpegPath, int? rating)
    {
        try
        {
            using var stream = new FileStream(jpegPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
            if (decoder.Frames.Count == 0)
            {
                return false;
            }

            var frame = decoder.Frames[0];
            var writer = frame.CreateInPlaceBitmapMetadataWriter();
            if (writer is null)
            {
                return false;
            }

            ApplyRatingToInPlaceWriter(writer, rating);
            if (!writer.TrySave())
            {
                return false;
            }
        }
        catch
        {
            return false;
        }

        return ValidateWritten(jpegPath, rating);
    }

    private bool TryWriteByReencode(string jpegPath, int? rating)
    {
        var tempPath = jpegPath + ".ratingtmp.jpg";
        try
        {
            using var input = new FileStream(jpegPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0)
            {
                return false;
            }

            var frame = decoder.Frames[0];
            var metadata = (frame.Metadata as BitmapMetadata)?.Clone() as BitmapMetadata ?? new BitmapMetadata("jpg");
            ApplyRatingToMetadata(metadata, rating);

            var encoder = new JpegBitmapEncoder
            {
                QualityLevel = 100
            };
            encoder.Frames.Add(BitmapFrame.Create(frame, frame.Thumbnail, metadata, frame.ColorContexts));

            using (var output = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                encoder.Save(output);
            }

            File.Copy(tempPath, jpegPath, true);
        }
        catch
        {
            return false;
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // ignored
            }
        }

        return ValidateWritten(jpegPath, rating);
    }

    private static bool ValidateWritten(string jpegPath, int? rating)
    {
        try
        {
            using var stream = new FileStream(jpegPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0)
            {
                return false;
            }

            var metadata = decoder.Frames[0].Metadata as BitmapMetadata;
            if (metadata is null)
            {
                return rating is null;
            }

            if (rating is > 0)
            {
                var stars = MathCompat.Clamp(rating.Value, 1, 5);
                var percent = StarsToPercent(stars);

                return QueryEqualsAny(metadata, XmpRatingQueries, stars) &&
                       QueryEqualsAny(metadata, XmpRatingPercentQueries, percent) &&
                       QueryEqualsAny(metadata, ExifRatingQueries, stars) &&
                       QueryEqualsAny(metadata, ExifRatingPercentQueries, percent);
            }

            return !QueryExistsAny(metadata, XmpRatingQueries) &&
                   !QueryExistsAny(metadata, XmpRatingPercentQueries) &&
                   !QueryExistsAny(metadata, ExifRatingQueries) &&
                   !QueryExistsAny(metadata, ExifRatingPercentQueries);
        }
        catch
        {
            return false;
        }
    }

    private static void ApplyRatingToInPlaceWriter(InPlaceBitmapMetadataWriter writer, int? rating)
    {
        if (rating is > 0)
        {
            var stars = MathCompat.Clamp(rating.Value, 1, 5);
            var percent = StarsToPercent(stars);

            foreach (var query in ExifRatingQueries)
            {
                TrySetQuery(writer, query, (ushort)stars);
            }

            foreach (var query in ExifRatingPercentQueries)
            {
                TrySetQuery(writer, query, (ushort)percent);
            }

            foreach (var query in XmpRatingQueries)
            {
                TrySetQuery(writer, query, stars.ToString());
            }

            foreach (var query in XmpRatingPercentQueries)
            {
                TrySetQuery(writer, query, percent.ToString());
            }

            foreach (var query in LegacyXmpMicrosoftRatingQueries)
            {
                TryRemoveQuery(writer, query);
            }
        }
        else
        {
            foreach (var query in ExifRatingQueries)
            {
                TryRemoveQuery(writer, query);
            }

            foreach (var query in ExifRatingPercentQueries)
            {
                TryRemoveQuery(writer, query);
            }

            foreach (var query in XmpRatingQueries)
            {
                TryRemoveQuery(writer, query);
            }

            foreach (var query in XmpRatingPercentQueries)
            {
                TryRemoveQuery(writer, query);
            }

            foreach (var query in LegacyXmpMicrosoftRatingQueries)
            {
                TryRemoveQuery(writer, query);
            }
        }
    }

    private static void ApplyRatingToMetadata(BitmapMetadata metadata, int? rating)
    {
        if (rating is > 0)
        {
            var stars = MathCompat.Clamp(rating.Value, 1, 5);
            var percent = StarsToPercent(stars);

            foreach (var query in ExifRatingQueries)
            {
                TrySetQuery(metadata, query, (ushort)stars);
            }

            foreach (var query in ExifRatingPercentQueries)
            {
                TrySetQuery(metadata, query, (ushort)percent);
            }

            foreach (var query in XmpRatingQueries)
            {
                TrySetQuery(metadata, query, stars.ToString());
            }

            foreach (var query in XmpRatingPercentQueries)
            {
                TrySetQuery(metadata, query, percent.ToString());
            }

            foreach (var query in LegacyXmpMicrosoftRatingQueries)
            {
                TryRemoveQuery(metadata, query);
            }
        }
        else
        {
            foreach (var query in ExifRatingQueries)
            {
                TryRemoveQuery(metadata, query);
            }

            foreach (var query in ExifRatingPercentQueries)
            {
                TryRemoveQuery(metadata, query);
            }

            foreach (var query in XmpRatingQueries)
            {
                TryRemoveQuery(metadata, query);
            }

            foreach (var query in XmpRatingPercentQueries)
            {
                TryRemoveQuery(metadata, query);
            }

            foreach (var query in LegacyXmpMicrosoftRatingQueries)
            {
                TryRemoveQuery(metadata, query);
            }
        }
    }

    private static bool QueryExistsAny(BitmapMetadata metadata, IEnumerable<string> queries)
    {
        foreach (var query in queries)
        {
            if (metadata.ContainsQuery(query))
            {
                return true;
            }
        }

        return false;
    }

    private static bool QueryEqualsAny(BitmapMetadata metadata, IEnumerable<string> queries, int expected)
    {
        foreach (var query in queries)
        {
            if (!metadata.ContainsQuery(query))
            {
                continue;
            }

            object? raw;
            try
            {
                raw = metadata.GetQuery(query);
            }
            catch
            {
                continue;
            }

            if (raw is null)
            {
                continue;
            }

            if (TryConvertInt(raw, out var value) && value == expected)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryConvertInt(object raw, out int value)
    {
        switch (raw)
        {
            case ushort us:
                value = us;
                return true;
            case short s:
                value = s;
                return true;
            case uint ui:
                value = unchecked((int)ui);
                return true;
            case int i:
                value = i;
                return true;
            default:
                return int.TryParse(raw.ToString(), out value);
        }
    }

    private static void TrySetQuery(InPlaceBitmapMetadataWriter writer, string query, object value)
    {
        try
        {
            writer.SetQuery(query, value);
        }
        catch
        {
            // ignored
        }
    }

    private static void TryRemoveQuery(InPlaceBitmapMetadataWriter writer, string query)
    {
        try
        {
            writer.RemoveQuery(query);
        }
        catch
        {
            // ignored
        }
    }

    private static void TrySetQuery(BitmapMetadata metadata, string query, object value)
    {
        try
        {
            metadata.SetQuery(query, value);
        }
        catch
        {
            // ignored
        }
    }

    private static void TryRemoveQuery(BitmapMetadata metadata, string query)
    {
        try
        {
            metadata.RemoveQuery(query);
        }
        catch
        {
            // ignored
        }
    }

    private static int StarsToPercent(int stars)
    {
        return stars switch
        {
            <= 0 => 0,
            1 => 1,
            2 => 25,
            3 => 50,
            4 => 75,
            _ => 99
        };
    }
}


