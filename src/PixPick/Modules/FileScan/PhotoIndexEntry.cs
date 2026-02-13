namespace PixPick.Modules.FileScan;

public sealed class PhotoIndexEntry
{
    public required int Index { get; init; }
    public required string BaseName { get; init; }
    public required string JpegPath { get; init; }
    public string? RawPath { get; init; }

    public bool HasRaw => !string.IsNullOrWhiteSpace(RawPath);
}

