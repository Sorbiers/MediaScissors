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
        type.GetProperty("ConfirmationHandler", flags)!.SetValue(window, (Func<string, string, bool>)((_, _) => true));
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
        var shortcut = type.GetMethod("CanUseFrameShortcut", BindingFlags.NonPublic | BindingFlags.Static)!;
        bool Shortcut(Key key, bool repeat, ModifierKeys modifiers, bool busy, bool multiple, bool hasSource, CutClip? clip, IInputElement? focus) =>
            (bool)shortcut.Invoke(null, [key, repeat, modifiers, busy, multiple, hasSource, clip, focus])!;
        if (!Shortcut(Key.Insert, false, ModifierKeys.None, false, true, true, null, null) ||
            !Shortcut(Key.Enter, false, ModifierKeys.None, false, true, true, first, null) ||
            !Shortcut(Key.Space, false, ModifierKeys.None, false, true, true, first, null) ||
            Shortcut(Key.Enter, false, ModifierKeys.None, false, true, true, null, null) ||
            Shortcut(Key.Insert, false, ModifierKeys.None, false, false, true, first, null) ||
            Shortcut(Key.Insert, false, ModifierKeys.None, false, true, false, first, null) ||
            Shortcut(Key.Space, true, ModifierKeys.None, false, true, true, first, null) ||
            Shortcut(Key.Insert, false, ModifierKeys.Control, false, true, true, first, null) ||
            Shortcut(Key.Enter, false, ModifierKeys.None, false, true, true, first, new TextBox()) ||
            Shortcut(Key.Space, false, ModifierKeys.None, false, true, true, first, new Button()) ||
            Shortcut(Key.Enter, false, ModifierKeys.None, false, true, true, first, new ComboBox()))
            throw new Exception("Multiple-mode shortcuts ignored their focus or state guards.");
        using var source = new HwndSource(new HwndSourceParameters("MediaScissors delete test") { Width = 1, Height = 1, WindowStyle = 0 });
        var insert = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Insert) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        type.GetMethod("Window_PreviewKeyDown", flags)!.Invoke(window, [window, insert]);
        if (!insert.Handled || clips.Count != 3 || clips[2].Start != 2 || clips[2].End != 7)
            throw new Exception("Insert did not add a frame in the first available gap.");
        clips.RemoveAt(2);
        type.GetMethod("SelectClip", flags)!.Invoke(window, [first]);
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
