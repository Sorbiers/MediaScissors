using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AudioCutter;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Provide an audio or video file.");
        var app = new App();
        app.InitializeComponent();
        var window = new MainWindow();
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var type = typeof(MainWindow);
        var player = (MediaPlayer)type.GetField("_player", flags)!.GetValue(window)!;
        player.Volume = 0;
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
        player.Close();
        Console.WriteLine("Selected play/stop and switching row playback passed with the test video.");
    }
}
