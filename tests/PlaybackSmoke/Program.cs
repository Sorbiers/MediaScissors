using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Collections.ObjectModel;
using System.IO;
using AudioCutter;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length is < 1 or > 2) throw new ArgumentException("Provide a video file and optionally an MP3 to append.");
        var app = new App();
        app.InitializeComponent();
        app.Startup += (_, _) => typeof(App).GetProperty("StartupArguments")!.GetSetMethod(true)!.Invoke(app, [Array.Empty<string>()]);
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var window = new MainWindow();
        Console.WriteLine("Checking playback...");
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var type = typeof(MainWindow);
        type.GetField("_startupHandled", flags)!.SetValue(window, true);
        var player = (MediaPlayer)type.GetField("_player", flags)!.GetValue(window)!;
        player.Volume = 0;
        if (args.Length == 2)
        {
            void WaitFor(Task task)
            {
                var wait = new DispatcherFrame();
                var poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
                var deadline = DateTime.UtcNow.AddSeconds(45);
                poll.Tick += (_, _) => { if (task.IsCompleted || DateTime.UtcNow > deadline) wait.Continue = false; };
                poll.Start(); Dispatcher.PushFrame(wait); poll.Stop();
                if (!task.IsCompleted) throw new Exception("Timeline operation timed out.");
                task.GetAwaiter().GetResult();
            }
            Console.WriteLine("Loading timeline...");
            WaitFor((Task)type.GetMethod("LoadSourceAsync", flags)!.Invoke(window, [args[0]])!);
            var windows = (ObservableCollection<CutClip>)type.GetField("_clips", flags)!.GetValue(window)!;
            var before = windows.Single();
            before.SetRange(.2, .8);
            Console.WriteLine("Appending file...");
            WaitFor((Task)type.GetMethod("AppendSourceAsync", flags)!.Invoke(window, [args[1]])!);
            if (!ReferenceEquals(before, windows.Single()) || before.Start != .2 || before.End != .8) throw new Exception("Appending changed existing segments.");
            if ((double)type.GetField("_duration", flags)!.GetValue(window)! < 3.5) throw new Exception("Appending did not extend the timeline.");
            var temporary = (string)type.GetField("_temporarySource", flags)!.GetValue(window)!;
            type.GetMethod("OnClosing", flags, [typeof(object), typeof(System.ComponentModel.CancelEventArgs)])!.Invoke(window, [window, new System.ComponentModel.CancelEventArgs()]);
            if (File.Exists(temporary)) throw new Exception("Temporary timeline was not cleaned up.");
            Console.WriteLine("Append preserved segments and cleaned up the temporary timeline.");
            return;
        }
        type.GetField("_sourceFile", flags)!.SetValue(window, args[0]);
        var opened = false;
        var failed = false;
        player.MediaOpened += (_, _) => opened = true;
        player.MediaFailed += (_, _) => failed = true;
        player.Open(new Uri(args[0]));
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        var until = DateTime.UtcNow.AddSeconds(10);
        timer.Tick += (_, _) => { if (opened || failed || DateTime.UtcNow > until) frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        if (!opened) throw new Exception("The test media did not open.");

        var clip = new CutClip("test", 0, 3, Brushes.Red);
        var select = type.GetMethod("SelectClip", flags)!;
        var selectedButton = (Button)window.FindName("PlaySelectionButton");
        var playButton = (Button)window.FindName("PlayButton");
        var playSelected = type.GetMethod("PlaySelected_Click", flags)!;
        select.Invoke(window, [clip]);
        playSelected.Invoke(window, [selectedButton, new RoutedEventArgs()]);
        if (!clip.IsPlaying || !selectedButton.Content.ToString()!.Contains("Stop") || !playButton.Content.ToString()!.Contains("Stop"))
            throw new Exception("Selected playback did not expose Stop controls.");
        playSelected.Invoke(window, [selectedButton, new RoutedEventArgs()]);
        if (clip.IsPlaying || !selectedButton.Content.ToString()!.Contains("Play") || !playButton.Content.ToString()!.Contains("Play"))
            throw new Exception("Selected playback did not stop.");

        var second = new CutClip("second", 3, 6, Brushes.Blue);
        var playClip = type.GetMethod("PlayOrStopClip", flags)!;
        playClip.Invoke(window, [clip]);
        playClip.Invoke(window, [second]);
        if (clip.IsPlaying || !second.IsPlaying) throw new Exception("Switching clips failed.");
        playClip.Invoke(window, [second]);
        if (second.IsPlaying) throw new Exception("Stopping a row clip failed.");
        var clips = (ObservableCollection<CutClip>)type.GetField("_clips", flags)!.GetValue(window)!;
        clips.Clear();
        var firstBatch = new CutClip("first", 0, .4, Brushes.Red);
        var skipped = new CutClip("skipped", .5, .8, Brushes.Green) { IncludeInPlayback = false };
        var lastBatch = new CutClip("last", 1, 1.4, Brushes.Blue);
        clips.Add(lastBatch); clips.Add(skipped); clips.Add(firstBatch);
        var playAllButton = (Button)window.FindName("PlayAllSelectedButton");
        type.GetMethod("PlayAllSelected_Click", flags)!.Invoke(window, [playAllButton, new RoutedEventArgs()]);
        if (!firstBatch.IsPlaying || lastBatch.IsPlaying || !playAllButton.Content.ToString()!.Contains("Stop"))
            throw new Exception("Selected batch did not start in chronological order.");
        var sawLast = false;
        var queueFrame = new DispatcherFrame();
        var queueTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        var queueDeadline = DateTime.UtcNow.AddSeconds(10);
        queueTimer.Tick += (_, _) =>
        {
            if (skipped.IsPlaying) throw new Exception("An unchecked frame played.");
            if (lastBatch.IsPlaying) sawLast = true;
            if ((sawLast && !lastBatch.IsPlaying) || DateTime.UtcNow > queueDeadline) queueFrame.Continue = false;
        };
        queueTimer.Start(); Dispatcher.PushFrame(queueFrame); queueTimer.Stop();
        if (!sawLast || lastBatch.IsPlaying || !playAllButton.Content.ToString()!.Contains("Play"))
            throw new Exception("Selected batch did not play through and stop.");
        type.GetMethod("PlayAllSelected_Click", flags)!.Invoke(window, [playAllButton, new RoutedEventArgs()]);
        type.GetMethod("PlayAllSelected_Click", flags)!.Invoke(window, [playAllButton, new RoutedEventArgs()]);
        if (firstBatch.IsPlaying || type.GetField("_playQueue", flags)!.GetValue(window) is not null)
            throw new Exception("Stop all did not cancel the selected batch.");

        var multiple = (System.Windows.Controls.Primitives.ToggleButton)window.FindName("MultipleToggle");
        multiple.IsChecked = true;
        type.GetField("_hasVideo", flags)!.SetValue(window, true);
        var audioSave = (Button)window.FindName("SaveSelectedButton");
        var allSegments = (Button)window.FindName("PlayAllSegmentsButton");
        var summary = (TextBlock)window.FindName("SelectionSummary");
        var bitrate = (ComboBox)window.FindName("BitrateBox");
        var update = type.GetMethod("UpdateBatchControls", flags)!;
        update.Invoke(window, null);
        if (audioSave.Content.ToString() != "Save selected (2) as…" || !audioSave.IsEnabled || !allSegments.IsEnabled)
            throw new Exception("Selected counts or export button state are incorrect.");
        if (summary.Text != $"Selected: 00:00.800 · MP3 ≈ {19.2:0.#} KB")
            throw new Exception("The selected duration or MP3 estimate is incorrect: " + summary.Text);
        bitrate.SelectedIndex = 2;
        if (summary.Text != $"Selected: 00:00.800 · MP3 ≈ {6.4:0.#} KB")
            throw new Exception("The estimate did not follow the bitrate selection: " + summary.Text);
        firstBatch.SetRange(0, .6);
        type.GetMethod("Waveform_SelectionChanged", flags)!.Invoke(window, [window, EventArgs.Empty]);
        if (summary.Text != $"Selected: 00:01.000 · MP3 ≈ {8.0:0.#} KB")
            throw new Exception("The estimate did not follow a resized frame: " + summary.Text);
        firstBatch.SetRange(0, .4);
        bitrate.SelectedIndex = 5;
        firstBatch.IncludeInPlayback = lastBatch.IncludeInPlayback = false;
        update.Invoke(window, null);
        if (audioSave.IsEnabled || !allSegments.IsEnabled || audioSave.Content.ToString() != "Save selected (0) as…")
            throw new Exception("Empty selection did not disable export.");
        if (summary.Text != "Selected: 00:00.000 · MP3 ≈ 0 KB")
            throw new Exception("Empty selection did not clear the duration and estimate: " + summary.Text);
        firstBatch.IncludeInPlayback = lastBatch.IncludeInPlayback = true;
        update.Invoke(window, null);
        type.GetMethod("PlayAllSegments_Click", flags)!.Invoke(window, [allSegments, new RoutedEventArgs()]);
        if (!firstBatch.IsPlaying || !allSegments.Content.ToString()!.Contains("Stop")) throw new Exception("All-segment playback did not start in timeline order.");
        var allQueue = (Queue<CutClip>)type.GetField("_playQueue", flags)!.GetValue(window)!;
        if (!allQueue.Contains(skipped)) throw new Exception("All-segment playback omitted an unchecked segment.");
        type.GetMethod("PlayAllSegments_Click", flags)!.Invoke(window, [allSegments, new RoutedEventArgs()]);
        if (firstBatch.IsPlaying) throw new Exception("All-segment playback did not stop.");

        var audioOptions = new SaveSelectionWindow(false);
        if (((RadioButton)audioOptions.FindName("VideoOption")).IsEnabled || audioOptions.Merge || audioOptions.Video) throw new Exception("Audio-only save options are incorrect.");
        audioOptions.Close();

        var folder = Path.Combine(Environment.CurrentDirectory, "build", "selection-test-" + Guid.NewGuid().ToString("N"));
        Console.WriteLine("Checking selected exports...");
        Directory.CreateDirectory(folder);
        try
        {
            type.GetField("_settings", flags)!.SetValue(window, new AppSettings { SaveMode = "Folder", SaveFolder = folder, UseMask = true, FilenameMask = "###_%name%" });
            void WaitForExport()
            {
                var wait = new DispatcherFrame();
                var poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
                var deadline = DateTime.UtcNow.AddSeconds(30);
                poll.Tick += (_, _) => { if (!(bool)type.GetField("_isBusy", flags)!.GetValue(window)! || DateTime.UtcNow > deadline) wait.Continue = false; };
                poll.Start(); Dispatcher.PushFrame(wait); poll.Stop();
                if ((bool)type.GetField("_isBusy", flags)!.GetValue(window)!) throw new Exception("Batch export timed out.");
            }
            type.GetMethod("SaveAll_Click", flags)!.Invoke(window, [audioSave, new RoutedEventArgs()]);
            Console.WriteLine("Saving selected MP3...");
            WaitForExport();
            type.GetMethod("SaveAllVideo_Click", flags)!.Invoke(window, [audioSave, new RoutedEventArgs()]);
            Console.WriteLine("Saving selected video...");
            WaitForExport();
            foreach (var extension in new[] { ".mp3", ".mp4" })
            {
                var names = Directory.GetFiles(folder, "*" + extension).Select(Path.GetFileName).Order().ToArray();
                if (!names.SequenceEqual(new[] { "001_last" + extension, "003_first" + extension }))
                    throw new Exception("Batch export did not preserve selected frames and original numbering: " + string.Join(", ", names));
            }

            lastBatch.IncludeInPlayback = false;
            multiple.IsChecked = false;
            update.Invoke(window, null);
            if (audioSave.Content.ToString() != "Save selected (1) as…" || !audioSave.IsEnabled)
                throw new Exception("Single mode did not select the current frame for export.");
            type.GetMethod("SaveAllVideo_Click", flags)!.Invoke(window, [audioSave, new RoutedEventArgs()]);
            WaitForExport();
            if (!File.Exists(Path.Combine(folder, "001_last_002.mp4")))
                throw new Exception("Single video export did not use the configured folder or protect the existing file.");
        }
        finally { Directory.Delete(folder, recursive: true); }
        player.Close();
        Console.WriteLine("Playback, selection counts, duration/size estimates, and checked-only MP3 and MP4 exports passed.");
    }
}
