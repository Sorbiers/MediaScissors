using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace AudioCutter;

public sealed class WaveformView : FrameworkElement
{
    private readonly Brush _background = new SolidColorBrush(Color.FromRgb(13, 18, 23));
    private readonly Brush _grid = new SolidColorBrush(Color.FromRgb(43, 53, 64));
    private readonly Brush _wave = new SolidColorBrush(Color.FromRgb(100, 139, 150));
    private readonly Brush _playhead = new SolidColorBrush(Color.FromRgb(255, 207, 93));
    private readonly Pen _handlePen = new(new SolidColorBrush(Color.FromRgb(237, 246, 245)), 1.5);
    private readonly List<CutClip> _clips = [];
    private float[] _peaks = [];
    private CutClip? _active;
    private double _position;
    private DragAction _dragAction;
    private double _dragOriginTime;
    private double _originalStart;
    private double _originalEnd;

    private enum DragAction { None, ResizeStart, ResizeEnd, Move }

    public WaveformView()
    {
        Focusable = true;
        SnapsToDevicePixels = true;
        MouseLeftButtonDown += OnMouseDown;
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseUp;
        LostMouseCapture += (_, _) => _dragAction = DragAction.None;
    }

    public double Duration { get; set; }
    public event EventHandler? SelectionChanged;
    public event Action<CutClip>? ActiveClipChanged;

    public void SetPeaks(float[] peaks)
    {
        _peaks = peaks;
        InvalidateVisual();
    }

    public void SetClips(IEnumerable<CutClip> clips, CutClip? active)
    {
        _clips.Clear();
        _clips.AddRange(clips);
        _active = active;
        InvalidateVisual();
    }

    public void SetActiveClip(CutClip? clip)
    {
        _active = clip;
        InvalidateVisual();
    }

    public void SetPlaybackPosition(double seconds)
    {
        _position = seconds;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        var bounds = new Rect(0, 0, ActualWidth, ActualHeight);
        context.DrawRoundedRectangle(_background, new Pen(_grid, 1), bounds, 5, 5);
        if (ActualWidth <= 2 || ActualHeight <= 2 || Duration <= 0) return;

        var middle = ActualHeight / 2;
        context.DrawLine(new Pen(_grid, 1), new Point(1, middle), new Point(ActualWidth - 1, middle));
        DrawWaveform(context, middle);
        foreach (var clip in _clips.Where(clip => clip != _active))
            DrawClip(context, clip, false);
        if (_active is not null && _clips.Contains(_active)) DrawClip(context, _active, true);

        if (_position >= 0 && _position <= Duration)
        {
            var x = ToX(_position);
            context.DrawLine(new Pen(_playhead, 1.5), new Point(x, 0), new Point(x, ActualHeight));
        }
    }

    private void DrawWaveform(DrawingContext context, double middle)
    {
        if (_peaks.Length == 0) return;
        var width = Math.Max(1, (int)ActualWidth);
        var scale = (ActualHeight - 24) / 2;
        var pen = new Pen(_wave, 1);
        for (var x = 0; x < width; x++)
        {
            var index = Math.Min(_peaks.Length - 1, (int)((long)x * _peaks.Length / width));
            var height = Math.Max(1, _peaks[index] * scale);
            context.DrawLine(pen, new Point(x + .5, middle - height), new Point(x + .5, middle + height));
        }
    }

