using System.ComponentModel;
using System.Windows;

namespace AudioCutter;

public partial class FrameProgressWindow : Window
{
    public CancellationTokenSource Cancellation { get; } = new();
    public bool Finished { get; set; }
    public FrameProgressWindow() => InitializeComponent();
    public void Report(string message, int? current = null, int? total = null)
    {
        Message.Text = message;
        Bar.IsIndeterminate = !current.HasValue || !total.HasValue || total <= 0;
        if (!Bar.IsIndeterminate) { Bar.Maximum = total!.Value; Bar.Value = Math.Min(current!.Value, total.Value); }
    }
    private void Cancel_Click(object sender, RoutedEventArgs e) { Cancellation.Cancel(); CancelButton.IsEnabled = false; Message.Text = "Cancelling…"; }
    private void Window_Closing(object? sender, CancelEventArgs e) { if (!Finished) { e.Cancel = true; Cancellation.Cancel(); CancelButton.IsEnabled = false; Message.Text = "Cancelling…"; } }
}
