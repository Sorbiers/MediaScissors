using System.Collections;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AudioCutter;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Pass a source file path.");
        var app = new App();
        app.InitializeComponent();
        if (args[0] == "--subtitles") { SubtitleSmokeTests.Run(); return; }
        if (args[0] == "--subtitle-video") { Task.Run(SubtitleSmokeTests.RunVideoAsync).GetAwaiter().GetResult(); return; }
        if (args[0] == "--subtitle-translation") { Task.Run(SubtitleSmokeTests.RunTranslationAsync).GetAwaiter().GetResult(); return; }
        if (args[0] == "--subtitle-recognition") { Task.Run(SubtitleSmokeTests.RunRecognitionAsync).GetAwaiter().GetResult(); return; }
        if (args[0] == "--subtitle-offline") { Task.Run(SubtitleSmokeTests.RunOfflineAsync).GetAwaiter().GetResult(); return; }
        if (args[0] == "--subtitle-offline-languages") { Task.Run(SubtitleSmokeTests.RunOfflineLanguagesAsync).GetAwaiter().GetResult(); return; }
        if (args[0] == "--subtitle-user-video") { Task.Run(SubtitleSmokeTests.RunUserVideoAsync).GetAwaiter().GetResult(); return; }
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var window = new MainWindow();
        if (window.Title != "MediaScissors" || ((Button)window.FindName("AboutButton")).Content.ToString() != "MediaScissors")
            throw new Exception("The app name is not displayed correctly.");
        var version = App.DisplayVersion;
        if (((TextBlock)window.FindName("AppVersionLabel")).Text != $"v{version}")
            throw new Exception("The app version was not displayed correctly.");
        var about = new AboutWindow();
        if (((Image)about.FindName("AboutIcon")).Source is not BitmapSource icon || icon.PixelWidth < 50 || icon.PixelHeight < 50)
            throw new Exception("About icon is not available at sufficient resolution.");
        if (((TextBlock)about.FindName("VersionLabel")).Text != $"Version {version}" ||
            ((Hyperlink)about.FindName("ProjectLink")).NavigateUri.AbsoluteUri != "https://github.com/Sorbiers/MediaScissors" ||
            ((Hyperlink)about.FindName("DonateLink")).NavigateUri.AbsoluteUri != "https://ko-fi.com/sorbiers")
            throw new Exception("About window version or links are incorrect.");
        if (args[0] == "--about")
        {
            Console.WriteLine("About window icon, version, and links are correct.");
            return;
        }
        var type = typeof(MainWindow);
        var staticFlags = BindingFlags.NonPublic | BindingFlags.Static;
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var workArea = (Grid)window.FindName("WorkArea");
        workArea.Measure(new Size(1200, 600));
        workArea.Arrange(new Rect(0, 0, 1200, 600));
        var videoFrame = (Border)window.FindName("VideoPlaybackFrame");
        var prompt = (TextBox)window.FindName("ComfyPrompt");
        void Drag(Thumb grip, double delta) => grip.RaiseEvent(new DragDeltaEventArgs(0, delta) { RoutedEvent = Thumb.DragDeltaEvent });
        var videoGrip = (Thumb)window.FindName("VideoResizeGrip");
        var comfyGrip = (Thumb)window.FindName("ComfyResizeGrip");
        Drag(videoGrip, 50);
        if (videoFrame.Height <= 130 || videoFrame.Height > 600) throw new Exception("Video preview did not grow within its limits.");
        Drag(videoGrip, -10000);
        if (videoFrame.Height != 60) throw new Exception("Video preview minimum was not enforced.");
        Drag(comfyGrip, -10000);
        if (prompt.Height != 48) throw new Exception("ComfyUI preview minimum was not enforced.");
        Drag(comfyGrip, 40);
        if (prompt.Height <= 48 || prompt.Height > 600) throw new Exception("ComfyUI preview did not grow within its limits.");
        Console.WriteLine("ComfyUI and video preview resizing passed.");
        var drop = type.GetMethod("GetDroppedFile", staticFlags)!;
        var data = new DataObject(DataFormats.FileDrop, new[] { args[0] });
        var dropped = (string?)drop.Invoke(null, [data]);
        if (dropped != args[0]) throw new Exception("A valid dropped file was rejected.");
        if (drop.Invoke(null, [new DataObject(DataFormats.FileDrop, new[] { args[0], args[0] })]) is not null ||
            drop.Invoke(null, [new DataObject(DataFormats.Text, "not a file")]) is not null ||
            drop.Invoke(null, [new DataObject(DataFormats.FileDrop, new[] { args[0] + ".txt" })]) is not null)
            throw new Exception("Invalid drag data was accepted.");

        var task = (Task)type.GetMethod("LoadSourceAsync", flags)!.Invoke(window, [dropped])!;
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        var until = DateTime.UtcNow.AddSeconds(30);
        timer.Tick += (_, _) => { if (task.IsCompleted || DateTime.UtcNow > until) frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        if (!task.IsCompleted) throw new TimeoutException("Loading the dropped file took too long.");
        task.GetAwaiter().GetResult();
        if ((string?)type.GetField("_sourceFile", flags)!.GetValue(window) != Path.GetFullPath(args[0]) ||
            (double)type.GetField("_duration", flags)!.GetValue(window)! <= 0 ||
            ((ICollection)type.GetField("_clips", flags)!.GetValue(window)!).Count != 1)
            throw new Exception("The dropped file did not produce a source and initial cutting frame.");
        if ((bool)type.GetField("_hasVideo", flags)!.GetValue(window)!)
        {
            var duration = (double)type.GetField("_duration", flags)!.GetValue(window)!;
            var preview = (Task)type.GetMethod("UpdateVideoFramesAsync", flags)!.Invoke(window, [0d, duration])!;
            var previewFrame = new DispatcherFrame();
            var previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            var deadline = DateTime.UtcNow.AddSeconds(30);
            previewTimer.Tick += (_, _) => { if (preview.IsCompleted || DateTime.UtcNow > deadline) previewFrame.Continue = false; };
            previewTimer.Start(); Dispatcher.PushFrame(previewFrame); previewTimer.Stop();
            if (!preview.IsCompleted) throw new TimeoutException("Video preview took too long.");
            preview.GetAwaiter().GetResult();
            if (((Image)window.FindName("FirstFrameImage")).Source is null || ((Image)window.FindName("LastFrameImage")).Source is null)
                throw new Exception("The source video did not produce both preview images.");
            var firstTime = (double)type.GetField("_firstFrameTime", flags)!.GetValue(window)!;
            var lastTime = (double)type.GetField("_lastFrameTime", flags)!.GetValue(window)!;
            var pngs = Task.WhenAll(AudioTools.ReadVideoFramePngAsync(args[0], firstTime), AudioTools.ReadVideoFramePngAsync(args[0], lastTime));
            var pngFrame = new DispatcherFrame();
            var pngTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            var pngDeadline = DateTime.UtcNow.AddSeconds(30);
            pngTimer.Tick += (_, _) => { if (pngs.IsCompleted || DateTime.UtcNow > pngDeadline) pngFrame.Continue = false; };
            pngTimer.Start(); Dispatcher.PushFrame(pngFrame); pngTimer.Stop();
            if (!pngs.IsCompleted) throw new TimeoutException("Extracting frame PNGs took too long.");
            foreach (var bytes in pngs.GetAwaiter().GetResult())
            {
                using var stream = new MemoryStream(bytes);
                var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                if (decoder.Frames.Count != 1 || decoder.Frames[0].PixelWidth <= 0 || decoder.Frames[0].PixelHeight <= 0)
                    throw new Exception("Extracted frame PNG is invalid.");
                Console.WriteLine($"Extracted PNG: {decoder.Frames[0].PixelWidth}x{decoder.Frames[0].PixelHeight}");
            }
            var firstImage = (Image)window.FindName("FirstFrameImage");
            var lastImage = (Image)window.FindName("LastFrameImage");
            var stillImage = (Image)window.FindName("VideoStillImage");
            var previous = firstImage.Source;
            var clips = (IList)type.GetField("_clips", flags)!.GetValue(window)!;
            var originalClip = (CutClip)clips[0]!;
            var secondClip = new CutClip("second", 1, Math.Min(3, duration), Brushes.Blue);
            clips.Add(secondClip);
            ((Expander)window.FindName("VideoExpander")).IsExpanded = true;
            type.GetMethod("SelectClip", flags)!.Invoke(window, [secondClip]);
            var selectionFrame = new DispatcherFrame();
            var selectionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            var selectionDeadline = DateTime.UtcNow.AddSeconds(30);
            selectionTimer.Tick += (_, _) => { if ((firstImage.Source is not null && lastImage.Source is not null) || DateTime.UtcNow > selectionDeadline) selectionFrame.Continue = false; };
            selectionTimer.Start(); Dispatcher.PushFrame(selectionFrame); selectionTimer.Stop();
            if (firstImage.Source is null || lastImage.Source is null || firstImage.Source == previous || stillImage.Source != firstImage.Source || !secondClip.IsSelected || originalClip.IsSelected)
                throw new Exception("Selecting a different frame did not refresh its still and boundary images or selected state.");
            Console.WriteLine("The first and last video preview images were decoded successfully.");
            Console.WriteLine("Selecting another frame updated its still image, boundary images, and selected state.");
        }
        Console.WriteLine("Valid file-drop data loaded the real video; multiple and unsupported files were rejected.");
    }
}