    private void DrawClip(DrawingContext context, CutClip clip, bool active)
    {
        var x1 = ToX(clip.Start);
        var x2 = ToX(clip.End);
        if (x2 <= x1) return;
        var color = ((SolidColorBrush)clip.Brush).Color;
        var fill = new SolidColorBrush(Color.FromArgb(active ? (byte)72 : (byte)38, color.R, color.G, color.B));
        var pen = new Pen(clip.Brush, active ? 2 : 1);
        context.DrawRectangle(fill, pen, new Rect(x1, 2, x2 - x1, Math.Max(0, ActualHeight - 4)));
        if (!active)
        {
            context.DrawRectangle(clip.Brush, null, new Rect(x1 - 2, middleY(), 4, 18));
            context.DrawRectangle(clip.Brush, null, new Rect(x2 - 2, middleY(), 4, 18));
            return;
        }
        context.DrawLine(_handlePen, new Point(x1, 5), new Point(x1, ActualHeight - 5));
        context.DrawLine(_handlePen, new Point(x2, 5), new Point(x2, ActualHeight - 5));
        context.DrawRectangle(Brushes.White, null, new Rect(x1 - 2, middleY(), 4, 18));
        context.DrawRectangle(Brushes.White, null, new Rect(x2 - 2, middleY(), 4, 18));
        double middleY() => (ActualHeight - 18) / 2;
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_clips.Count == 0 || Duration <= 0 || ActualWidth <= 0) return;
        Focus();
        var time = ToTime(e.GetPosition(this).X);
        var handleRange = Duration * 8 / ActualWidth;
        var candidates = _clips.SelectMany((clip, index) => new[]
        {
            (Clip: clip, Action: DragAction.ResizeStart, Distance: Math.Abs(time - clip.Start), Index: index),
            (Clip: clip, Action: DragAction.ResizeEnd, Distance: Math.Abs(time - clip.End), Index: index),
        }).Where(candidate => candidate.Distance <= handleRange)
          .OrderByDescending(candidate => candidate.Clip == _active)
          .ThenBy(candidate => candidate.Distance)
          .ThenByDescending(candidate => candidate.Index)
          .ToArray();
        CutClip? target = null;
        if (candidates.Length > 0)
        {
            target = candidates[0].Clip;
            _dragAction = candidates[0].Action;
        }
        else
        {
            target = _active is not null && time >= _active.Start && time <= _active.End
                ? _active
                : _clips.LastOrDefault(clip => time >= clip.Start && time <= clip.End);
            if (target is not null) _dragAction = DragAction.Move;
        }

        if (target is null && _clips.Count == 1 && _active is not null)
        {
            target = _active;
            var length = _active.Length;
            var start = Math.Clamp(time - length / 2, 0, Math.Max(0, Duration - length));
            _active.SetRange(start, Math.Min(Duration, start + length));
            RaiseChanged();
            _dragAction = DragAction.Move;
        }
        if (target is null) return;
        if (_active != target)
        {
            _active = target;
            ActiveClipChanged?.Invoke(target);
            InvalidateVisual();
        }

        _dragOriginTime = time;
        _originalStart = _active.Start;
        _originalEnd = _active.End;
        CaptureMouse();
        e.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragAction == DragAction.None || _active is null || !IsMouseCaptured) return;
        var time = ToTime(e.GetPosition(this).X);
        var minLength = Math.Min(.02, Math.Min(Duration, _active.Length));
        switch (_dragAction)
        {
            case DragAction.ResizeStart:
                _active.SetRange(Math.Clamp(time, 0, _active.End - minLength), _active.End);
                break;
            case DragAction.ResizeEnd:
                _active.SetRange(_active.Start, Math.Clamp(time, _active.Start + minLength, Duration));
                break;
            case DragAction.Move:
                var length = _originalEnd - _originalStart;
                var start = Math.Clamp(_originalStart + time - _dragOriginTime, 0, Math.Max(0, Duration - length));
                _active.SetRange(start, Math.Min(Duration, start + length));
                break;
        }
        RaiseChanged();
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragAction == DragAction.None) return;
        _dragAction = DragAction.None;
        ReleaseMouseCapture();
    }

    private void RaiseChanged()
    {
        InvalidateVisual();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private double ToX(double seconds) => Math.Clamp(seconds / Duration, 0, 1) * ActualWidth;
    private double ToTime(double x) => Math.Clamp(x / ActualWidth, 0, 1) * Duration;
}
