using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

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
    private bool _repositionedOnMouseDown;
    private double _duration;
    private double _viewStart;
    private double _viewLength;

    private enum DragAction { None, ResizeStart, ResizeEnd, Move }

    public WaveformView()
    {
        Focusable = true;
        SnapsToDevicePixels = true;
        MouseLeftButtonDown += OnMouseDown;
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseUp;
        LostMouseCapture += (_, _) => _dragAction = DragAction.None;
        MouseRightButtonDown += OnRightMouseDown;
        MouseWheel += OnMouseWheel;
    }

    public double Duration
    {
        get => _duration;
        set { _duration = Math.Max(0, value); _viewStart = 0; _viewLength = _duration; InvalidateVisual(); ViewportChanged?.Invoke(this, EventArgs.Empty); }
    }
    public double ViewStart => _viewStart;
    public double ViewLength => _viewLength;
    public double ZoomLevel => _viewLength > 0 ? Duration / _viewLength : 1;
    public event EventHandler? SelectionChanged;
    public event Action<CutClip>? ActiveClipChanged;
    public event EventHandler? ViewportChanged;
    public event Action<CutClip>? ClipPlayRequested;
    public event Action<CutClip>? ClipSaveRequested;
    public event Action<CutClip>? ClipRemoveRequested;
    public event Action<CutClip>? ClipVideoSaveRequested;
    public event Action<CutClip>? ClipIndexPictureRequested;
    public event Action<CutClip>? ClipAllFramesRequested;
    public event Action<CutClip>? ClipEditCompleted;
    public bool CanSaveVideo { get; set; }

    public void Zoom(double factor, double anchor = .5)
    {
        if (Duration <= 0 || factor <= 0) return;
        anchor = Math.Clamp(anchor, 0, 1);
        var center = _viewStart + _viewLength * anchor;
        _viewLength = Math.Clamp(_viewLength / factor, Math.Min(.1, Duration), Duration);
        _viewStart = Math.Clamp(center - _viewLength * anchor, 0, Duration - _viewLength);
        InvalidateVisual();
        ViewportChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Fit()
    {
        _viewStart = 0;
        _viewLength = Duration;
        InvalidateVisual();
        ViewportChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetViewStart(double start)
    {
        if (Duration <= 0) return;
        _viewStart = Math.Clamp(start, 0, Math.Max(0, Duration - _viewLength));
        InvalidateVisual();
        ViewportChanged?.Invoke(this, EventArgs.Empty);
    }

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

        if (_position >= _viewStart && _position <= _viewStart + _viewLength)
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
            var first = Math.Clamp((int)((_viewStart + _viewLength * x / width) / Duration * _peaks.Length), 0, _peaks.Length - 1);
            var last = Math.Clamp((int)Math.Ceiling((_viewStart + _viewLength * (x + 1) / width) / Duration * _peaks.Length), first + 1, _peaks.Length);
            var peak = 0f;
            for (var i = first; i < last; i++) peak = Math.Max(peak, _peaks[i]);
            var height = Math.Max(1, peak * scale);
            context.DrawLine(pen, new Point(x + .5, middle - height), new Point(x + .5, middle + height));
        }
    }

    private void DrawClip(DrawingContext context, CutClip clip, bool active)
    {
        var x1 = Math.Max(0, ToX(clip.Start));
        var x2 = Math.Min(ActualWidth, ToX(clip.End));
        if (x2 <= x1) return;
        var color = ((SolidColorBrush)clip.Brush).Color;
        var fill = new SolidColorBrush(Color.FromArgb(active ? (byte)72 : (byte)38, color.R, color.G, color.B));
        var pen = new Pen(active ? Brushes.White : clip.Brush, active ? 3 : 1);
        context.DrawRectangle(fill, null, new Rect(x1, 2, x2 - x1, Math.Max(0, ActualHeight - 4)));
        context.DrawLine(pen, new Point(x1, 2), new Point(x2, 2));
        context.DrawLine(pen, new Point(x1, ActualHeight - 2), new Point(x2, ActualHeight - 2));
        var startVisible = clip.Start >= _viewStart;
        var endVisible = clip.End <= _viewStart + _viewLength;
        if (startVisible) context.DrawLine(pen, new Point(x1, 2), new Point(x1, ActualHeight - 2));
        if (endVisible) context.DrawLine(pen, new Point(x2, 2), new Point(x2, ActualHeight - 2));
        if (!active)
        {
            if (startVisible) context.DrawRectangle(clip.Brush, null, new Rect(x1 - 2, middleY(), 4, 18));
            if (endVisible) context.DrawRectangle(clip.Brush, null, new Rect(x2 - 2, middleY(), 4, 18));
            return;
        }
        if (startVisible) { context.DrawLine(_handlePen, new Point(x1, 5), new Point(x1, ActualHeight - 5)); context.DrawRectangle(Brushes.White, null, new Rect(x1 - 2, middleY(), 4, 18)); }
        if (endVisible) { context.DrawLine(_handlePen, new Point(x2, 5), new Point(x2, ActualHeight - 5)); context.DrawRectangle(Brushes.White, null, new Rect(x2 - 2, middleY(), 4, 18)); }
        double middleY() => (ActualHeight - 18) / 2;
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_clips.Count == 0 || Duration <= 0 || ActualWidth <= 0) return;
        _repositionedOnMouseDown = false;
        Focus();
        var time = ToTime(e.GetPosition(this).X);
        if (e.ClickCount >= 2)
        {
            var clicked = ClipAt(time);
            if (clicked is not null) { Activate(clicked); ClipPlayRequested?.Invoke(clicked); e.Handled = true; }
            return;
        }
        var handleRange = _viewLength * 8 / ActualWidth;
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
            _repositionedOnMouseDown = start != _active.Start;
            _active.SetRange(start, Math.Min(Duration, start + length));
            RaiseChanged();
            _dragAction = DragAction.Move;
        }
        if (target is null) return;
        Activate(target);

        _dragOriginTime = time;
        _originalStart = target.Start;
        _originalEnd = target.End;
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
        if (_active is not null && (_repositionedOnMouseDown || _active.Start != _originalStart || _active.End != _originalEnd)) ClipEditCompleted?.Invoke(_active);
        _repositionedOnMouseDown = false;
    }

    private CutClip? ClipAt(double time) => _active is not null && time >= _active.Start && time <= _active.End
        ? _active : _clips.LastOrDefault(clip => time >= clip.Start && time <= clip.End);

    private void Activate(CutClip clip)
    {
        if (_active == clip) return;
        _active = clip;
        ActiveClipChanged?.Invoke(clip);
        InvalidateVisual();
    }

    private void OnRightMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Duration <= 0 || ActualWidth <= 0) return;
        var clip = ClipAt(ToTime(e.GetPosition(this).X));
        if (clip is null) return;
        Activate(clip);
        var menu = new ContextMenu { PlacementTarget = this, Placement = PlacementMode.MousePoint };
        var play = new MenuItem { Header = "Play segment" };
        var save = new MenuItem { Header = "Save as…" };
        var video = new MenuItem { Header = "Save as video…", IsEnabled = CanSaveVideo };
        var indexPicture = new MenuItem { Header = "Save index picture…", IsEnabled = CanSaveVideo };
        var allFrames = new MenuItem { Header = "Save all frames…", IsEnabled = CanSaveVideo };
        var remove = new MenuItem { Header = "Remove segment" };
        play.Click += (_, _) => ClipPlayRequested?.Invoke(clip);
        save.Click += (_, _) => ClipSaveRequested?.Invoke(clip);
        video.Click += (_, _) => ClipVideoSaveRequested?.Invoke(clip);
        indexPicture.Click += (_, _) => ClipIndexPictureRequested?.Invoke(clip);
        allFrames.Click += (_, _) => ClipAllFramesRequested?.Invoke(clip);
        remove.Click += (_, _) => ClipRemoveRequested?.Invoke(clip);
        menu.Items.Add(play); menu.Items.Add(save); menu.Items.Add(video); menu.Items.Add(indexPicture); menu.Items.Add(allFrames); menu.Items.Add(remove);
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Duration <= 0 || ActualWidth <= 0) return;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) SetViewStart(_viewStart - Math.Sign(e.Delta) * _viewLength * .15);
        else Zoom(e.Delta > 0 ? 1.5 : 1 / 1.5, Math.Clamp(e.GetPosition(this).X / ActualWidth, 0, 1));
        e.Handled = true;
    }

    private void RaiseChanged()
    {
        InvalidateVisual();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private double ToX(double seconds) => (seconds - _viewStart) / _viewLength * ActualWidth;
    private double ToTime(double x) => _viewStart + Math.Clamp(x / ActualWidth, 0, 1) * _viewLength;
}
