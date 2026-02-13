using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Channels;
using System.Windows.Media.Imaging;
using PixPick.Modules.FileScan;
using PixPick.Modules.Imaging;

namespace PixPick.Modules.Pipeline;

public sealed class StreamingImagePipeline : IDisposable
{
    private const int L1Back = 2;
    private const int L1Ahead = 2;
    private const int L2Back = 10;
    private const int L2Ahead = 20;
    private const int ThumbBack = 20;
    private const int ThumbAhead = 50;

    private const int L1Capacity = L1Back + L1Ahead + 1;
    private const int ThumbnailSize = 256;

    private readonly IReadOnlyList<PhotoIndexEntry> _entries;
    private readonly IJpegDecoder _jpegDecoder;
    private readonly IWindowsThumbnailService _thumbnailService;

    private readonly Channel<NavigationRequest> _navigationChannel;
    private readonly Channel<DecodeRequest> _priorityChannel;
    private readonly Channel<DecodeRequest> _thumbnailChannel;
    private readonly Channel<DecodeRequest> _l2DecodeChannel;
    private readonly Channel<DecodeRequest> _l1BuildChannel;

    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _workers = [];
    private readonly object _lock = new();

    // L1：已构建好的显示帧缓存（可直接给 UI 显示）。
    private readonly Dictionary<int, BitmapSource> _l1FrameCache = [];
    private readonly Dictionary<int, long> _l1Lru = [];

    // L2：完整分辨率解码位图缓存（不直接等同于 UI 帧缓存）。
    private readonly Dictionary<int, BitmapSource> _l2DecodedCache = [];

    // 缩略图缓存：用于快速占位，避免翻页时黑屏。
    private readonly Dictionary<int, BitmapSource> _thumbnailCache = [];

    private readonly Dictionary<int, long> _thumbnailQueued = [];
    private readonly Dictionary<int, long> _l2DecodeQueued = [];
    private readonly Dictionary<int, long> _l1BuildQueued = [];
    private readonly HashSet<int> _l2DecodeInProgress = [];

    private int _currentIndex;
    private int _scheduledIndex = -1;
    private int _lastDirection = 1;
    private long _navigationVersion;
    private long _l1LruTick;

    private long _ioReadCount;
    private long _decodeStarted;
    private long _decodeCompleted;
    private long _decodeDroppedStale;
    private long _decodeTotalMs;
    private long _cacheHit;
    private long _cacheMiss;

    public event Action<int, BitmapSource, ImageQuality>? FrameReady;

    public StreamingImagePipeline(
        IReadOnlyList<PhotoIndexEntry> entries,
        IJpegDecoder jpegDecoder,
        IWindowsThumbnailService? thumbnailService = null)
    {
        _entries = entries;
        _jpegDecoder = jpegDecoder;
        _thumbnailService = thumbnailService ?? new WindowsThumbnailCacheService();

        _navigationChannel = Channel.CreateBounded<NavigationRequest>(new BoundedChannelOptions(256)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });

