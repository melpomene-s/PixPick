using System.IO;
using System.Text.Json;
using PixPick.Modules.FileScan;
using PixPick.Modules.Marking;

namespace PixPick.Modules.Progress;

public sealed class ReviewProgressStore
{
    private const string ProgressFileName = ".imageviewer_progress.json";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public ReviewProgressSnapshot? Load(string folderPath)
    {
        var filePath = GetProgressFilePath(folderPath);
        if (!File.Exists(filePath))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(filePath);
            return JsonSerializer.Deserialize<ReviewProgressSnapshot>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public void Save(
        string folderPath,
        int currentIndex,
        IReadOnlyList<PhotoIndexEntry> entries,
        Func<PhotoIndexEntry, bool> tryGetState,
        Func<PhotoIndexEntry, PhotoMarkState> getState)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || entries.Count == 0)
        {
            return;
        }

        var snapshot = new ReviewProgressSnapshot
        {
            Version = 1,
            CurrentIndex = MathCompat.Clamp(currentIndex, 0, Math.Max(0, entries.Count - 1)),
            UpdatedUtc = DateTime.UtcNow,
            Marks = []
        };

        foreach (var entry in entries)
        {
            if (!tryGetState(entry))
            {
                continue;
            }

            var state = getState(entry);
            if (state.Rating is null && !state.Rejected)
            {
                continue;
            }

            snapshot.Marks.Add(new ReviewProgressItem
            {
                BaseName = entry.BaseName,
                Rating = state.Rating,
                Rejected = state.Rejected,
                AutoRejectedBySkip = state.AutoRejectedBySkip
            });
        }

        var filePath = GetProgressFilePath(folderPath);
        var tempPath = filePath + ".tmp";

        try
        {
            Directory.CreateDirectory(folderPath);
            var json = JsonSerializer.Serialize(snapshot, JsonOptions);
            File.WriteAllText(tempPath, json);
            File.Copy(tempPath, filePath, true);
        }
        catch
        {
            // ignored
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
    }

    public static string GetProgressFilePath(string folderPath)
    {
        return Path.Combine(folderPath, ProgressFileName);
    }
}

public sealed class ReviewProgressSnapshot
{
    public int Version { get; init; }
    public int CurrentIndex { get; init; }
    public DateTime UpdatedUtc { get; init; }
    public List<ReviewProgressItem> Marks { get; init; } = [];
}

public sealed class ReviewProgressItem
{
    public string BaseName { get; init; } = string.Empty;
    public int? Rating { get; init; }
    public bool Rejected { get; init; }
    public bool AutoRejectedBySkip { get; init; }
}


