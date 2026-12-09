using System.Globalization;
using System.Windows;

namespace AudioCutter;

public partial class IndexPictureWindow : Window
{
    private readonly double _duration;
    public IndexOptions? Options { get; private set; }
    public IndexPictureWindow(double duration) { _duration = duration; InitializeComponent(); }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!int.TryParse(ColumnsBox.Text, out var columns) || columns is < 1 or > 20) throw new ArgumentException("Columns must be between 1 and 20.");
            if (!int.TryParse(WidthBox.Text, out var width) || width is < 64 or > 1920) throw new ArgumentException("Tile width must be between 64 and 1920 pixels.");
            var offsets = new List<double>();
            if (CountMode.IsChecked == true)
            {
                if (!int.TryParse(CountBox.Text, out var count) || count is < 1 or > 500) throw new ArgumentException("Picture count must be between 1 and 500.");
                for (var i = 0; i < count; i++) offsets.Add(count == 1 ? 0 : _duration * i / (count - 1));
            }
            else if (IntervalMode.IsChecked == true)
            {
                if (!double.TryParse(IntervalBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var interval) || !double.IsFinite(interval) || interval < 1) throw new ArgumentException("Interval must be at least 1 millisecond.");
                var count = (int)Math.Min(501, Math.Ceiling(_duration * 1000 / interval));
                if (count > 500) throw new ArgumentException("The interval produces more than 500 pictures. Increase it.");
                for (var i = 0; i < count; i++) offsets.Add(i * interval / 1000);
            }
            else
            {
                var parts = ManualBox.Text.Split(',', StringSplitOptions.TrimEntries);
                if (parts.Length is < 1 or > 500) throw new ArgumentException("Enter 1 to 500 comma-separated timestamps.");
                foreach (var part in parts)
                {
                    if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) || !double.IsFinite(ms) || ms < 0 || ms >= _duration * 1000)
                        throw new ArgumentException("Each timestamp must be within the segment, in milliseconds.");
                    offsets.Add(ms / 1000);
                }
            }
            if ((long)columns * width > 16000) throw new ArgumentException("The grid is too wide; reduce columns or tile width.");
            Options = new IndexOptions(offsets.ToArray(), columns, width, LabelsBox.IsChecked == true);
            DialogResult = true;
        }
        catch (ArgumentException exception) { ErrorText.Text = exception.Message; }
    }
}

public sealed record IndexOptions(double[] Offsets, int Columns, int TileWidth, bool ShowLabels);
