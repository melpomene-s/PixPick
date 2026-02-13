using System.Threading.Channels;
using PixPick.Modules.FileScan;
using PixPick.Modules.Imaging;

namespace PixPick.Modules.Histogram;

public sealed class HistogramEngine : IDisposable
{
    private readonly IRawHistogramSource _rawHistogramSource;
    private readonly Channel<HistogramRequest> _requests;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _worker;

    public event Action<HistogramResult>? HistogramReady;

    public HistogramEngine(IRawHistogramSource rawHistogramSource)
    {
        _rawHistogramSource = rawHistogramSource;
        _requests = Channel.CreateUnbounded<HistogramRequest>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });
        _worker = Task.Run(WorkLoopAsync, _cts.Token);
    }

    public void Request(HistogramRequest request)
    {
        _requests.Writer.TryWrite(request);
    }

    public void Dispose()
    {
        _cts.Cancel();
        _requests.Writer.TryComplete();

        try
        {
            _worker.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // ignored
        }

        _cts.Dispose();
    }

    private async Task WorkLoopAsync()
    {
        while (await _requests.Reader.WaitToReadAsync(_cts.Token))
        {
            if (!_requests.Reader.TryRead(out var request))
            {
                continue;
            }

            while (_requests.Reader.TryRead(out var newer))
            {
                request = newer;
            }

            HistogramData jpegHistogram;
            try
            {
                jpegHistogram = HistogramComputer.FromPixels(request.JpegPixels);
            }
            catch
            {
                continue;
            }

            HistogramData? rawHistogram = null;
            var hasRaw = !string.IsNullOrWhiteSpace(request.Entry.RawPath);
            if (hasRaw)
            {
                HistogramReady?.Invoke(new HistogramResult
                {
                    Index = request.Index,
                    Generation = request.Generation,
                    JpegHistogram = jpegHistogram,
                    RawHistogram = null,
                    RawStatus = RawHistogramStatus.Loading
                });

                rawHistogram = await _rawHistogramSource.TryGetRawHistogramAsync(request.Entry.RawPath!, _cts.Token);
                HistogramReady?.Invoke(new HistogramResult
                {
                    Index = request.Index,
                    Generation = request.Generation,
                    JpegHistogram = jpegHistogram,
                    RawHistogram = rawHistogram,
                    RawStatus = rawHistogram is null ? RawHistogramStatus.Failed : RawHistogramStatus.Ready
                });
                continue;
            }

            HistogramReady?.Invoke(new HistogramResult
            {
                Index = request.Index,
                Generation = request.Generation,
                JpegHistogram = jpegHistogram,
                RawHistogram = rawHistogram,
                RawStatus = RawHistogramStatus.None
            });
        }
    }
}

public sealed class HistogramRequest
{
    public required int Index { get; init; }
    public required long Generation { get; init; }
    public required PhotoIndexEntry Entry { get; init; }
    public required HistogramPixelBuffer JpegPixels { get; init; }
}

