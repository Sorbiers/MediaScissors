using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AudioCutter;

public static class FrameIndexRenderer
{
    public static double[] SelectTimes(double[] frames, double start, IndexOptions options)
    {
        if (frames.Length == 0) throw new InvalidOperationException("There are no video frames in this segment.");
        return options.Offsets.Select(offset =>
        {
            var position = Array.BinarySearch(frames, start + offset);
            if (position < 0) position = ~position;
            return frames[Math.Min(position, frames.Length - 1)];
        }).ToArray();
    }

    public static async Task SaveAsync(string source, string path, double start, double[] frames, IndexOptions options, CancellationToken cancellation, IProgress<int>? progress = null)
    {
        var times = SelectTimes(frames, start, options);
        var bitmaps = new List<BitmapSource>();
        foreach (var time in times)
        {
            cancellation.ThrowIfCancellationRequested();
            var bytes = await AudioTools.ReadVideoFramePngAsync(source, Math.Max(0, time - .000002), cancellation);
            if (bytes.Length == 0) throw new InvalidOperationException("Could not extract a selected video frame.");
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.DecodePixelWidth = options.TileWidth; image.StreamSource = stream; image.EndInit(); image.Freeze();
            if (bitmaps.Count == 0)
            {
                var estimatedTileHeight = Math.Max(1, (int)Math.Ceiling(options.TileWidth * (double)image.PixelHeight / image.PixelWidth));
                var estimatedCols = Math.Min(options.Columns, times.Length);
                var estimatedRows = (times.Length + estimatedCols - 1) / estimatedCols;
                var estimatedWidth = (long)estimatedCols * (options.TileWidth + 8) + 8;
                var estimatedHeight = (long)estimatedRows * (estimatedTileHeight + (options.ShowLabels ? 24 : 0) + 8) + 8;
                if (estimatedWidth > 16000 || estimatedHeight > 16000 || estimatedWidth * estimatedHeight > 64000000) throw new InvalidOperationException("The index image is too large. Reduce the number of pictures or tile size.");
            }
            bitmaps.Add(image);
            progress?.Report(bitmaps.Count);
        }
        var tileHeight = Math.Max(1, (int)Math.Ceiling(options.TileWidth * (double)bitmaps[0].PixelHeight / bitmaps[0].PixelWidth));
        const int padding = 8;
        var labelHeight = options.ShowLabels ? 24 : 0;
        var cols = Math.Min(options.Columns, times.Length);
        var rows = (times.Length + cols - 1) / cols;
        var width = checked(cols * (options.TileWidth + padding) + padding);
        var height = checked(rows * (tileHeight + labelHeight + padding) + padding);
        if (width > 16000 || height > 16000 || (long)width * height > 64000000) throw new InvalidOperationException("The index image is too large. Reduce the number of pictures or tile size.");
        cancellation.ThrowIfCancellationRequested();
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(17, 20, 24)), null, new Rect(0, 0, width, height));
            for (var i = 0; i < times.Length; i++)
            {
                var x = padding + (i % cols) * (options.TileWidth + padding);
                var y = padding + (i / cols) * (tileHeight + labelHeight + padding);
                dc.DrawImage(bitmaps[i], new Rect(x, y, options.TileWidth, tileHeight));
                if (options.ShowLabels)
                {
                    var text = new FormattedText(TimeFormat.Short(Math.Max(0, times[i] - start)), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 13, Brushes.White, 1);
                    dc.DrawText(text, new Point(x + 2, y + tileHeight + 2));
                }
            }
        }
        var result = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        result.Render(drawing);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(result));
        var temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".audio-cutter-{Guid.NewGuid():N}.png");
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) encoder.Save(output);
            cancellation.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: true);
        }
        finally { try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
