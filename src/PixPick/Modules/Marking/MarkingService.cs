using System.Collections.Concurrent;
using System.Threading.Channels;
using PixPick.Modules.FileScan;

namespace PixPick.Modules.Marking;

public sealed class MarkingService : IDisposable
{
    private readonly ConcurrentDictionary<string, PhotoMarkState> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly JpegExifXmpRatingService _jpegRatingService = new();
    private readonly XmpSidecarWriter _xmpWriter = new();
    private readonly Channel<RatingWriteRequest> _writeQueue = Channel.CreateUnbounded<RatingWriteRequest>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false
    });
    private readonly Task _writeWorker;

    public MarkingService()
    {
        _writeWorker = Task.Run(WriteLoopAsync);
    }

    public PhotoMarkState GetState(PhotoIndexEntry entry)
    {
        return _states.GetOrAdd(entry.JpegPath, _ => new PhotoMarkState());
    }

    public bool TryGetState(PhotoIndexEntry entry, out PhotoMarkState state)
    {
        return _states.TryGetValue(entry.JpegPath, out state!);
    }

    public void ClearStates()
    {
        _states.Clear();
    }

    public void ApplyLoadedState(PhotoIndexEntry entry, int? rating, bool rejected, bool autoRejectedBySkip)
    {
        var state = GetState(entry);
        lock (state)
        {
            state.Rating = rating is > 0 ? MathCompat.Clamp(rating.Value, 1, 5) : null;
            state.Rejected = rejected;
            state.AutoRejectedBySkip = autoRejectedBySkip;
        }
    }

    public bool IsReviewed(PhotoIndexEntry entry)
    {
        return TryGetState(entry, out var state) && (state.Rejected || state.Rating is not null);
    }

    public void SetAutoSkipReject(PhotoIndexEntry entry)
    {
        var state = GetState(entry);
        lock (state)
        {
            state.Rating = null;
            state.Rejected = true;
            state.AutoRejectedBySkip = true;
        }
    }

    public bool UndoAutoSkipReject(PhotoIndexEntry entry)
    {
        if (!TryGetState(entry, out var state) || !state.AutoRejectedBySkip)
        {
            return false;
        }

        lock (state)
        {
            state.Rating = null;
            state.Rejected = false;
            state.AutoRejectedBySkip = false;
        }

        return true;
    }

    public void SetRating(PhotoIndexEntry entry, int rating)
    {
        var stars = MathCompat.Clamp(rating, 1, 5);
        var state = GetState(entry);
        lock (state)
        {
            state.Rating = stars;
            state.Rejected = false;
            state.AutoRejectedBySkip = false;
        }
        EnqueueWrite(entry, stars);
    }

    public void SetPick(PhotoIndexEntry entry)
    {
        var state = GetState(entry);
        lock (state)
        {
            state.Rating = 3;
            state.Rejected = false;
            state.AutoRejectedBySkip = false;
        }
        EnqueueWrite(entry, 3);
    }

    public void SetReject(PhotoIndexEntry entry)
    {
        var state = GetState(entry);
        lock (state)
        {
            state.Rating = null;
            state.Rejected = true;
            state.AutoRejectedBySkip = false;
        }
    }

    public void Dispose()
    {
        _writeQueue.Writer.TryComplete();
        try
        {
            _writeWorker.Wait(TimeSpan.FromSeconds(3));
        }
        catch
        {
            // ignored
        }
        _xmpWriter.Dispose();
    }

    private void EnqueueWrite(PhotoIndexEntry entry, int rating)
    {
        _writeQueue.Writer.TryWrite(new RatingWriteRequest(entry.JpegPath, entry.RawPath, rating));
    }

    private async Task WriteLoopAsync()
    {
        while (await _writeQueue.Reader.WaitToReadAsync())
        {
            if (!_writeQueue.Reader.TryRead(out var request))
            {
                continue;
            }

            var latest = new Dictionary<string, RatingWriteRequest>(StringComparer.OrdinalIgnoreCase)
            {
                [request.JpegPath] = request
            };

            while (_writeQueue.Reader.TryRead(out var newer))
            {
                latest[newer.JpegPath] = newer;
            }

            foreach (var item in latest.Values)
            {
                try
                {
                    _jpegRatingService.TryWriteRating(item.JpegPath, item.Rating);
                    if (item.Rating > 0 && !string.IsNullOrWhiteSpace(item.RawPath))
                    {
                        _xmpWriter.QueueWrite(item.RawPath, item.Rating);
                    }
                }
                catch
                {
                    // ignored
                }
            }
        }
    }

    private readonly record struct RatingWriteRequest(string JpegPath, string? RawPath, int Rating);
}


