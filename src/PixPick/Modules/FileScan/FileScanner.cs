using System.IO;

namespace PixPick.Modules.FileScan;

public sealed class FileScanner
{
    private static readonly string[] JpegExtensions = [".jpg", ".jpeg"];
    private static readonly string[] RawExtensions = [
        ".cr2", ".cr3", ".nef", ".arw", ".rw2", ".orf", ".raf", ".dng"
    ];

    public FileScanResult ScanFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            throw new ArgumentException("Folder path is empty.", nameof(folderPath));
        }

        if (!Directory.Exists(folderPath))
        {
            throw new DirectoryNotFoundException(folderPath);
        }

        var files = Directory.EnumerateFiles(folderPath, "*", SearchOption.TopDirectoryOnly)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var jpegMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var rawMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            var ext = Path.GetExtension(file);
            if (string.IsNullOrWhiteSpace(ext))
            {
                continue;
            }

            var baseName = Path.GetFileNameWithoutExtension(file);
            if (string.IsNullOrWhiteSpace(baseName))
            {
                continue;
            }

            if (JpegExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
            {
                if (!jpegMap.ContainsKey(baseName))
                {
                    jpegMap[baseName] = file;
                }
                continue;
            }

            if (RawExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
            {
                if (!rawMap.ContainsKey(baseName))
                {
                    rawMap[baseName] = file;
                }
            }
        }

        var sortedBaseNames = jpegMap.Keys.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();
        var entries = new List<PhotoIndexEntry>(sortedBaseNames.Count);
        var pairedCount = 0;

        for (var i = 0; i < sortedBaseNames.Count; i++)
        {
            var baseName = sortedBaseNames[i];
            rawMap.TryGetValue(baseName, out var rawPath);
            if (!string.IsNullOrWhiteSpace(rawPath))
            {
                pairedCount++;
            }

            entries.Add(new PhotoIndexEntry
            {
                Index = i,
                BaseName = baseName,
                JpegPath = jpegMap[baseName],
                RawPath = rawPath
            });
        }

        return new FileScanResult
        {
            Entries = entries,
            TotalFileCount = files.Count,
            JpegCount = jpegMap.Count,
            RawCount = rawMap.Count,
            PairedCount = pairedCount
        };
    }
}

