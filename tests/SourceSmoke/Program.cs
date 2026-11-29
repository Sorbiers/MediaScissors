using System.Collections;
using System.IO;
using System.Reflection;
using System.Windows;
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
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var window = new MainWindow();
        var type = typeof(MainWindow);
        var staticFlags = BindingFlags.NonPublic | BindingFlags.Static;
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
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
        Console.WriteLine("Valid file-drop data loaded the real video; multiple and unsupported files were rejected.");
    }
}
