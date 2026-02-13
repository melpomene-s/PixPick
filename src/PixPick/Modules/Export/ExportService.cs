using System.IO;
using PixPick.Modules.FileScan;
using PixPick.Modules.Marking;

namespace PixPick.Modules.Export;

public sealed class ExportService
{
    public Task<ExportResult> ExportAsync(
        IReadOnlyList<PhotoIndexEntry> entries,
        Func<PhotoIndexEntry, PhotoMarkState> getState,
        int minRating,
        bool move,
        string outputDirectory,
        CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            Directory.CreateDirectory(outputDirectory);

            var exported = 0;
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var state = getState(entry);
                if (state.Rejected || state.Rating is null || state.Rating < minRating)
                {
                    continue;
                }

                CopyOrMove(entry.JpegPath, Path.Combine(outputDirectory, Path.GetFileName(entry.JpegPath)), move);

                if (!string.IsNullOrWhiteSpace(entry.RawPath) && File.Exists(entry.RawPath))
                {
                    CopyOrMove(entry.RawPath, Path.Combine(outputDirectory, Path.GetFileName(entry.RawPath)), move);

                    var rawXmp = Path.ChangeExtension(entry.RawPath, ".xmp");
                    if (File.Exists(rawXmp))
                    {
                        CopyOrMove(rawXmp, Path.Combine(outputDirectory, Path.GetFileName(rawXmp)), move);
                    }
                }

                exported++;
            }

            return new ExportResult
            {
                OutputDirectory = outputDirectory,
                ExportedCount = exported,
                MoveMode = move
            };
        }, cancellationToken);
    }

    private static void CopyOrMove(string source, string destination, bool move)
    {
        if (move)
        {
            if (File.Exists(destination))
            {
                File.Delete(destination);
            }

            File.Move(source, destination);
            return;
        }

        File.Copy(source, destination, true);
    }
}

public sealed class ExportResult
{
    public required string OutputDirectory { get; init; }
    public required int ExportedCount { get; init; }
    public required bool MoveMode { get; init; }
}

