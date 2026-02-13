namespace PixPick.Modules.Pipeline;

public sealed class PipelineMetrics
{
    public required DateTime TimestampUtc { get; init; }
    public required int CurrentIndex { get; init; }
    public required int ScheduledIndex { get; init; }
    public required int CacheCount { get; init; }
    public required int L1DecodedCount { get; init; }
    public required int L2EncodedCount { get; init; }
    public required int PlaceholderCount { get; init; }
    public required int L1Capacity { get; init; }
    public required int MemoryLoadPercent { get; init; }
    public required int IoQueued { get; init; }
    public required int DecodeQueued { get; init; }
    public required long IoReadCount { get; init; }
    public required long DecodeStarted { get; init; }
    public required long DecodeCompleted { get; init; }
    public required long DecodeDroppedStale { get; init; }
    public required long DecodeTotalMs { get; init; }
    public required long CacheHit { get; init; }
    public required long CacheMiss { get; init; }
}