        _priorityChannel = Channel.CreateBounded<DecodeRequest>(new BoundedChannelOptions(128)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });

        _thumbnailChannel = Channel.CreateBounded<DecodeRequest>(new BoundedChannelOptions(2048)
        {
            SingleReader = false,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });

        _l2DecodeChannel = Channel.CreateBounded<DecodeRequest>(new BoundedChannelOptions(2048)
        {
            SingleReader = false,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });

        _l1BuildChannel = Channel.CreateBounded<DecodeRequest>(new BoundedChannelOptions(1024)
        {
            SingleReader = false,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });

        _workers.Add(Task.Run(SchedulerLoopAsync, _cts.Token));
        _workers.Add(Task.Run(PriorityLoopAsync, _cts.Token));
        _workers.Add(Task.Run(ThumbnailLoopAsync, _cts.Token));

        var l2Workers = MathCompat.Clamp(Environment.ProcessorCount / 4, 1, 2);
        for (var i = 0; i < l2Workers; i++)
        {
            _workers.Add(Task.Run(L2DecodeLoopAsync, _cts.Token));
        }

        var l1Workers = MathCompat.Clamp(Environment.ProcessorCount / 6, 1, 2);
        for (var i = 0; i < l1Workers; i++)
        {
            _workers.Add(Task.Run(L1BuildLoopAsync, _cts.Token));
        }
    }

    public int Count => _entries.Count;

    public PipelineMetrics GetMetricsSnapshot()
    {
        lock (_lock)
        {
            return new PipelineMetrics
            {
                TimestampUtc = DateTime.UtcNow,
                CurrentIndex = _currentIndex,
                ScheduledIndex = _scheduledIndex,
                CacheCount = _l1FrameCache.Count,
                L1DecodedCount = _l1FrameCache.Count,
                L2EncodedCount = _l2DecodedCache.Count,
                PlaceholderCount = _thumbnailCache.Count,
                L1Capacity = L1Capacity,
                MemoryLoadPercent = 0,
                IoQueued = _thumbnailQueued.Count,
                DecodeQueued = _l2DecodeQueued.Count + _l1BuildQueued.Count,
                IoReadCount = Interlocked.Read(ref _ioReadCount),
                DecodeStarted = Interlocked.Read(ref _decodeStarted),
                DecodeCompleted = Interlocked.Read(ref _decodeCompleted),
                DecodeDroppedStale = Interlocked.Read(ref _decodeDroppedStale),
                DecodeTotalMs = Interlocked.Read(ref _decodeTotalMs),
                CacheHit = Interlocked.Read(ref _cacheHit),
                CacheMiss = Interlocked.Read(ref _cacheMiss)
            };
        }
    }

    public void NavigateTo(int index, int direction, TimeSpan elapsedSinceLastNavigation)
    {
        _ = elapsedSinceLastNavigation;

        if (_entries.Count == 0 || index < 0 || index >= _entries.Count)
        {
            return;
        }

        var normalizedDirection = direction == 0 ? _lastDirection : Math.Sign(direction);
        if (normalizedDirection == 0)
        {
            normalizedDirection = 1;
        }

        long navigationVersion;
        lock (_lock)
        {
            _currentIndex = index;
            _lastDirection = normalizedDirection;
            _navigationVersion++;
            navigationVersion = _navigationVersion;
        }

        KickPriorityDecode(index, navigationVersion);
        _navigationChannel.Writer.TryWrite(new NavigationRequest(index, normalizedDirection, navigationVersion));
    }

    public bool TryGetFrame(int index, ImageQuality preferredQuality, out BitmapSource? frame)
    {
        lock (_lock)
        {
            if (preferredQuality == ImageQuality.High)
            {
                if (_l1FrameCache.TryGetValue(index, out frame))
                {
                    TouchL1Unsafe(index);
                    Interlocked.Increment(ref _cacheHit);
                    return true;
                }

                frame = null;
                Interlocked.Increment(ref _cacheMiss);
                return false;
            }

            if (_thumbnailCache.TryGetValue(index, out frame))
            {
                Interlocked.Increment(ref _cacheHit);
                return true;
            }

            if (_l2DecodedCache.TryGetValue(index, out frame))
            {
                Interlocked.Increment(ref _cacheHit);
                return true;
            }
        }

        frame = null;
        Interlocked.Increment(ref _cacheMiss);
        return false;
    }

    public void Dispose()
    {
        _cts.Cancel();

        _navigationChannel.Writer.TryComplete();
        _priorityChannel.Writer.TryComplete();
        _thumbnailChannel.Writer.TryComplete();
        _l2DecodeChannel.Writer.TryComplete();
        _l1BuildChannel.Writer.TryComplete();

        try
        {
            Task.WaitAll(_workers.ToArray(), TimeSpan.FromSeconds(2));
        }
        catch
        {
            // ignored
        }

        _cts.Dispose();
    }

    private void KickPriorityDecode(int index, long version)
    {
        if (index < 0 || index >= _entries.Count)
        {
            return;
        }

        _priorityChannel.Writer.TryWrite(new DecodeRequest(index, version));
    }

    private async Task PriorityLoopAsync()
    {
        try
        {
            while (await _priorityChannel.Reader.WaitToReadAsync(_cts.Token))
            {
                if (!_priorityChannel.Reader.TryRead(out var request))
                {
                    continue;
                }

                while (_priorityChannel.Reader.TryRead(out var newer))
                {
                    request = newer;
                }

                PriorityDecodeCurrent(request, _cts.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // expected
        }
    }

    private void PriorityDecodeCurrent(DecodeRequest request, CancellationToken token)
    {
        var ownsDecode = false;
        var forceDecode = false;
        try
        {
            token.ThrowIfCancellationRequested();
            var index = request.Index;
            if (!IsCurrentNavigationVersion(request.Version))
            {
                return;
            }

            BitmapSource? frameReadyNow = null;
            lock (_lock)
            {
                if (_l1FrameCache.TryGetValue(index, out frameReadyNow))
                {
                    TouchL1Unsafe(index);
                }
            }

            if (frameReadyNow is not null)
            {
                if (!token.IsCancellationRequested && IsCurrentIndex(index))
                {
                    FrameReady?.Invoke(index, frameReadyNow, ImageQuality.High);
                }
                return;
            }

            BitmapSource? lowFrame = null;
            lock (_lock)
            {
                _thumbnailCache.TryGetValue(index, out lowFrame);
            }

            if (lowFrame is not null && !token.IsCancellationRequested && IsCurrentIndex(index))
            {
                var canRaiseLow = false;
                lock (_lock)
                {
                    canRaiseLow = !_l1FrameCache.ContainsKey(index);
                }

                if (canRaiseLow)
                {
                    FrameReady?.Invoke(index, lowFrame, ImageQuality.Low);
                }
            }

            BitmapSource? source;
            lock (_lock)
            {
                _l2DecodedCache.TryGetValue(index, out source);
                if (source is null && !_l2DecodeInProgress.Contains(index))
                {
                    _l2DecodeInProgress.Add(index);
                    ownsDecode = true;
                }
            }

            // 当前图必须最高优先级；如果后台正在解码同一张，先短等，再必要时接管，避免前台卡住。
            if (source is null && !ownsDecode)
            {
                source = TryWaitForL2Decode(index, request.Version, token, 40);
            }

            if (source is null && !ownsDecode)
            {
                forceDecode = true;
            }

            if (source is null && (ownsDecode || forceDecode))
            {
                Interlocked.Increment(ref _decodeStarted);
                var sw = Stopwatch.StartNew();
                try
                {
                    source = _jpegDecoder.DecodeJpeg(_entries[index].JpegPath, 0);
                }
                catch
                {
                    source = null;
                }

                sw.Stop();
                Interlocked.Add(ref _decodeTotalMs, sw.ElapsedMilliseconds);

                if (source is null)
                {
                    return;
                }

                Interlocked.Increment(ref _decodeCompleted);
            }

            token.ThrowIfCancellationRequested();
            if (source is null)
            {
                return;
            }

            var frameBuffer = BuildFrameBuffer(source);

            var shouldRaise = false;
            lock (_lock)
            {
                if (!IsCurrentNavigationVersionUnsafe(request.Version))
                {
                    return;
                }

                _l2DecodedCache[index] = source;
                _l1FrameCache[index] = frameBuffer;
                RemoveQueued(_l2DecodeQueued, index);
                RemoveQueued(_l1BuildQueued, index);
                TouchL1Unsafe(index);
                PruneL1Unsafe(_currentIndex);
                shouldRaise = index == _currentIndex;
            }

            if (!token.IsCancellationRequested && shouldRaise)
            {
                FrameReady?.Invoke(index, frameBuffer, ImageQuality.High);
            }
        }
        catch (OperationCanceledException)
        {
            // expected
        }
        finally
        {
            if (ownsDecode)
            {
                lock (_lock)
                {
                    _l2DecodeInProgress.Remove(request.Index);
                }
            }
        }
    }

    private bool IsCurrentIndex(int index)
    {
        lock (_lock)
        {
            return _currentIndex == index;
        }
    }

    private bool IsCurrentNavigationVersion(long version)
    {
        lock (_lock)
        {
            return IsCurrentNavigationVersionUnsafe(version);
        }
    }

    private bool IsCurrentNavigationVersionUnsafe(long version)
    {
        return version == _navigationVersion;
    }

    private static void RemoveQueued(Dictionary<int, long> queuedMap, int index)
    {
        queuedMap.Remove(index);
    }

    private static void RemoveQueuedOutsideWindow(Dictionary<int, long> queuedMap, int min, int max)
    {
        if (queuedMap.Count == 0)
        {
            return;
        }

        var keys = queuedMap.Keys.ToArray();
        foreach (var key in keys)
        {
            if (key < min || key > max)
            {
                queuedMap.Remove(key);
            }
        }
    }

    private BitmapSource? TryWaitForL2Decode(int index, long version, CancellationToken token, int waitMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < waitMs)
        {
            token.ThrowIfCancellationRequested();

            lock (_lock)
            {
                if (!IsCurrentNavigationVersionUnsafe(version))
                {
                    return null;
                }

                if (_l2DecodedCache.TryGetValue(index, out var cached))
                {
                    return cached;
                }

                if (!_l2DecodeInProgress.Contains(index))
                {
                    return null;
                }
            }

            Thread.Sleep(5);
        }

        lock (_lock)
        {
            _l2DecodedCache.TryGetValue(index, out var cached);
            return cached;
        }
    }

    private async Task SchedulerLoopAsync()
    {
        try
        {
            while (await _navigationChannel.Reader.WaitToReadAsync(_cts.Token))
            {
                if (!_navigationChannel.Reader.TryRead(out var nav))
                {
                    continue;
                }

                while (_navigationChannel.Reader.TryRead(out var newer))
                {
                    nav = newer;
                }

                lock (_lock)
                {
                    _currentIndex = nav.Index;
                    _lastDirection = nav.Direction;
                    _scheduledIndex = nav.Index;
                    if (nav.Version > _navigationVersion)
                    {
                        _navigationVersion = nav.Version;
                    }
                }

                ScheduleThumbnails(nav.Index, nav.Direction, nav.Version);
                ScheduleL2(nav.Index, nav.Direction, nav.Version);
                ScheduleL1(nav.Index, nav.Direction, nav.Version);
                PruneCaches(nav.Index);
            }
        }
        catch (OperationCanceledException)
        {
            // expected
        }
    }

    private void ScheduleL1(int center, int direction, long version)
    {
        foreach (var idx in EnumeratePriorityIndices(center, L1Back, L1Ahead, direction))
        {
            QueueL1Build(idx, version);
        }
    }

    private void ScheduleL2(int center, int direction, long version)
    {
        foreach (var idx in EnumeratePriorityIndices(center, L2Back, L2Ahead, direction))
        {
            QueueL2Decode(idx, version);
        }
    }

    private void ScheduleThumbnails(int center, int direction, long version)
    {
        foreach (var idx in EnumeratePriorityIndices(center, ThumbBack, ThumbAhead, direction))
        {
            QueueThumbnail(idx, version);
        }
    }

    private IEnumerable<int> EnumeratePriorityIndices(int center, int back, int ahead, int direction)
    {
        _ = direction;

        if (_entries.Count == 0)
        {
            yield break;
        }

        var min = Math.Max(0, center - back);
        var max = Math.Min(_entries.Count - 1, center + ahead);
        var used = new HashSet<int>();

        if (center >= min && center <= max && used.Add(center))
        {
            yield return center;
        }

        // 体验优先顺序：
        // 1) 当前图
        // 2) 后方图（index +）
        // 3) 前方图（index -）
        for (var step = 1; step <= ahead; step++)
        {
            var after = center + step;
            if (after >= min && after <= max && used.Add(after))
            {
                yield return after;
            }
        }

        for (var step = 1; step <= back; step++)
        {
            var before = center - step;
            if (before >= min && before <= max && used.Add(before))
            {
                yield return before;
            }
        }
    }

    private void QueueThumbnail(int index, long version)
    {
        lock (_lock)
        {
            if (_thumbnailCache.ContainsKey(index))
            {
                return;
            }

            if (_thumbnailQueued.ContainsKey(index))
            {
                return;
            }

            _thumbnailQueued[index] = version;
        }

        _thumbnailChannel.Writer.TryWrite(new DecodeRequest(index, version));
    }

    private void QueueL2Decode(int index, long version)
    {
        lock (_lock)
        {
            if (_l2DecodedCache.ContainsKey(index))
            {
                return;
            }

            if (_l2DecodeQueued.ContainsKey(index))
            {
                return;
            }

            _l2DecodeQueued[index] = version;
        }

        _l2DecodeChannel.Writer.TryWrite(new DecodeRequest(index, version));
    }

    private void QueueL1Build(int index, long version)
    {
        lock (_lock)
        {
            if (_l1FrameCache.ContainsKey(index))
            {
                TouchL1Unsafe(index);
                return;
            }

            if (_l1BuildQueued.ContainsKey(index))
            {
                return;
            }

            _l1BuildQueued[index] = version;
        }

        _l1BuildChannel.Writer.TryWrite(new DecodeRequest(index, version));
    }

    private async Task ThumbnailLoopAsync()
    {
        try
        {
            while (await _thumbnailChannel.Reader.WaitToReadAsync(_cts.Token))
            {
                while (_thumbnailChannel.Reader.TryRead(out var request))
                {
                    ProcessThumbnail(request);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // expected
        }
    }

    private void ProcessThumbnail(DecodeRequest request)
    {
        var index = request.Index;

        if (!IsInThumbWindow(index))
        {
            Interlocked.Increment(ref _decodeDroppedStale);
            lock (_lock)
            {
                RemoveQueued(_thumbnailQueued, index);
            }
            return;
        }

        BitmapSource? bitmap;
        try
        {
            bitmap = _thumbnailService.TryGetThumbnail(_entries[index].JpegPath, ThumbnailSize)
                ?? _jpegDecoder.DecodeJpeg(_entries[index].JpegPath, ThumbnailSize);
        }
        catch
        {
            bitmap = null;
        }

        if (bitmap is null)
        {
            lock (_lock)
            {
                RemoveQueued(_thumbnailQueued, index);
            }
            return;
        }

        Interlocked.Increment(ref _ioReadCount);

        var raiseLow = false;
        lock (_lock)
        {
            _thumbnailCache[index] = bitmap;
            RemoveQueued(_thumbnailQueued, index);
            raiseLow = index == _currentIndex && !_l1FrameCache.ContainsKey(index);
        }

        if (raiseLow)
        {
            FrameReady?.Invoke(index, bitmap, ImageQuality.Low);
        }
    }

    private async Task L2DecodeLoopAsync()
    {
        try
        {
            while (await _l2DecodeChannel.Reader.WaitToReadAsync(_cts.Token))
            {
                while (_l2DecodeChannel.Reader.TryRead(out var request))
                {
                    ProcessL2Decode(request);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // expected
        }
    }

    private void ProcessL2Decode(DecodeRequest request)
    {
        var index = request.Index;

        if (!IsInL2Window(index))
        {
            Interlocked.Increment(ref _decodeDroppedStale);
            lock (_lock)
            {
                RemoveQueued(_l2DecodeQueued, index);
            }
            return;
        }

        lock (_lock)
        {
            if (_l2DecodedCache.ContainsKey(index))
            {
                RemoveQueued(_l2DecodeQueued, index);
                return;
            }

            if (_l2DecodeInProgress.Contains(index))
            {
                RemoveQueued(_l2DecodeQueued, index);
                return;
            }

            _l2DecodeInProgress.Add(index);
        }

        try
        {
            Interlocked.Increment(ref _decodeStarted);
            var sw = Stopwatch.StartNew();

            BitmapSource? bitmap;
            try
            {
                bitmap = _jpegDecoder.DecodeJpeg(_entries[index].JpegPath, 0);
            }
            catch
            {
                bitmap = null;
            }

            sw.Stop();
            Interlocked.Add(ref _decodeTotalMs, sw.ElapsedMilliseconds);

            if (bitmap is null)
            {
                lock (_lock)
                {
                    RemoveQueued(_l2DecodeQueued, index);
                }
                return;
            }

            Interlocked.Increment(ref _decodeCompleted);

            lock (_lock)
            {
                _l2DecodedCache[index] = bitmap;
                RemoveQueued(_l2DecodeQueued, index);
            }

            QueueL1Build(index, request.Version);
        }
        finally
        {
            lock (_lock)
            {
                _l2DecodeInProgress.Remove(index);
            }
        }
    }

    private async Task L1BuildLoopAsync()
    {
        try
        {
            while (await _l1BuildChannel.Reader.WaitToReadAsync(_cts.Token))
            {
                while (_l1BuildChannel.Reader.TryRead(out var request))
                {
                    ProcessL1Build(request);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // expected
        }
    }

    private void ProcessL1Build(DecodeRequest request)
    {
        var index = request.Index;

        if (!IsInL1Window(index))
        {
            Interlocked.Increment(ref _decodeDroppedStale);
            lock (_lock)
            {
                RemoveQueued(_l1BuildQueued, index);
            }
            return;
        }

        lock (_lock)
        {
            if (_l1FrameCache.ContainsKey(index))
            {
                RemoveQueued(_l1BuildQueued, index);
                return;
            }
        }

        BitmapSource? source;
        var ownsDecode = false;
        try
        {
            lock (_lock)
            {
                _l2DecodedCache.TryGetValue(index, out source);
                if (source is null && !_l2DecodeInProgress.Contains(index))
                {
                    _l2DecodeInProgress.Add(index);
                    ownsDecode = true;
                }
            }

            if (source is null && !ownsDecode)
            {
                source = TryWaitForL2Decode(index, request.Version, _cts.Token, 120);
            }

            if (source is null && !ownsDecode)
            {
                lock (_lock)
                {
                    _l2DecodedCache.TryGetValue(index, out source);
                    if (source is null && !_l2DecodeInProgress.Contains(index))
                    {
                        _l2DecodeInProgress.Add(index);
                        ownsDecode = true;
                    }
                }
            }

            if (source is null && ownsDecode)
            {
                Interlocked.Increment(ref _decodeStarted);
                var sw = Stopwatch.StartNew();
                try
                {
                    source = _jpegDecoder.DecodeJpeg(_entries[index].JpegPath, 0);
                }
                catch
                {
                    source = null;
                }

                sw.Stop();
                Interlocked.Add(ref _decodeTotalMs, sw.ElapsedMilliseconds);

                if (source is null)
                {
                    lock (_lock)
                    {
                        RemoveQueued(_l1BuildQueued, index);
                    }
                    return;
                }

                Interlocked.Increment(ref _decodeCompleted);

                lock (_lock)
                {
                    _l2DecodedCache[index] = source;
                }
            }

            if (source is null)
            {
                lock (_lock)
                {
                    RemoveQueued(_l1BuildQueued, index);
                }
                return;
            }

            var frameBuffer = BuildFrameBuffer(source);

            var raiseHigh = false;
            lock (_lock)
            {
                _l1FrameCache[index] = frameBuffer;
                TouchL1Unsafe(index);
                RemoveQueued(_l1BuildQueued, index);

                PruneL1Unsafe(_currentIndex);
                raiseHigh = index == _currentIndex;
            }

            if (raiseHigh)
            {
                FrameReady?.Invoke(index, frameBuffer, ImageQuality.High);
            }
        }
        finally
        {
            if (ownsDecode)
            {
                lock (_lock)
                {
                    _l2DecodeInProgress.Remove(index);
                }
            }
        }
    }

    private void PruneCaches(int center)
    {
        lock (_lock)
        {
            PruneL1Unsafe(center);

            var minL2 = Math.Max(0, center - L2Back);
            var maxL2 = Math.Min(_entries.Count - 1, center + L2Ahead);
            var l2Keys = _l2DecodedCache.Keys.ToArray();
            foreach (var key in l2Keys)
            {
                if (key < minL2 || key > maxL2)
                {
                    _l2DecodedCache.Remove(key);
                }
            }

            var minThumb = Math.Max(0, center - ThumbBack);
            var maxThumb = Math.Min(_entries.Count - 1, center + ThumbAhead);
            var thumbKeys = _thumbnailCache.Keys.ToArray();
            foreach (var key in thumbKeys)
            {
                if (key < minThumb || key > maxThumb)
                {
                    _thumbnailCache.Remove(key);
                }
            }

            RemoveQueuedOutsideWindow(_thumbnailQueued, minThumb, maxThumb);
            RemoveQueuedOutsideWindow(_l2DecodeQueued, minL2, maxL2);

            var minL1 = Math.Max(0, center - L1Back);
            var maxL1 = Math.Min(_entries.Count - 1, center + L1Ahead);
            RemoveQueuedOutsideWindow(_l1BuildQueued, minL1, maxL1);
        }
    }

    private bool IsInThumbWindow(int index)
    {
        lock (_lock)
        {
            var min = Math.Max(0, _currentIndex - ThumbBack);
            var max = Math.Min(_entries.Count - 1, _currentIndex + ThumbAhead);
            return index >= min && index <= max;
        }
    }

    private bool IsInL2Window(int index)
    {
        lock (_lock)
        {
            var min = Math.Max(0, _currentIndex - L2Back);
            var max = Math.Min(_entries.Count - 1, _currentIndex + L2Ahead);
            return index >= min && index <= max;
        }
    }

    private bool IsInL1Window(int index)
    {
        lock (_lock)
        {
            var min = Math.Max(0, _currentIndex - L1Back);
            var max = Math.Min(_entries.Count - 1, _currentIndex + L1Ahead);
            return index >= min && index <= max;
        }
    }

    private void PruneL1Unsafe(int center)
    {
        var min = Math.Max(0, center - L1Back);
        var max = Math.Min(_entries.Count - 1, center + L1Ahead);

        var keys = _l1FrameCache.Keys.ToArray();
        foreach (var key in keys)
        {
            if (key < min || key > max)
            {
                _l1FrameCache.Remove(key);
                _l1Lru.Remove(key);
            }
        }

        while (_l1FrameCache.Count > L1Capacity)
        {
            var candidate = _l1Lru.OrderBy(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault();
            if (!_l1FrameCache.ContainsKey(candidate))
            {
                break;
            }

            _l1FrameCache.Remove(candidate);
            _l1Lru.Remove(candidate);
        }
    }

    private void TouchL1Unsafe(int index)
    {
        _l1LruTick++;
        _l1Lru[index] = _l1LruTick;
    }

    private static BitmapSource BuildFrameBuffer(BitmapSource source)
    {
        var clone = source.Clone();
        clone.Freeze();
        return clone;
    }

    private readonly record struct NavigationRequest(int Index, int Direction, long Version);
    private readonly record struct DecodeRequest(int Index, long Version);
}



