using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AudioCutter;

public partial class MainWindow : Window
{
    private static readonly Color[] ClipColors =
    [
        Color.FromRgb(85, 214, 190), Color.FromRgb(255, 170, 89), Color.FromRgb(136, 157, 255),
        Color.FromRgb(243, 115, 157), Color.FromRgb(180, 220, 96), Color.FromRgb(196, 136, 255),
    ];

    private readonly ObservableCollection<CutClip> _clips = [];
    private readonly MediaPlayer _player = new();
    private readonly DispatcherTimer _playbackTimer;
    private string? _sourceFile;
    private readonly List<AudioTools.SourcePart> _sourceParts = [];
    private string? _temporarySource;
    private string? OriginalSource => _sourceParts.Count > 0 ? _sourceParts[0].Path : _sourceFile;
    private double _duration;
    private int? _sourceSampleRate;
    private CutClip? _activeClip;
    private CutClip? _playingClip;
    private Queue<CutClip>? _playQueue;
    private bool _playingAllSegments;
    private double? _stopAt;
    private bool _isPlaying;
    private bool _isBusy;
    private CancellationTokenSource? _workCancellation;
    private bool _closeAfterCancellation;
    private bool _restoringMultipleToggle;
    internal Func<string, string, bool>? ConfirmationHandler { get; set; }
    private bool _startupHandled;
    private AppSettings _settings = SettingsStore.Load();
    private string? _lastOpenFolder;
    private string? _lastSaveFolder;
    private bool _updatingZoom;
    private bool _hasVideo;
    private double? _firstFrameTime;
    private double? _lastFrameTime;
    private string? _lastRecognitionDetails;
    private int _previewGeneration;
    private readonly VideoDrawing _videoDrawing = new();

