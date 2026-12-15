using System.Windows;
using System.Globalization;

namespace AudioCutter;

public partial class SaveSelectionWindow : Window
{
    public bool Merge => MergeOption.IsChecked == true;
    public bool Video => VideoOption.IsChecked == true;
    public AudioTools.ExportTiming Timing { get; private set; } = new();
    private readonly double[] _durations;

    public SaveSelectionWindow(bool hasVideo, IEnumerable<double>? durations = null)
    {
        InitializeComponent();
        _durations = durations?.ToArray() ?? [];
        VideoOption.IsEnabled = hasVideo;
        if (!hasVideo) VideoOption.ToolTip = "The source has no video.";
        foreach (var option in new[] { NormalOption, SpeedOption, TimeLapseOption, Mp3Option, VideoOption, SeparateOption, MergeOption })
        { option.Checked += (_, _) => RefreshTiming(); option.Unchecked += (_, _) => RefreshTiming(); }
        SpeedSlider.ValueChanged += (_, _) => RefreshTiming();
        IntervalBox.TextChanged += (_, _) => RefreshTiming(); FpsBox.TextChanged += (_, _) => RefreshTiming();
        RefreshTiming();
    }

    private bool TryTiming(out AudioTools.ExportTiming timing)
    {
        timing = new AudioTools.ExportTiming();
        if (SpeedOption.IsChecked == true) { timing = new AudioTools.ExportTiming(SpeedSlider.Value); return true; }
        if (TimeLapseOption.IsChecked != true) return true;
        if ((!double.TryParse(IntervalBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var interval) &&
             !double.TryParse(IntervalBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out interval)) ||
            !double.IsFinite(interval) || interval < .01 || interval > 3600 ||
            !int.TryParse(FpsBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var fps) || fps is < 1 or > 120)
            return false;
        timing = new AudioTools.ExportTiming(FrameIntervalSeconds: interval, FramesPerSecond: fps);
        return true;
    }

    private void RefreshTiming()
    {
        var canTimeLapse = VideoOption.IsEnabled && VideoOption.IsChecked == true;
        if (!canTimeLapse && TimeLapseOption.IsChecked == true) NormalOption.IsChecked = true;
        TimeLapseOption.IsEnabled = canTimeLapse;
        TimeLapseOption.ToolTip = canTimeLapse ? null : "Select MP4 video to create a time-lapse.";
        SpeedSlider.IsEnabled = SpeedOption.IsChecked == true;
        IntervalBox.IsEnabled = FpsBox.IsEnabled = TimeLapseOption.IsChecked == true;
        SpeedLabel.Text = SpeedSlider.Value.ToString("0.##", CultureInfo.CurrentCulture) + "×";
        if (!TryTiming(out var timing)) { DurationEstimate.Text = "Enter an interval from 0.01 to 3600 seconds and an FPS from 1 to 120."; return; }
        if (_durations.Length == 0) { DurationEstimate.Text = ""; return; }
        var seconds = timing.IsTimeLapse ? _durations.Sum(length => Math.Ceiling(length / timing.FrameIntervalSeconds!.Value)) / timing.FramesPerSecond : _durations.Sum() / timing.Speed;
        DurationEstimate.Text = $"Estimated total duration: {TimeFormat.Short(seconds)}" + (timing.IsTimeLapse ? " (depends on source frame rate)." : ".");
    }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        if (!TryTiming(out var timing)) { MessageBox.Show(this, "Enter a frame interval from 0.01 to 3600 seconds and an integer FPS from 1 to 120.", "Invalid time-lapse settings", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        Timing = timing; DialogResult = true;
    }
}
