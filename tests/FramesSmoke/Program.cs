using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AudioCutter;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length is < 3 or > 4) throw new ArgumentException("Provide a VFR video, a fresh output folder, a B-frame video, and optionally another source.");
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        void Wait(Task task)
        {
            var frame = new DispatcherFrame(); var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            var deadline = DateTime.UtcNow.AddSeconds(30);
            timer.Tick += (_, _) => { if (task.IsCompleted || DateTime.UtcNow > deadline) frame.Continue = false; };
            timer.Start(); Dispatcher.PushFrame(frame); timer.Stop();
            if (!task.IsCompleted) throw new TimeoutException("Frame test timed out.");
            task.GetAwaiter().GetResult();
        }
        var video = Path.GetFullPath(args[0]); var folder = Path.GetFullPath(args[1]);
        Directory.CreateDirectory(folder);
        var probe = AudioTools.GetVideoFrameTimesAsync(video, .25, 1.05, CancellationToken.None);
        Wait(probe);
        var frames = probe.Result;
        if (frames.Length != 3 || Math.Abs(frames[0] - .3) > .001 || Math.Abs(frames[1] - .6) > .001 || Math.Abs(frames[2] - .9) > .001)
            throw new Exception("Incorrect VFR frame timestamps: " + string.Join(", ", frames));
        var options = new IndexOptions([0, .25, .8], 2, 160, true);
        var chosen = FrameIndexRenderer.SelectTimes(frames, .25, options);
        if (!chosen.SequenceEqual(frames)) throw new Exception("Index selection did not follow real timestamps.");
        var index = Path.Combine(folder, "index.png");
        Wait(FrameIndexRenderer.SaveAsync(video, index, .25, frames, options, CancellationToken.None));
        using (var stream = File.OpenRead(index))
        {
            var image = new PngBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            if (image.PixelWidth != 344 || image.PixelHeight != 252) throw new Exception($"Unexpected index dimensions: {image.PixelWidth}x{image.PixelHeight}");
        }
        var framesFolder = Path.Combine(folder, "frames"); Directory.CreateDirectory(framesFolder);
        Wait(AudioTools.ExportAllVideoFramesAsync(video, framesFolder, .25, 1.05, CancellationToken.None));
        var exported = Directory.GetFiles(framesFolder, "frame_*.png").Order().ToArray();
        if (exported.Length != frames.Length) throw new Exception($"Expected {frames.Length} real VFR frames; exported {exported.Length}.");
        foreach (var path in exported)
        {
            using var input = File.OpenRead(path);
            var image = new PngBitmapDecoder(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            if (image.PixelWidth != 320 || image.PixelHeight != 180) throw new Exception("Export changed the source frame resolution.");
        }
        var before = File.ReadAllBytes(exported[0]);
        var rejected = false;
        try { Wait(AudioTools.ExportAllVideoFramesAsync(video, framesFolder, .25, 1.05, CancellationToken.None)); }
        catch (InvalidOperationException) { rejected = true; }
        if (!rejected || !before.SequenceEqual(File.ReadAllBytes(exported[0]))) throw new Exception("Existing frame content was not protected.");
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        try { Wait(AudioTools.GetVideoFrameTimesAsync(video, .25, 1.05, cancelled.Token)); throw new Exception("Cancellation was ignored."); }
        catch (OperationCanceledException) { }
        var bFrames = AudioTools.GetVideoFrameTimesAsync(args[2], 3, 5.2, CancellationToken.None);
        Wait(bFrames);
        if (bFrames.Result.Length != 53 || Math.Abs(bFrames.Result[^1] - 5.166667) > .00001)
            throw new Exception("B-frame segment lost the last frames: " + string.Join(", ", bFrames.Result.TakeLast(5)));
        var bFolder = Path.Combine(folder, "b_frames"); Directory.CreateDirectory(bFolder);
        Wait(AudioTools.ExportAllVideoFramesAsync(args[2], bFolder, 3, 5.2, CancellationToken.None));
        if (Directory.GetFiles(bFolder, "frame_*.png").Length != bFrames.Result.Length) throw new Exception("B-frame export count does not match the video timestamps.");
        if (args.Length == 4)
        {
            var realFrames = AudioTools.GetVideoFrameTimesAsync(args[3], .25, 1.05, CancellationToken.None); Wait(realFrames);
            var realFolder = Path.Combine(folder, "real_frames"); Directory.CreateDirectory(realFolder);
            Wait(AudioTools.ExportAllVideoFramesAsync(args[3], realFolder, .25, 1.05, CancellationToken.None));
            var count = Directory.GetFiles(realFolder, "frame_*.png").Length;
            if (realFrames.Result.Length == 0 || count != realFrames.Result.Length) throw new Exception($"Real source: detected {realFrames.Result.Length} frames, exported {count}.");
            Console.WriteLine($"Real source: {count} frames exported.");
            var cancelFolder = Path.Combine(folder, "cancelled_frames"); Directory.CreateDirectory(cancelFolder);
            using var duringExport = new CancellationTokenSource(); duringExport.CancelAfter(250);
            var didCancel = false;
            try { Wait(AudioTools.ExportAllVideoFramesAsync(args[3], cancelFolder, 0, 20, duringExport.Token)); }
            catch (OperationCanceledException) { didCancel = true; }
            if (!didCancel) throw new Exception("Cancellation during frame export was ignored.");
        }
        Console.WriteLine("VFR/B-frame timestamps, index grid, original-resolution frames, collision protection, and cancellation passed.");
    }
}
