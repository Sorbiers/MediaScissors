using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace AudioCutter;

public sealed class CutClip : INotifyPropertyChanged
{
    private string _name;
    private double _start;
    private double _end;
    private bool _isPlaying;
    private bool _isSelected;
    private bool _includeInPlayback = true;

    public CutClip(string name, double start, double end, Brush brush)
    {
        _name = name;
        _start = start;
        _end = end;
        Brush = brush;
    }

    public Brush Brush { get; }
    public string? Language { get; set; }
    public string? Title { get; set; }
    public string? Artist { get; set; }
    public string? Album { get; set; }
    public string Name
    {
        get => _name;
        set { if (_name != value) { _name = value; OnChanged(); } }
    }

    public double Start => _start;
    public double End => _end;
    public double Length => Math.Max(0, _end - _start);
    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnChanged(); } }
    }
    public bool IncludeInPlayback
    {
        get => _includeInPlayback;
        set { if (_includeInPlayback != value) { _includeInPlayback = value; OnChanged(); } }
    }
    public bool IsPlaying
    {
        get => _isPlaying;
        set
        {
            if (_isPlaying == value) return;
            _isPlaying = value;
            OnChanged();
            OnChanged(nameof(PlayLabel));
        }
    }
    public string PlayLabel => _isPlaying ? "■ Stop" : "▶ Play";
    public string RangeText => $"{TimeFormat.Short(_start)} – {TimeFormat.Short(_end)}";
    public string LengthText => TimeFormat.Short(Length);

    public void SetRange(double start, double end)
    {
        _start = Math.Max(0, start);
        _end = Math.Max(_start + .001, end);
        NotifyTimesChanged();
    }

    public void NotifyTimesChanged()
    {
        OnChanged(nameof(Start));
        OnChanged(nameof(End));
        OnChanged(nameof(Length));
        OnChanged(nameof(RangeText));
        OnChanged(nameof(LengthText));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class TimeFormat
{
    public static string Short(double seconds)
    {
        seconds = Math.Max(0, seconds);
        var totalMilliseconds = (long)Math.Round(seconds * 1000);
        var time = TimeSpan.FromMilliseconds(totalMilliseconds);
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}.{time.Milliseconds:000}"
            : $"{time.Minutes:00}:{time.Seconds:00}.{time.Milliseconds:000}";
    }
}
