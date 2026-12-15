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

    private sealed class ItemProgress(IProgress<double>? progress, int index, int total) : IProgress<double>
    {
        public void Report(double value) => progress?.Report((index + Math.Clamp(value, 0, 1)) / total);
    }

    public static async Task<IReadOnlyList<string>> SaveProcessedAsync(string input, string folder, IReadOnlyList<Item> items,
        bool video, string bitrate, int? sampleRate, AudioTools.ExportTiming timing, CancellationToken cancellation,
        IProgress<double>? progress = null, Action<int, int, string>? current = null)
    {
        var saved = new List<string>();
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < items.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var item = items[i];
            var name = ReserveName(folder, video ? Path.ChangeExtension(item.FileName, ".mp4") : item.FileName, reserved);
            var target = Path.Combine(folder, name);
            current?.Invoke(i + 1, items.Count, name);
            try
            {
                await AudioTools.ExportMergedAsync(input, target, [new AudioTools.MediaRange(item.Start, item.End)], video,
                    bitrate, sampleRate, item.Tags, item.CoverArt, overwrite: false, cancellation, new ItemProgress(progress, i, items.Count), timing);
                saved.Add(target);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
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
