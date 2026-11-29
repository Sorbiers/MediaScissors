using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using AudioCutter;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var app = new App();
        app.InitializeComponent();
        var window = new MainWindow();
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var type = typeof(MainWindow);
        type.GetField("_sourceFile", flags)!.SetValue(window, @"D:\test.mp3");
        type.GetField("_duration", flags)!.SetValue(window, 10d);
        var first = new CutClip("first", 0, 1, Brushes.Red);
        var second = new CutClip("second", 1, 2, Brushes.Blue);
        var clips = (ObservableCollection<CutClip>)type.GetField("_clips", flags)!.GetValue(window)!;
        clips.Add(first);
        clips.Add(second);
        ((ToggleButton)window.FindName("MultipleToggle")).IsChecked = true;
        ((ToggleButton)window.FindName("MultipleToggle")).IsChecked = false;
        if (clips.Count != 1 || clips[0] != first) throw new Exception("Leaving Multiple mode did not keep only the first frame.");
        ((ToggleButton)window.FindName("MultipleToggle")).IsChecked = true;
        clips.Add(second);
        type.GetMethod("RefreshWaveform", flags)!.Invoke(window, []);
        type.GetMethod("SelectClip", flags)!.Invoke(window, [first]);
        var guard = type.GetMethod("CanDeleteFrame", BindingFlags.NonPublic | BindingFlags.Static)!;
        bool Allowed(Key key, bool repeat, ModifierKeys modifiers, bool busy, CutClip? clip, IInputElement? focus) =>
            (bool)guard.Invoke(null, [key, repeat, modifiers, busy, clip, focus])!;
        if (!Allowed(Key.Delete, false, ModifierKeys.None, false, first, null) ||
            Allowed(Key.Delete, false, ModifierKeys.None, false, first, new TextBox()) ||
            Allowed(Key.Delete, false, ModifierKeys.None, false, first, new PasswordBox()) ||
            Allowed(Key.Delete, true, ModifierKeys.None, false, first, null) ||
            Allowed(Key.Delete, false, ModifierKeys.None, true, first, null) ||
            Allowed(Key.Delete, false, ModifierKeys.None, false, null, null))
            throw new Exception("Delete key focus or state guard failed.");
        using var source = new HwndSource(new HwndSourceParameters("Audio Cutter delete test") { Width = 1, Height = 1, WindowStyle = 0 });
        var key = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Delete) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        type.GetMethod("Window_PreviewKeyDown", flags)!.Invoke(window, [window, key]);
        if (!key.Handled || clips.Count != 1 || clips[0] != second || type.GetField("_activeClip", flags)!.GetValue(window) != second)
            throw new Exception("Delete did not remove only the selected frame and select the next one.");
        ((ToggleButton)window.FindName("MultipleToggle")).IsChecked = false;
        var singleKey = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Delete) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        type.GetMethod("Window_PreviewKeyDown", flags)!.Invoke(window, [window, singleKey]);
        if (!singleKey.Handled || clips.Count != 0) throw new Exception("Delete did not remove the single-mode frame.");
        var restore = (Button)window.FindName("RestoreSelectionButton");
        if (restore.Visibility != Visibility.Visible) throw new Exception("Add frame was not offered after removing the last frame.");
        type.GetMethod("AddClip_Click", flags)!.Invoke(window, [restore, new RoutedEventArgs()]);
        if (clips.Count != 1 || clips[0].Start != 0 || clips[0].End != 10) throw new Exception("Add frame did not restore the single-mode selection.");
        Console.WriteLine("Delete removed the selected frame; text editing and unavailable states are protected.");
    }
}