    public MainWindow()
    {
        InitializeComponent();
        AppVersionLabel.Text = $"v{App.DisplayVersion}";
        LanguageBox.Items.Add(new ComboBoxItem { Content = "Auto language", Tag = "auto" });
        foreach (var (code, name) in LanguageCatalog.All.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase))
            LanguageBox.Items.Add(new ComboBoxItem { Content = name, Tag = code });
        LanguageBox.SelectedIndex = 0;
        PauseBox.Text = _settings.DefaultPause ?? "auto";
        ClipList.ItemsSource = _clips;
        Waveform.ActiveClipChanged += SelectClip;
        Waveform.ViewportChanged += Waveform_ViewportChanged;
        Waveform.ClipPlayRequested += clip => { SelectClip(clip); StartPlayback(clip.Start, clip.End, clip); };
        Waveform.ClipSaveRequested += async clip => { SelectClip(clip); await SaveClipAsync(clip, forceDialog: true); };
        Waveform.ClipRemoveRequested += RemoveClip;
        Waveform.ClipVideoSaveRequested += async clip => { SelectClip(clip); await SaveVideoAsync(clip); };
        Waveform.ClipIndexPictureRequested += async clip => { SelectClip(clip); await SaveIndexPictureAsync(clip); };
        Waveform.ClipAllFramesRequested += async clip => { SelectClip(clip); await SaveAllFramesAsync(clip); };
        Waveform.ClipEditCompleted += clip => { if (clip == _activeClip) RefreshSelectionPreview(); };
        _videoDrawing.Player = _player;
        _videoDrawing.Rect = new Rect(0, 0, 16, 9);
        VideoImage.Source = new DrawingImage(_videoDrawing);
        _playbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
        _playbackTimer.Tick += PlaybackTimer_Tick;
        _player.MediaEnded += (_, _) => AdvanceOrStopPlayback();
        _player.MediaOpened += (_, _) => { if (_player.NaturalVideoWidth > 0 && _player.NaturalVideoHeight > 0) _videoDrawing.Rect = new Rect(0, 0, _player.NaturalVideoWidth, _player.NaturalVideoHeight); };
        _player.MediaFailed += (_, e) => { StopPlayback(); ShowError("Playback failed.\n\n" + e.ErrorException.Message); };
        Loaded += MainWindow_Loaded;
        Closing += OnClosing;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_startupHandled) return;
        _startupHandled = true;
        var arguments = (Application.Current as App)?.StartupArguments ?? [];
        if (arguments.Length == 1) await LoadSourceAsync(arguments[0]);
        else if (arguments.Length > 1) ShowError("Provide one MP3 or MP4 file path. Put paths containing spaces in quotes.");
    }

    private async void LoadFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open audio or video file",
            Filter = "Audio and video (*.mp3;*.mp4)|*.mp3;*.mp4|MP3 audio (*.mp3)|*.mp3|MP4 video (*.mp4)|*.mp4",
            CheckFileExists = true,
            InitialDirectory = _lastOpenFolder,
        };
        if (dialog.ShowDialog(this) != true) return;
        await LoadSourceAsync(dialog.FileName);
    }

    private async void AppendFile_Click(object sender, RoutedEventArgs e)
    {
        if (_sourceFile is null || _isBusy) return;
        var dialog = new OpenFileDialog { Title = "Append audio or video", Filter = "Audio and video (*.mp3;*.mp4)|*.mp3;*.mp4", CheckFileExists = true, InitialDirectory = _lastOpenFolder };
        if (dialog.ShowDialog(this) != true) return;
        await AppendSourceAsync(dialog.FileName);
    }

    private async Task AppendSourceAsync(string fileName)
    {
        if (_sourceFile is null || _isBusy) return;
        var path = Path.GetFullPath(fileName);
        string? temporary = null;
        try
        {
            StopPlayback(); SetBusy(true, "Appending file and preparing the timeline…");
            var durationTask = AudioTools.GetDurationAsync(path);
            var videoTask = AudioTools.HasVideoAsync(path);
            await Task.WhenAll(durationTask, videoTask);
            var parts = _sourceParts.Append(new AudioTools.SourcePart(path, durationTask.Result, videoTask.Result)).ToArray();
            var hasVideo = parts.Any(p => p.HasVideo);
            var seconds = parts.Sum(p => p.Duration);
            var minimumBytes = seconds * (hasVideo ? 32000 : 192000) + 64 * 1024 * 1024;
            long? available = null;
            try { available = new DriveInfo(Path.GetPathRoot(Path.GetTempPath())!).AvailableFreeSpace; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
            if (available is not null && available < minimumBytes) throw new IOException("There is not enough free space on the temporary drive to append these files.");
            var space = available is null ? "Free temporary disk space could not be checked." : $"Free temporary disk space: {available.Value / 1073741824d:0.0} GB.";
            var details = hasVideo
                ? "Video and audio will be re-encoded into a temporary file. Exporting may encode them again and reduce quality. Audio-only sections will show black video. The required space varies."
                : $"Audio will be decoded to a temporary 48 kHz stereo WAV file (approximately {seconds * 192000 / 1073741824d:0.00} GB).";
            if (!Confirm("Append to timeline", $"{details}\n\n{space}\nThe original files will not be changed. Continue?")) return;
            temporary = Path.Combine(Path.GetTempPath(), $"mediascissors-timeline-{Guid.NewGuid():N}" + (parts.Any(p => p.HasVideo) ? ".mp4" : ".wav"));
            var (token, progress) = BeginWork();
            await AudioTools.AppendSourcesAsync(parts, temporary, token, progress);
            token.ThrowIfCancellationRequested();
            var newDurationTask = AudioTools.GetDurationAsync(temporary);
            StatusLabel.Text = "Drawing the combined waveform…";
            WorkProgress.IsIndeterminate = true;
            var peaksTask = AudioTools.ReadPeaksAsync(temporary, cancellation: token);
            await Task.WhenAll(newDurationTask, peaksTask);
            token.ThrowIfCancellationRequested();
            var oldTemporary = _temporarySource;
            _player.Close();
            _sourceFile = _temporarySource = temporary; temporary = null;
            _sourceParts.Add(parts[^1]); _lastOpenFolder = Path.GetDirectoryName(path);
            _duration = newDurationTask.Result; _hasVideo = parts.Any(p => p.HasVideo);
            ++_previewGeneration; _firstFrameTime = _lastFrameTime = null;
            VideoStillImage.Source = FirstFrameImage.Source = LastFrameImage.Source = null;
            VideoPanel.Visibility = _hasVideo ? Visibility.Visible : Visibility.Collapsed;
            Waveform.CanSaveVideo = _hasVideo;
            FileLabel.Text = $"{OriginalSource}  (+{_sourceParts.Count - 1} appended)";
            FileLabel.ToolTip = string.Join("\n", _sourceParts.Select(p => p.Path));
            DurationLabel.Text = TimeFormat.Short(_duration); Waveform.Duration = _duration; Waveform.SetPeaks(peaksTask.Result);
            _player.Open(new Uri(_sourceFile));
            RefreshWaveform(); RefreshSelectionPreview();
            DeleteTemporarySource(oldTemporary);
            StatusLabel.Text = _hasVideo ? "File appended. The temporary combined timeline uses re-encoded video and audio." : "File appended to the timeline.";
        }
        catch (OperationCanceledException) { StatusLabel.Text = "Append canceled. The current timeline was kept."; }
        catch (Exception exception) { ShowError("Could not append the file. The current timeline was kept.\n\n" + exception.Message); }
        finally { DeleteTemporarySource(temporary); EndWork(); SetBusy(false); CloseAfterWork(); }
    }

    private static void DeleteTemporarySource(string? path)
    {
        if (path is null) return;
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private bool IsSourcePath(string path) => _sourceParts.Any(part => Path.GetFullPath(part.Path).Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)) ||
        (_sourceFile is not null && Path.GetFullPath(_sourceFile).Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = !_isBusy && GetDroppedFile(e.Data) is not null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Handled = true;
        if (_isBusy) return;
        var file = GetDroppedFile(e.Data);
        if (file is null) { StatusLabel.Text = "Drop one MP3 or MP4 file."; return; }
        await LoadSourceAsync(file);
    }

    private static string? GetDroppedFile(IDataObject data)
    {
        if (!data.GetDataPresent(DataFormats.FileDrop) || data.GetData(DataFormats.FileDrop) is not string[] { Length: 1 } files)
            return null;
        return IsSupportedSource(files[0]) && File.Exists(files[0]) ? files[0] : null;
    }

    private static bool IsSupportedSource(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase) || extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase);
    }

    private async Task LoadSourceAsync(string path)
    {
        if (_isBusy) return;
        try { path = Path.GetFullPath(path); }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            ShowError("Invalid file path: " + exception.Message);
            return;
        }
        if (!IsSupportedSource(path) || !File.Exists(path))
        {
            ShowError("Select an existing MP3 or MP4 file.\n\n" + path);
            return;
        }
        if (!AudioTools.IsFfmpegAvailable(out var message)) { ShowError(message); return; }
        if (_sourceFile is not null && _clips.Count > 0 && !Confirm("Replace current file?", "Loading a new file will discard the current segments and their edits. Continue?")) return;

        try
        {
            StopPlayback();
            SetBusy(true, "Reading audio and drawing waveform…");
            var durationTask = AudioTools.GetDurationAsync(path);
            var peaksTask = AudioTools.ReadPeaksAsync(path);
            var bitrateTask = AudioTools.GetAudioBitrateAsync(path);
            var sampleRateTask = AudioTools.GetAudioSampleRateAsync(path);
            var metadataTask = AudioTools.GetComfyMetadataAsync(path);
            var videoTask = AudioTools.HasVideoAsync(path);
            await Task.WhenAll(durationTask, peaksTask, bitrateTask, sampleRateTask, metadataTask, videoTask);

            var oldTemporary = _temporarySource;
            _player.Close();
            _sourceFile = path; _temporarySource = null;
            _sourceParts.Clear(); _sourceParts.Add(new AudioTools.SourcePart(path, durationTask.Result, videoTask.Result));
            _lastOpenFolder = Path.GetDirectoryName(path);
            _duration = durationTask.Result;
            _sourceSampleRate = sampleRateTask.Result;
            _hasVideo = videoTask.Result;
            ++_previewGeneration;
            _firstFrameTime = _lastFrameTime = null;
            VideoStillImage.Source = FirstFrameImage.Source = LastFrameImage.Source = null;
            VideoPanel.Visibility = _hasVideo ? Visibility.Visible : Visibility.Collapsed;
            Waveform.CanSaveVideo = _hasVideo;
            var metadata = metadataTask.Result;
            ComfyPanel.Visibility = metadata is null ? Visibility.Collapsed : Visibility.Visible;
            ComfyModels.Text = metadata is null ? "" : "Models: " + (metadata.Models.Count == 0 ? "not specified" : string.Join(", ", metadata.Models));
            ComfyPrompt.Text = metadata?.Prompt ?? "";
            FileLabel.Text = path;
            FileLabel.ToolTip = null;
            SourceBitrateLabel.Text = bitrateTask.Result is long bitrate
                ? $"Source audio bitrate: {bitrate / 1000.0:0.#} kbps"
                : "Source audio bitrate: unavailable";
            ConfigureSourceBitrate(bitrateTask.Result);
            DurationLabel.Text = TimeFormat.Short(_duration);
            Waveform.Duration = _duration;
            Waveform.SetPeaks(peaksTask.Result);
            _player.Open(new Uri(_sourceFile));
            DeleteTemporarySource(oldTemporary);

            _clips.Clear();
            var clip = NewClip(Path.GetFileNameWithoutExtension(OriginalSource ?? ""), 0, _duration);
            _clips.Add(clip);
            SelectClip(clip);
            MultipleToggle.IsChecked = false;
            RefreshWaveform();
            StatusLabel.Text = "Ready. Drag the highlighted segment on the waveform to adjust it.";
        }
        catch (Exception exception)
        {
            ShowError("The file could not be opened.\n\n" + exception.Message);
        }
        finally { SetBusy(false); }
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (_sourceFile is null) return;
        if (_isPlaying) { StopPlayback(resetPosition: true); return; }
        StartPlayback(0, null);
    }

    private void PlaySelected_Click(object sender, RoutedEventArgs e)
    {
        if (_activeClip is null) return;
        PlayOrStopClip(_activeClip);
    }

    private void StartPlayback(double start, double? stopAt, CutClip? clip = null, bool fromQueue = false)
    {
        if (_sourceFile is null) return;
        if (!fromQueue) _playQueue = null;
        if (_playingClip is not null) _playingClip.IsPlaying = false;
        _playingClip = clip;
        if (_playingClip is not null) _playingClip.IsPlaying = true;
        _stopAt = stopAt;
        _player.Position = TimeSpan.FromSeconds(start);
        _player.Play();
        _isPlaying = true;
        VideoStillImage.Visibility = Visibility.Collapsed;
        PlayButton.Content = "■  Stop";
        UpdateSelectedPlaybackButton();
        UpdateBatchControls();
        _playbackTimer.Start();
        Waveform.SetPlaybackPosition(start);
        StatusLabel.Text = stopAt is null ? "Playing…" : "Playing current segment…";
        if (_hasVideo && VideoExpander.IsExpanded) _ = UpdateVideoFramesAsync(start, stopAt ?? _duration);
    }

    private void SelectAllClips_Click(object sender, RoutedEventArgs e)
    {
        var include = !_clips.All(clip => clip.IncludeInPlayback);
        foreach (var clip in _clips) clip.IncludeInPlayback = include;
        UpdateBatchControls();
    }

    private void ClipIncluded_Click(object sender, RoutedEventArgs e) => UpdateBatchControls();

    private void PlayAllSelected_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _sourceFile is null) return;
        if (_playQueue is not null && !_playingAllSegments) { StopPlayback(); return; }
        var selected = _clips.Where(clip => clip.IncludeInPlayback).OrderBy(clip => clip.Start).ToArray();
        if (selected.Length == 0) { StatusLabel.Text = "Select at least one segment to play."; return; }
        _playingAllSegments = false;
        _playQueue = new Queue<CutClip>(selected);
        AdvanceOrStopPlayback();
    }

    private void PlayAllSegments_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _sourceFile is null) return;
        if (_playQueue is not null && _playingAllSegments) { StopPlayback(); return; }
        var clips = _clips.OrderBy(clip => clip.Start).ToArray();
        if (clips.Length == 0) return;
        _playingAllSegments = true;
        _playQueue = new Queue<CutClip>(clips);
        AdvanceOrStopPlayback();
    }

    private void AdvanceOrStopPlayback()
    {
        while (_playQueue is { Count: > 0 })
        {
            var clip = _playQueue.Dequeue();
            if (!_clips.Contains(clip)) continue;
            SelectClip(clip);
            StartPlayback(clip.Start, clip.End, clip, fromQueue: true);
            return;
        }
        StopPlayback();
    }

    private void VideoExpander_Expanded(object sender, RoutedEventArgs e)
    {
        if (!_hasVideo) return;
        var start = _isPlaying ? (_playingClip?.Start ?? 0) : (_activeClip?.Start ?? 0);
        var end = _isPlaying ? (_stopAt ?? _duration) : (_activeClip?.End ?? _duration);
        _ = UpdateVideoFramesAsync(start, end);
    }

    private void ComfyResize_DragDelta(object sender, DragDeltaEventArgs e) => ResizePreview(ComfyPrompt, e.VerticalChange, 48);
    private void VideoResize_DragDelta(object sender, DragDeltaEventArgs e) => ResizePreview(VideoPlaybackFrame, e.VerticalChange, 60);

    private void ResizePreview(FrameworkElement preview, double delta, double minimum)
    {
        if (!double.IsFinite(delta)) return;
        var current = double.IsFinite(preview.Height) ? preview.Height : preview.ActualHeight;
        var reserve = MultipleToggle.IsChecked == true ? 160d : 75d;
        var pendingGrowth = Math.Max(0, current - preview.ActualHeight);
        var available = Math.Max(0, WorkArea.ActualHeight - reserve - pendingGrowth);
        var maximum = Math.Max(minimum, Math.Min(600, current + available));
        preview.Height = Math.Clamp(current + delta, minimum, maximum);
    }

    private async Task UpdateVideoFramesAsync(double start, double end)
    {
        if (!_hasVideo || _sourceFile is null) return;
        var generation = ++_previewGeneration;
        var source = _sourceFile;
        _firstFrameTime = _lastFrameTime = null;
        VideoStillImage.Source = FirstFrameImage.Source = LastFrameImage.Source = null;
        try
        {
            var first = AudioTools.ReadVideoFrameAsync(source, start);
            var lastTime = Math.Max(start, end - .04);
            var last = AudioTools.ReadVideoFrameAsync(source, lastTime);
            await Task.WhenAll(first, last);
            var lastBytes = last.Result;
            for (var offset = .08; lastBytes.Length == 0 && offset <= .64; offset *= 2)
            {
                lastTime = Math.Max(start, end - offset);
                lastBytes = await AudioTools.ReadVideoFrameAsync(source, lastTime);
                if (lastTime == start) break;
            }
            if (generation != _previewGeneration) return;
            VideoStillImage.Source = FirstFrameImage.Source = DecodeImage(first.Result);
            LastFrameImage.Source = DecodeImage(lastBytes);
            _firstFrameTime = FirstFrameImage.Source is null ? null : start;
            _lastFrameTime = LastFrameImage.Source is null ? null : lastTime;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or NotSupportedException)
        {
            if (generation == _previewGeneration) StatusLabel.Text = "Could not load video preview frames: " + exception.Message.Split('\n', '\r')[0];
        }
    }

    private static BitmapImage? DecodeImage(byte[] bytes)
    {
        if (bytes.Length == 0) return null;
        using var stream = new MemoryStream(bytes);
        var image = new BitmapImage();
        image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = stream; image.EndInit(); image.Freeze();
        return image;
    }

    private void FramePicture_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not Border border || border.ContextMenu?.Items[0] is not MenuItem item) return;
        item.IsEnabled = !_isBusy && _sourceFile is not null &&
            (border == FirstVideoFrame ? _firstFrameTime is not null : _lastFrameTime is not null);
    }

    private async void SaveFramePicture_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _sourceFile is null || sender is not MenuItem item) return;
        var first = Equals(item.Tag, "first");
        var time = first ? _firstFrameTime : _lastFrameTime;
        if (time is null) return;
        var source = _sourceFile;
        var baseName = _activeClip?.Name ?? Path.GetFileNameWithoutExtension(source);
        var safeName = Path.GetFileNameWithoutExtension(FilenameFormatter.Format(baseName,
            Math.Max(1, _activeClip is null ? 1 : _clips.IndexOf(_activeClip) + 1), _activeClip?.Language, SelectedBitrate(), _settings));
        var dialog = new SaveFileDialog
        {
            Title = first ? "Save first frame" : "Save last frame",
            Filter = "PNG image (*.png)|*.png", DefaultExt = ".png", AddExtension = true,
            FileName = $"{safeName}_{(first ? "first" : "last")}.png",
            InitialDirectory = _lastSaveFolder ?? Path.GetDirectoryName(source), OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return;
        if (IsSourcePath(dialog.FileName)) { ShowError("Choose a different filename so the source file is preserved."); return; }
        _lastSaveFolder = Path.GetDirectoryName(dialog.FileName);
        try
        {
            SetBusy(true, "Saving picture…");
            var bytes = await AudioTools.ReadVideoFramePngAsync(source, time.Value);
            if (bytes.Length == 0) throw new InvalidOperationException("No video frame was found.");
            await File.WriteAllBytesAsync(dialog.FileName, bytes);
            StatusLabel.Text = $"Saved {Path.GetFileName(dialog.FileName)}";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        { ShowError("Could not save the picture.\n\n" + exception.Message); }
        finally { SetBusy(false); }
    }

    private void PlaybackTimer_Tick(object? sender, EventArgs e)
    {
        if (!_isPlaying) return;
        var position = _player.Position.TotalSeconds;
        Waveform.SetPlaybackPosition(position);
        if (_stopAt is not null && position >= _stopAt.Value)
        {
            _player.Position = TimeSpan.FromSeconds(_stopAt.Value);
            AdvanceOrStopPlayback();
        }
    }

    private void StopPlayback(bool resetPosition = false)
    {
        if (resetPosition)
        {
            _player.Stop();
            Waveform.SetPlaybackPosition(0);
        }
        else _player.Pause();
        _isPlaying = false;
        _playQueue = null;
        _playingAllSegments = false;
        VideoStillImage.Visibility = Visibility.Visible;
        if (_playingClip is not null) _playingClip.IsPlaying = false;
        _playingClip = null;
        PlayButton.Content = "▶  Play";
        UpdateSelectedPlaybackButton();
        _stopAt = null;
        _playbackTimer.Stop();
        UpdateBatchControls();
        if (_sourceFile is not null && !_isBusy) StatusLabel.Text = "Ready";
    }

    private void Waveform_SelectionChanged(object? sender, EventArgs e)
    {
        UpdateSelectionText();
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Waveform.Zoom(1.5);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Waveform.Zoom(1 / 1.5);
    private void ZoomFit_Click(object sender, RoutedEventArgs e) => Waveform.Fit();
    private void ZoomScroll_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_updatingZoom && Waveform is not null) Waveform.SetViewStart(e.NewValue);
    }
    private void Waveform_ViewportChanged(object? sender, EventArgs e)
    {
        if (ZoomScroll is null || ZoomLabel is null) return;
        _updatingZoom = true;
        ZoomScroll.Maximum = Math.Max(0, Waveform.Duration - Waveform.ViewLength);
        ZoomScroll.Value = Math.Min(ZoomScroll.Maximum, Waveform.ViewStart);
        ZoomScroll.Visibility = ZoomScroll.Maximum > .001 ? Visibility.Visible : Visibility.Collapsed;
        ZoomLabel.Text = $"{Waveform.ZoomLevel:0.#}×";
        _updatingZoom = false;
    }

    private void MultipleToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_restoringMultipleToggle) return;
        var multiple = MultipleToggle.IsChecked == true;
        if (!multiple && _clips.Count > 1 && !Confirm("Turn off multiple segments?", $"This will remove {_clips.Count - 1} segments and their edits. The first segment will be kept. Continue?"))
        {
            _restoringMultipleToggle = true;
            try { MultipleToggle.IsChecked = true; } finally { _restoringMultipleToggle = false; }
            return;
        }
        MultiplePanel.Visibility = multiple ? Visibility.Visible : Visibility.Collapsed;
        if (EditTagsButton is not null) EditTagsButton.Visibility = multiple ? Visibility.Collapsed : Visibility.Visible;
        if (!multiple && _playQueue is not null) StopPlayback();
        if (!multiple && _clips.Count == 0 && _sourceFile is not null)
        {
            var clip = NewClip(Path.GetFileNameWithoutExtension(OriginalSource ?? ""), 0, _duration);
            _clips.Add(clip);
            SelectClip(clip);
        }
        else if (!multiple && _clips.Count > 1)
        {
            var first = _clips[0];
            if (_playingClip is not null && _playingClip != first) StopPlayback();
            while (_clips.Count > 1) _clips.RemoveAt(_clips.Count - 1);
            SelectClip(first);
        }
        RefreshWaveform();
    }

    private void AddClip_Click(object sender, RoutedEventArgs e)
    {
        if (_sourceFile is null || _isBusy) return;
        (double Start, double End)? range = _clips.Count == 0 && MultipleToggle.IsChecked != true
            ? (0, _duration)
            : FramePlacement.FindGap(_duration, _clips.Select(clip => (clip.Start, clip.End)), _activeClip?.End);
        if (range is null) { StatusLabel.Text = "No empty space is large enough for a new segment."; return; }
        var clip = NewClip($"{Path.GetFileNameWithoutExtension(OriginalSource)}_{_clips.Count + 1:00}", range.Value.Start, range.Value.End);
        var index = 0;
        while (index < _clips.Count && _clips[index].Start <= clip.Start) index++;
        _clips.Insert(index, clip);
        SelectClip(clip);
        RefreshWaveform();
        StatusLabel.Text = "Added a segment in the available space.";
    }

    private async void AutoSplit_Click(object sender, RoutedEventArgs e)
    {
        if (_sourceFile is null) return;
        if (!SettingsStore.TryParsePause(PauseBox.Text, out var pause))
        {
            MessageBox.Show(this, "Enter auto or a pause length from 0.001 to 86400 seconds, for example 0.45.", "Invalid pause length", MessageBoxButton.OK, MessageBoxImage.Warning);
            PauseBox.Focus();
            PauseBox.SelectAll();
            return;
        }
        if (_clips.Count > 0 && !Confirm("Replace current segments?", "Automatic splitting will replace the current segments and their edits. Continue?")) return;
        try
        {
            StopPlayback();
            SetBusy(true, "Detecting pauses and creating segments…");
            var ranges = await AudioTools.FindPauseSplitsAsync(_sourceFile, _duration, pause);
            if (ranges.Count == 0)
            {
                StatusLabel.Text = "No non-silent segments were detected. Try making cuts manually.";
                return;
            }
            _clips.Clear();
            var stem = Path.GetFileNameWithoutExtension(OriginalSource);
            foreach (var (range, index) in ranges.Select((range, index) => (range, index + 1)))
                _clips.Add(NewClip($"{stem}_{index:000}", range.Start, range.End));
            SelectClip(_clips[0]);
            RefreshWaveform();
            var pauseDescription = pause is null ? "automatic pause" : $"{pause.Value.ToString("0.################", CultureInfo.CurrentCulture)}-second pause";
            StatusLabel.Text = $"Created {_clips.Count} segment{(_clips.Count == 1 ? string.Empty : "s")} using {pauseDescription}.";
        }
        catch (Exception exception) { ShowError("Could not split by pauses.\n\n" + exception.Message); }
        finally { SetBusy(false); }
    }

    private void ClipRow_Click(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is CutClip clip) SelectClip(clip);
    }

    private void PlayClip_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not CutClip clip) return;
        SelectClip(clip);
        PlayOrStopClip(clip);
    }

    private void PlayOrStopClip(CutClip clip)
    {
        if (_isPlaying && _playingClip == clip) StopPlayback();
        else StartPlayback(clip.Start, clip.End, clip);
    }

    private async void Recognize_Click(object sender, RoutedEventArgs e)
    {
        if (_sourceFile is null || _clips.Count == 0) return;
        var clips = _clips.ToArray();
        var ranges = clips.Select(clip => new VoiceRecognition.Range(clip.Start, clip.End)).ToArray();
        var language = (LanguageBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "auto";
        var transliterate = _settings.Transliterate;
        try
        {
            StopPlayback();
            SetBusy(true, "Recognizing voice… The first run may download the speech model.");
            var result = await VoiceRecognition.RecognizeAsync(_sourceFile, language, ranges, transliterate, device: _settings.RecognitionDevice);
            if (result.Results.Length != clips.Length) throw new InvalidOperationException("Speech recognition returned an unexpected number of results.");
            var recognized = 0;
            for (var i = 0; i < clips.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(result.Results[i].Name)) continue;
                clips[i].Title = result.Results[i].Text;
                var phrase = _settings.UseUnderscores ? result.Results[i].Name : result.Results[i].Name.Replace('_', ' ');
                var separator = _settings.UseUnderscores ? "_" : " ";
                clips[i].Name = _settings.KeepNumber ? $"{i + 1:000}{separator}{phrase}" : phrase;
                clips[i].Language = result.Language;
                recognized++;
            }
            StatusLabel.Text = $"Recognized {recognized} of {clips.Length} segments ({result.Language}) using Whisper small on {result.Device?.ToUpperInvariant() ?? "CPU"}. {result.Notice}";
            _lastRecognitionDetails = $"Last run: {result.Device?.ToUpperInvariant() ?? "CPU"}; language {result.Language}.\n{result.Notice}";
        }
        catch (Exception exception) { ShowError("Could not recognize voice.\n\n" + exception.Message); }
        finally { SetBusy(false); }
    }

    private async void SaveSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = ClipsForSave();
        if (_sourceFile is null || selected.Length == 0 || _isBusy) return;
        var options = new SaveSelectionWindow(_hasVideo, selected.Select(clip => clip.Length)) { Owner = this };
        if (options.ShowDialog() != true) return;
        if (options.Merge) await SaveMergedAsync(selected, options.Video, options.Timing);
        else if (!options.Timing.IsDefault) await SaveProcessedSeparatelyAsync(selected, options.Video, options.Timing);
        else if (options.Video) SaveAllVideo_Click(sender, e);
        else if (MultipleToggle.IsChecked == true) SaveAll_Click(sender, e);
        else if (_activeClip is not null) await SaveClipAsync(_activeClip);
    }

    private async void SaveClip_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not CutClip clip) return;
        SelectClip(clip);
        await SaveClipAsync(clip);
    }

    private async Task SaveMergedAsync(CutClip[] clips, bool video, AudioTools.ExportTiming? timing = null)
    {
        if (_sourceFile is null || clips.Length == 0 || _isBusy || (video && !_hasVideo)) return;
        clips = clips.OrderBy(clip => clip.Start).ToArray();
        var quality = SelectedBitrate();
        var extension = video ? ".mp4" : ".mp3";
        var baseName = Path.ChangeExtension(FilenameFormatter.Format(clips[0].Name, _clips.IndexOf(clips[0]) + 1, clips[0].Language, quality, _settings), extension);
        var folder = ConfiguredSaveFolder();
        string target;
        var overwrite = false;
        if (folder is null)
        {
            var dialog = new SaveFileDialog { Title = clips.Length == 1 ? "Save segment" : "Save merged segments", Filter = video ? "MP4 video (*.mp4)|*.mp4" : "MP3 audio (*.mp3)|*.mp3", DefaultExt = extension, AddExtension = true,
                FileName = baseName, InitialDirectory = _lastSaveFolder ?? Path.GetDirectoryName(OriginalSource), OverwritePrompt = true };
            if (dialog.ShowDialog(this) != true) return;
            target = dialog.FileName; folder = Path.GetDirectoryName(target)!; overwrite = true;
        }
        else
        {
            if (!Directory.Exists(folder)) { ShowError("The configured save folder is not available: " + folder); return; }
            target = Path.Combine(folder, baseName);
            for (var suffix = 2; Path.Exists(target); suffix++) target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(baseName)}_{suffix:000}{extension}");
        }
        _lastSaveFolder = folder;
        if (IsSourcePath(target)) { ShowError("Choose a different filename so the source file is preserved."); return; }
        var tags = clips.Length == 1 ? TagsFor(clips[0]) : _settings.AddTags
            ? new AudioTools.TrackTags(string.Join(" ", clips.Select(c => c.Title).Where(t => !string.IsNullOrWhiteSpace(t))), _settings.DefaultArtist, _settings.DefaultAlbum) : null;
        try
        {
            SetBusy(true, clips.Length == 1 ? "Saving segment…" : "Saving merged segments…");
            var (token, progress) = BeginWork();
            var kbps = int.Parse(quality[..^1], CultureInfo.InvariantCulture);
            await AudioTools.ExportMergedAsync(_sourceFile, target, clips.Select(c => new AudioTools.MediaRange(c.Start, c.End)).ToArray(), video, quality,
                AudioTools.Mp3SampleRateOverride(kbps, _sourceSampleRate), tags, AddVideoCover, overwrite, token, progress, timing);
            StatusLabel.Text = "Saved " + Path.GetFileName(target);
        }
        catch (OperationCanceledException) { StatusLabel.Text = "Export canceled. Existing files were kept."; }
        catch (Exception exception) { ShowError("Could not save merged segments.\n\n" + exception.Message); }
        finally { EndWork(); SetBusy(false); CloseAfterWork(); }
    }

    private async Task SaveProcessedSeparatelyAsync(CutClip[] clips, bool video, AudioTools.ExportTiming timing)
    {
        if (_sourceFile is null || _isBusy || clips.Length == 0 || (video && !_hasVideo)) return;
        if (clips.Length == 1 && ConfiguredSaveFolder() is null) { await SaveMergedAsync(clips, video, timing); return; }
        var folder = ConfiguredSaveFolder();
        if (folder is null)
        {
            var dialog = new OpenFolderDialog { Title = "Choose a folder for processed segments", InitialDirectory = _lastSaveFolder ?? Path.GetDirectoryName(OriginalSource), Multiselect = false };
            if (dialog.ShowDialog(this) != true) return;
            folder = dialog.FolderName;
        }
        if (!Directory.Exists(folder)) { ShowError("The configured save folder is not available: " + folder); return; }
        _lastSaveFolder = folder;
        var quality = SelectedBitrate();
        var kbps = int.Parse(quality[..^1], CultureInfo.InvariantCulture);
        var items = clips.Select(clip => new BatchExport.Item(FilenameFormatter.Format(clip.Name, _clips.IndexOf(clip) + 1, clip.Language, quality, _settings), clip.Start, clip.End, TagsFor(clip), AddVideoCover)).ToArray();
        try
        {
            SetBusy(true, "Saving processed segments…");
            var (token, progress) = BeginWork();
            var saved = await BatchExport.SaveProcessedAsync(_sourceFile, folder, items, video, quality, AudioTools.Mp3SampleRateOverride(kbps, _sourceSampleRate), timing, token, progress,
                (current, total, name) => StatusLabel.Text = $"Saving {current} of {total}: {name}…");
            StatusLabel.Text = $"Saved {saved.Count} {(video ? "MP4" : "MP3")} files in {folder}";
        }
        catch (OperationCanceledException) { StatusLabel.Text = "Export canceled. Completed files were kept."; }
        catch (BatchExport.BatchExportException exception) { ShowError($"Saved {exception.SavedCount} of {items.Length} files before an error.\n\n{exception.Message}"); }
        catch (Exception exception) { ShowError("Could not save processed segments.\n\n" + exception.Message); }
        finally { EndWork(); SetBusy(false); CloseAfterWork(); }
    }

    private void RemoveClip_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not CutClip clip) return;
        RemoveClip(clip);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var focus = Keyboard.FocusedElement;
        if (CanDeleteFrame(e.Key, e.IsRepeat, Keyboard.Modifiers, _isBusy, _activeClip, focus))
        {
            RemoveClip(_activeClip!);
            e.Handled = true;
            return;
        }
        if (!CanUseFrameShortcut(e.Key, e.IsRepeat, Keyboard.Modifiers, _isBusy,
            MultipleToggle.IsChecked == true, _sourceFile is not null, _activeClip, focus)) return;
        if (e.Key == Key.Insert) AddClip_Click(this, new RoutedEventArgs());
        else PlayOrStopClip(_activeClip!);
        e.Handled = true;
    }

    private static bool CanUseFrameShortcut(Key key, bool isRepeat, ModifierKeys modifiers, bool busy,
        bool multiple, bool hasSource, CutClip? active, IInputElement? focused) =>
        !isRepeat && modifiers == ModifierKeys.None && !busy && multiple && hasSource &&
        focused is not TextBoxBase && focused is not PasswordBox && focused is not ButtonBase &&
        focused is not ComboBox && focused is not Slider && focused is not MenuItem &&
        (key == Key.Insert || ((key == Key.Enter || key == Key.Space) && active is not null));

    private static bool CanDeleteFrame(Key key, bool isRepeat, ModifierKeys modifiers, bool busy,
        CutClip? active, IInputElement? focused) =>
        key == Key.Delete && !isRepeat && modifiers == ModifierKeys.None && !busy && active is not null &&
        focused is not TextBoxBase && focused is not PasswordBox;

    private void RemoveClip(CutClip clip)
    {
        var index = _clips.IndexOf(clip);
        if (index < 0) return;
        if (_playingClip == clip) StopPlayback();
        _clips.RemoveAt(index);
        if (_activeClip == clip) SelectClip(_clips.Count == 0 ? null : _clips[Math.Min(index, _clips.Count - 1)]);
        RefreshWaveform();
        StatusLabel.Text = "Segment removed.";
    }

    private async void SaveAll_Click(object sender, RoutedEventArgs e)
    {
        var selected = ClipsForSave();
        if (_sourceFile is null || selected.Length == 0 || _isBusy) return;
        var folder = ConfiguredSaveFolder();
        if (folder is null)
        {
            var dialog = new OpenFolderDialog { Title = "Choose a folder for selected MP3 segments", InitialDirectory = _lastSaveFolder ?? Path.GetDirectoryName(OriginalSource), Multiselect = false };
            if (dialog.ShowDialog(this) != true) return;
            folder = dialog.FolderName;
        }
        if (!Directory.Exists(folder)) { ShowError("The configured save folder is not available: " + folder); return; }
        _lastSaveFolder = folder;
        var quality = SelectedBitrate();
        var kbps = int.Parse(quality[..^1], CultureInfo.InvariantCulture);
        var sampleRate = AudioTools.Mp3SampleRateOverride(kbps, _sourceSampleRate);
        var items = selected.Select(clip => new BatchExport.Item(FilenameFormatter.Format(clip.Name, _clips.IndexOf(clip) + 1, clip.Language, quality, _settings), clip.Start, clip.End, TagsFor(clip), AddVideoCover)).ToArray();
        try
        {
            SetBusy(true, "Saving segments…");
            var saved = await BatchExport.SaveAsync(_sourceFile, folder, items, quality, sampleRate,
                (current, total, name) => StatusLabel.Text = $"Saving {current} of {total}: {name}…");
            StatusLabel.Text = $"Saved {saved.Count} MP3 files in {folder}";
        }
        catch (BatchExport.BatchExportException exception)
        {
            ShowError($"Saved {exception.SavedCount} of {items.Length} files before an error. Remaining files were not saved. A partial file may remain.\n\n{exception.Message}");
        }
        catch (Exception exception) { ShowError("Could not save selected segments.\n\n" + exception.Message); }
        finally { SetBusy(false); }
    }

    private async void SaveAllVideo_Click(object sender, RoutedEventArgs e)
    {
        var selected = ClipsForSave();
        if (_sourceFile is null || !_hasVideo || selected.Length == 0 || _isBusy) return;
        if (MultipleToggle.IsChecked != true && ConfiguredSaveFolder() is null) { await SaveVideoAsync(selected[0]); return; }
        var folder = ConfiguredSaveFolder();
        if (folder is null)
        {
            var dialog = new OpenFolderDialog { Title = "Choose a folder for selected MP4 segments", InitialDirectory = _lastSaveFolder ?? Path.GetDirectoryName(OriginalSource), Multiselect = false };
            if (dialog.ShowDialog(this) != true) return;
            folder = dialog.FolderName;
        }
        if (!Directory.Exists(folder)) { ShowError("The configured save folder is not available: " + folder); return; }
        _lastSaveFolder = folder;
        var quality = SelectedBitrate();
        var items = selected.Select(clip => new BatchExport.VideoItem(
            Path.ChangeExtension(FilenameFormatter.Format(clip.Name, _clips.IndexOf(clip) + 1, clip.Language, quality, _settings), ".mp4"), clip.Start, clip.End)).ToArray();
        try
        {
            SetBusy(true, "Saving video segments…");
            var saved = await BatchExport.SaveVideosAsync(_sourceFile, folder, items,
                (current, total, name) => StatusLabel.Text = $"Saving video {current} of {total}: {name}…");
            StatusLabel.Text = $"Saved {saved.Count} MP4 files in {folder}";
        }
        catch (BatchExport.BatchExportException exception)
        { ShowError($"Saved {exception.SavedCount} of {items.Length} videos before an error. Remaining files were not saved.\n\n{exception.Message}"); }
        catch (Exception exception) { ShowError("Could not save selected video segments.\n\n" + exception.Message); }
        finally { SetBusy(false); }
    }

    private async Task SaveClipAsync(CutClip clip, bool forceDialog = false)
    {
        if (_sourceFile is null) return;
        var quality = SelectedBitrate();
        var fileName = FilenameFormatter.Format(clip.Name, Math.Max(1, _clips.IndexOf(clip) + 1), clip.Language, quality, _settings);
        var folder = forceDialog ? null : ConfiguredSaveFolder();
        if (folder is not null)
        {
            if (!Directory.Exists(folder)) { ShowError("The configured save folder is not available: " + folder); return; }
            _lastSaveFolder = folder;
            try
            {
                SetBusy(true, $"Saving {fileName}…");
                var kbps = int.Parse(quality[..^1], CultureInfo.InvariantCulture);
                var saved = await BatchExport.SaveAsync(_sourceFile, folder, [new BatchExport.Item(fileName, clip.Start, clip.End, TagsFor(clip), AddVideoCover)], quality, AudioTools.Mp3SampleRateOverride(kbps, _sourceSampleRate));
                StatusLabel.Text = $"Saved {Path.GetFileName(saved[0])}";
            }
            catch (Exception exception) { ShowError("Could not save the MP3 file.\n\n" + exception.Message); }
            finally { SetBusy(false); }
            return;
        }
        var dialog = new SaveFileDialog
        {
            Title = "Save MP3 segment",
            Filter = "MP3 audio (*.mp3)|*.mp3",
            DefaultExt = ".mp3",
            AddExtension = true,
            FileName = fileName,
            InitialDirectory = _lastSaveFolder ?? Path.GetDirectoryName(OriginalSource),
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        _lastSaveFolder = Path.GetDirectoryName(dialog.FileName);
        if (IsSourcePath(dialog.FileName))
        {
            ShowError("Choose a different file name so the source file is preserved.");
            return;
        }
        try
        {
            SetBusy(true, $"Saving {Path.GetFileName(dialog.FileName)}…");
            var kbps = int.Parse(quality[..^1], System.Globalization.CultureInfo.InvariantCulture);
            var sampleRate = AudioTools.Mp3SampleRateOverride(kbps, _sourceSampleRate);
            await AudioTools.ExportMp3Async(_sourceFile, dialog.FileName, clip.Start, clip.End, quality, sampleRate, tags: TagsFor(clip), coverArt: AddVideoCover);
            StatusLabel.Text = $"Saved {Path.GetFileName(dialog.FileName)}";
        }
        catch (Exception exception) { ShowError("Could not save the MP3 file.\n\n" + exception.Message); }
        finally { SetBusy(false); }
    }

    private void SelectClip(CutClip? clip)
    {
        if (_activeClip is not null && _activeClip != clip) _activeClip.IsSelected = false;
        _activeClip = clip;
        if (clip is not null) clip.IsSelected = true;
        Waveform.SetActiveClip(clip);
        UpdateSelectedPlaybackButton();
        UpdateSelectionText();
        if (clip is null)
        {
            ++_previewGeneration;
            _firstFrameTime = _lastFrameTime = null;
            VideoStillImage.Source = FirstFrameImage.Source = LastFrameImage.Source = null;
        }
        else RefreshSelectionPreview();
    }

    private void RefreshSelectionPreview()
    {
        if (_hasVideo && VideoExpander.IsExpanded && _activeClip is not null)
            _ = UpdateVideoFramesAsync(_activeClip.Start, _activeClip.End);
    }

    private void UpdateSelectedPlaybackButton()
    {
        PlaySelectionButton.Content = _isPlaying && _playingClip is not null && _playingClip == _activeClip
            ? "■  Stop current" : "▶  Play current";
    }

    private void SelectClip_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is CutClip clip) SelectClip(clip);
    }

    private void RefreshWaveform()
    {
        Waveform.SetClips(_clips, _activeClip);
        UpdateSelectionText();
    }

    private void UpdateSelectionText()
    {
        UpdateBatchControls();
        if (EditTagsButton is not null) EditTagsButton.IsEnabled = !_isBusy && _activeClip is not null;
        if (RestoreSelectionButton is not null)
        {
            RestoreSelectionButton.Visibility = _sourceFile is not null && _clips.Count == 0 && MultipleToggle.IsChecked != true
                ? Visibility.Visible : Visibility.Collapsed;
            RestoreSelectionButton.IsEnabled = !_isBusy;
        }
        if (_activeClip is null)
        {
            SelectionTimeLabel.Text = "No segment selected";
            SelectionLengthLabel.Text = string.Empty;
            PlaySelectionButton.IsEnabled = false;
        }
        else
        {
            SelectionTimeLabel.Text = $"{TimeFormat.Short(_activeClip.Start)} – {TimeFormat.Short(_activeClip.End)}";
            SelectionLengthLabel.Text = TimeFormat.Short(_activeClip.Length);
            PlaySelectionButton.IsEnabled = !_isBusy;
        }
    }

    private CutClip[] ClipsForSave() => MultipleToggle.IsChecked == true
        ? _clips.Where(clip => clip.IncludeInPlayback).ToArray()
        : _activeClip is null ? [] : [_activeClip];

    private void UpdateBatchControls()
    {
        if (SelectAllClips is null || PlayAllSelectedButton is null || PlayAllSegmentsButton is null || SelectionSummary is null) return;
        var selected = _clips.Count(clip => clip.IncludeInPlayback);
        SelectAllClips.IsChecked = _clips.Count == 0 || selected == 0 ? false : selected == _clips.Count ? true : null;
        SelectAllClips.IsEnabled = !_isBusy && _sourceFile is not null && _clips.Count > 0;
        PlayAllSelectedButton.Content = _playQueue is not null && !_playingAllSegments ? "■ Stop all" : "▶ Play all selected";
        PlayAllSelectedButton.IsEnabled = !_isBusy && _sourceFile is not null && (_playQueue is not null || selected > 0);
        PlayAllSegmentsButton.Content = _playQueue is not null && _playingAllSegments ? "■ Stop segments" : "▶  Play all segments";
        PlayAllSegmentsButton.IsEnabled = !_isBusy && _sourceFile is not null && _clips.Count > 0;
        var clips = ClipsForSave();
        var saveCount = clips.Length;
        var duration = clips.Sum(clip => clip.Length);
        var kbps = int.Parse(SelectedBitrate()[..^1], CultureInfo.InvariantCulture);
        var bytes = duration * kbps * 1000 / 8;
        var size = bytes >= 1_000_000 ? $"{bytes / 1_000_000:0.##} MB" : $"{bytes / 1000:0.#} KB";
        SelectionSummary.Text = $"Selected: {TimeFormat.Short(duration)} · MP3 ≈ {size}";
        SaveSelectedButton.Content = MultipleToggle.IsChecked == true ? $"Save selected ({saveCount}) as…" : "Save current segment as…";
        SaveSelectedButton.IsEnabled = !_isBusy && _sourceFile is not null && saveCount > 0;
    }

    private CutClip NewClip(string name, double start, double end)
    {
        var color = ClipColors[_clips.Count % ClipColors.Length];
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return new CutClip(name, start, Math.Max(start + .001, end), brush);
    }

    private void ConfigureSourceBitrate(long? bitrate)
    {
        if (bitrate is null)
        {
            if (BitrateBox.SelectedItem == SourceBitrateOption) BitrateBox.SelectedIndex = 5;
            SourceBitrateOption.IsEnabled = false;
            SourceBitrateOption.Content = "Source bitrate unavailable";
            SourceBitrateOption.Tag = null;
            SourceBitrateOption.ToolTip = "The source audio stream does not report a bitrate.";
            return;
        }
        var target = AudioTools.NearestMp3Bitrate(bitrate.Value);
        SourceBitrateOption.IsEnabled = true;
        SourceBitrateOption.Content = $"Source → {target} kbps";
        SourceBitrateOption.Tag = $"{target}k";
        SourceBitrateOption.ToolTip = $"Source: {bitrate.Value / 1000.0:0.#} kbps. MP3 export uses the nearest supported constant bitrate ({target} kbps).";
    }

    private string SelectedBitrate() => (BitrateBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "192k";

    private void BitrateBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateBatchControls();

    private AudioTools.TrackTags EffectiveTags(CutClip clip)
    {
        var selected = LanguageBox.SelectedItem as ComboBoxItem;
        var languageAlbum = selected?.Tag?.ToString() != "auto" ? selected?.Content?.ToString() : null;
        return new AudioTools.TrackTags(clip.Title, clip.Artist ?? _settings.DefaultArtist, clip.Album ?? languageAlbum ?? _settings.DefaultAlbum);
    }

    private AudioTools.TrackTags? TagsFor(CutClip clip) => _settings.AddTags ? EffectiveTags(clip) : null;
    private bool AddVideoCover => _hasVideo && _settings.AddTags && _settings.AddCoverArt;

    private string FrameBaseName(CutClip clip) => Path.GetFileNameWithoutExtension(FilenameFormatter.Format(clip.Name,
        Math.Max(1, _clips.IndexOf(clip) + 1), clip.Language, SelectedBitrate(), _settings));

    private async Task SaveIndexPictureAsync(CutClip clip)
    {
        if (_sourceFile is null || !_hasVideo || _isBusy) return;
        var optionsDialog = new IndexPictureWindow(clip.Length) { Owner = this };
        if (optionsDialog.ShowDialog() != true || optionsDialog.Options is not { } options) return;
        var save = new SaveFileDialog { Title = "Save index picture", Filter = "PNG image (*.png)|*.png", DefaultExt = ".png", AddExtension = true,
            FileName = FrameBaseName(clip) + "_index.png", InitialDirectory = _lastSaveFolder ?? Path.GetDirectoryName(OriginalSource), OverwritePrompt = true };
        if (save.ShowDialog(this) != true) return;
        var source = _sourceFile;
        if (string.Equals(Path.GetFullPath(save.FileName), Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase)) { ShowError("Choose a different filename so the source file is preserved."); return; }
        _lastSaveFolder = Path.GetDirectoryName(save.FileName);
        var start = clip.Start; var end = clip.End;
        var progress = new FrameProgressWindow { Owner = this };
        try
        {
            SetBusy(true, "Creating index picture…");
            progress.Show();
            progress.Report("Finding video frames…");
            var frames = await AudioTools.GetVideoFrameTimesAsync(source, start, end, progress.Cancellation.Token);
            var report = new Progress<int>(count => progress.Report($"Preparing picture {count} of {options.Offsets.Length}…", count, options.Offsets.Length));
            await FrameIndexRenderer.SaveAsync(source, save.FileName, start, frames, options, progress.Cancellation.Token, report);
            StatusLabel.Text = $"Saved {Path.GetFileName(save.FileName)}";
        }
        catch (OperationCanceledException) { StatusLabel.Text = "Index picture canceled."; }
        catch (Exception exception) { ShowError("Could not create the index picture.\n\n" + exception.Message); }
        finally { progress.Finished = true; progress.Close(); progress.Cancellation.Dispose(); SetBusy(false); }
    }

    private async Task SaveAllFramesAsync(CutClip clip)
    {
        if (_sourceFile is null || !_hasVideo || _isBusy) return;
        var dialog = new OpenFolderDialog { Title = "Choose a parent folder for the video frames", InitialDirectory = _lastSaveFolder ?? Path.GetDirectoryName(OriginalSource), Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;
        var source = _sourceFile; var start = clip.Start; var end = clip.End;
        _lastSaveFolder = dialog.FolderName;
        var folder = Path.Combine(dialog.FolderName, FrameBaseName(clip) + "_frames_" + Guid.NewGuid().ToString("N")[..8]);
        var progress = new FrameProgressWindow { Owner = this };
        try
        {
            SetBusy(true, "Exporting video frames…");
            progress.Show();
            progress.Report("Counting video frames…");
            var counting = new Progress<int>(count => progress.Report($"Counting video frames… {count} found"));
            var frames = await AudioTools.GetVideoFrameTimesAsync(source, start, end, progress.Cancellation.Token, counting);
            if (frames.Length == 0) throw new InvalidOperationException("There are no video frames in this segment.");
            progress.Report($"Saving 0 of {frames.Length} frames…", 0, frames.Length);
            Directory.CreateDirectory(folder);
            var report = new Progress<int>(count => progress.Report($"Saving {count} of {frames.Length} frames…", count, frames.Length));
            await AudioTools.ExportAllVideoFramesAsync(source, folder, start, end, progress.Cancellation.Token, report);
            var saved = Directory.EnumerateFiles(folder, "frame_*.png").Count();
            StatusLabel.Text = $"Saved {saved} frames in {folder}";
        }
        catch (OperationCanceledException) { StatusLabel.Text = Directory.Exists(folder) ? $"Canceled. Partial frames remain in {folder}" : "Frame export canceled."; }
        catch (Exception exception) { ShowError($"Could not export video frames.\n\n{exception.Message}\n\nPartial frames, if any, remain in {folder}"); }
        finally { progress.Finished = true; progress.Close(); progress.Cancellation.Dispose(); SetBusy(false); }
    }

    private void VoiceInfo_Click(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "Model: Whisper small, multilingual (approximately 244 million parameters; 99 languages).\n" +
        "Engine: faster-whisper / CTranslate2. CPU uses int8; NVIDIA CUDA uses int8/float16.\n" +
        "The model (about 480 MB) is downloaded once on first use into the models folder; recognition then runs offline. Change the device in Settings.\n\n" +
        (_lastRecognitionDetails ?? "No recognition has been run this session."), "Voice recognition model", MessageBoxButton.OK, MessageBoxImage.Information);

    private async Task SaveVideoAsync(CutClip clip)
    {
        if (_sourceFile is null || !_hasVideo || _isBusy) return;
        var mp3Name = FilenameFormatter.Format(clip.Name, Math.Max(1, _clips.IndexOf(clip) + 1), clip.Language, SelectedBitrate(), _settings);
        var dialog = new SaveFileDialog { Title = "Save video segment", Filter = "MP4 video (*.mp4)|*.mp4", DefaultExt = ".mp4", AddExtension = true, FileName = Path.ChangeExtension(mp3Name, ".mp4"), InitialDirectory = _lastSaveFolder ?? Path.GetDirectoryName(OriginalSource), OverwritePrompt = true };
        if (dialog.ShowDialog(this) != true) return;
        if (IsSourcePath(dialog.FileName)) { ShowError("Choose a different filename so the source file is preserved."); return; }
        _lastSaveFolder = Path.GetDirectoryName(dialog.FileName);
        try { SetBusy(true, "Saving video segment…"); await AudioTools.ExportVideoAsync(_sourceFile, dialog.FileName, clip.Start, clip.End); StatusLabel.Text = $"Saved {Path.GetFileName(dialog.FileName)}"; }
        catch (Exception exception) { ShowError("Could not save the video segment.\n\n" + exception.Message); }
        finally { SetBusy(false); }
    }

    private void EditTags_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var clip = (sender as FrameworkElement)?.Tag as CutClip ?? _activeClip;
        if (clip is null) return;
        SelectClip(clip);
        var originalTitle = clip.Title ?? "";
        var dialog = new TagsWindow(EffectiveTags(clip)) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        clip.Title = dialog.TitleValue;
        clip.Artist = dialog.ArtistValue;
        clip.Album = dialog.AlbumValue;
        if (!string.Equals(originalTitle, clip.Title, StringComparison.Ordinal))
        {
            var name = FilenameFormatter.FromTitle(clip.Title, _settings.Transliterate, _settings.UseUnderscores);
            if (!string.IsNullOrEmpty(name))
            {
                var separator = _settings.UseUnderscores ? "_" : " ";
                clip.Name = _settings.KeepNumber ? $"{_clips.IndexOf(clip) + 1:000}{separator}{name}" : name;
            }
        }
    }

    private string? ConfiguredSaveFolder() => _settings.SaveMode switch
    {
        "Source" => OriginalSource is null ? null : Path.GetDirectoryName(OriginalSource),
        "Folder" => _settings.SaveFolder,
        _ => null,
    };

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(_settings) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        try
        {
            SettingsStore.Save(dialog.Result);
            _settings = dialog.Result;
            PauseBox.Text = _settings.DefaultPause;
            StatusLabel.Text = "Settings saved.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        { ShowError("Could not save settings.\n\n" + exception.Message); }
    }

    private void About_Click(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

    private void Subtitles_Click(object sender, RoutedEventArgs e)
    {
        if (_sourceFile is null || _isBusy) return;
        var language = (LanguageBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "auto";
        new SubtitleWindow(_sourceFile, _duration, _activeClip?.Start ?? 0, _activeClip?.End ?? _duration,
            _activeClip is not null, _hasVideo, language, _settings.RecognitionDevice, _lastSaveFolder, _settings, _sourceParts.Select(part => part.Path).ToArray())
            { Owner = this }.ShowDialog();
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _isBusy = busy;
        LoadButtonState(!busy);
        if (status is not null) StatusLabel.Text = status;
    }

    private void LoadButtonState(bool enabled)
    {
        LoadFileButton.IsEnabled = enabled;
        AppendFileButton.IsEnabled = enabled && _sourceFile is not null;
        SettingsButton.IsEnabled = enabled;
        SubtitlesButton.IsEnabled = enabled && _sourceFile is not null;
        PlayButton.IsEnabled = enabled && _sourceFile is not null;
        MultipleToggle.IsEnabled = enabled;
        EditTagsButton.IsEnabled = enabled && _activeClip is not null;
        RestoreSelectionButton.IsEnabled = enabled && _sourceFile is not null;
        PlaySelectionButton.IsEnabled = enabled && _activeClip is not null;
        BitrateBox.IsEnabled = enabled;
        ZoomInButton.IsEnabled = enabled && _sourceFile is not null;
        ZoomOutButton.IsEnabled = enabled && _sourceFile is not null;
        ZoomFitButton.IsEnabled = enabled && _sourceFile is not null;
        ZoomScroll.IsEnabled = enabled;
        MultiplePanel.IsEnabled = enabled && _sourceFile is not null;
        Waveform.IsEnabled = enabled;
        UpdateBatchControls();
    }

    private void ShowError(string message)
    {
        StatusLabel.Text = "An error occurred.";
        MessageBox.Show(this, message, "MediaScissors", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private bool Confirm(string title, string message) => ConfirmationHandler?.Invoke(title, message) ??
        MessageBox.Show(this, message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

    private (CancellationToken Token, IProgress<double> Progress) BeginWork()
    {
        var source = _workCancellation = new CancellationTokenSource();
        WorkProgress.IsIndeterminate = false; WorkProgress.Value = 0; WorkProgress.Visibility = Visibility.Visible;
        CancelWorkButton.IsEnabled = true; CancelWorkButton.Visibility = Visibility.Visible;
        return (source.Token, new Progress<double>(value => { if (_workCancellation == source) WorkProgress.Value = Math.Clamp(value * 100, 0, 100); }));
    }

    private void CancelWork_Click(object sender, RoutedEventArgs e)
    {
        CancelWorkButton.IsEnabled = false;
        StatusLabel.Text = "Canceling…";
        _workCancellation?.Cancel();
    }

    private void EndWork()
    {
        _workCancellation?.Dispose(); _workCancellation = null;
        WorkProgress.Visibility = CancelWorkButton.Visibility = Visibility.Collapsed;
    }

    private void CloseAfterWork()
    {
        if (_closeAfterCancellation) { _closeAfterCancellation = false; Dispatcher.BeginInvoke(Close); }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_isBusy)
        {
            e.Cancel = true;
            if (_workCancellation is not null && Confirm("Cancel and close?", "The current operation will be canceled. Close MediaScissors?"))
            { _closeAfterCancellation = true; CancelWork_Click(this, new RoutedEventArgs()); }
            else if (_workCancellation is null) StatusLabel.Text = "Please wait for the current operation to finish.";
            return;
        }
        _playbackTimer.Stop();
        _player.Close();
        DeleteTemporarySource(_temporarySource);
    }
}
