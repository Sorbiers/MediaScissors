using System.IO;

namespace AudioCutter;

public static class BatchExport
{
    public sealed record Item(string FileName, double Start, double End, AudioTools.TrackTags? Tags = null, bool CoverArt = false);
    public sealed record VideoItem(string FileName, double Start, double End);

    public sealed class BatchExportException(int savedCount, string target, Exception innerException)
        : Exception($"Could not save {Path.GetFileName(target)}: {innerException.Message}", innerException)
    {
        public int SavedCount { get; } = savedCount;
        public string Target { get; } = target;
    }

    public static async Task<IReadOnlyList<string>> SaveAsync(string input, string folder, IReadOnlyList<Item> items,
        string bitrate, int? sampleRate, Action<int, int, string>? progress = null)
    {
        var saved = new List<string>();
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var fileName = ReserveName(folder, item.FileName, reserved);
            var target = Path.Combine(folder, fileName);
            progress?.Invoke(i + 1, items.Count, fileName);
            try
            {
                await AudioTools.ExportMp3Async(input, target, item.Start, item.End, bitrate, sampleRate, overwrite: false, tags: item.Tags, coverArt: item.CoverArt);
                saved.Add(target);
            }
            catch (Exception exception) { throw new BatchExportException(saved.Count, target, exception); }
        }
        return saved;
    }

    public static async Task<IReadOnlyList<string>> SaveVideosAsync(string input, string folder, IReadOnlyList<VideoItem> items,
        Action<int, int, string>? progress = null)
    {
        var saved = new List<string>();
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var fileName = ReserveName(folder, item.FileName, reserved);
            var target = Path.Combine(folder, fileName);
            progress?.Invoke(i + 1, items.Count, fileName);
            try
            {
                await AudioTools.ExportVideoAsync(input, target, item.Start, item.End, new AudioTools.VideoExportOptions(Overwrite: false));
                saved.Add(target);
            }
            catch (Exception exception) { throw new BatchExportException(saved.Count, target, exception); }
        }
        return saved;
    }

    private static string ReserveName(string folder, string requested, HashSet<string> reserved)
    {
        var stem = Path.GetFileNameWithoutExtension(requested);
        var extension = Path.GetExtension(requested);
        var name = requested;
        for (var suffix = 2; reserved.Contains(name) || Path.Exists(Path.Combine(folder, name)); suffix++)
            name = $"{stem}_{suffix:000}{extension}";
        reserved.Add(name);
        return name;
    }
}
