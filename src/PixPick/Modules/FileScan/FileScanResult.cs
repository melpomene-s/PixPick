namespace PixPick.Modules.FileScan;

public sealed class FileScanResult
{
    public required IReadOnlyList<PhotoIndexEntry> Entries { get; init; }
    public required int TotalFileCount { get; init; }
    public required int JpegCount { get; init; }
    public required int RawCount { get; init; }
    public required int PairedCount { get; init; }
}

