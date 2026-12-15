using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AudioCutter;

public partial class SubtitleWindow : Window
{
    private readonly string _source;
    private readonly string _displaySource;
    private readonly string[] _protectedSources;
    private readonly double _duration, _clipStart, _clipEnd;
    private readonly bool _hasVideo;
    private readonly string _device;
    private readonly ObservableCollection<SubtitleCue> _cues = [];
    private readonly LocalSubtitleTranslator _translator = new();
    private readonly AppSettings? _settings;
    private string? _lastFolder, _detectedLanguage, _translatedLanguage;
    private double _start, _end;
    private bool _busy, _generated;
    private CancellationTokenSource? _translationCancellation;
    private CancellationTokenSource? _recognitionCancellation;
    private readonly DispatcherTimer _progressTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Stopwatch _operationWatch = new();
    private double? _progressFraction;
    private string _progressText = "";
    private bool _checkingServer;
    private int _lastSkippedIndex = -1;
    private sealed class UiProgress<T>(Dispatcher dispatcher, Action<T> update) : IProgress<T>
    {
        public void Report(T value) { if (dispatcher.CheckAccess()) update(value); else dispatcher.Invoke(() => update(value)); }
    }

    public SubtitleWindow(string source, double duration, double clipStart, double clipEnd, bool hasClip, bool hasVideo, string language, string device, string? lastFolder, AppSettings? settings = null, IReadOnlyList<string>? protectedSources = null)
    {
        InitializeComponent();
        _source = source; _protectedSources = protectedSources?.Append(source).ToArray() ?? [source]; _displaySource = protectedSources?.FirstOrDefault() ?? source;
        _duration = duration; _clipStart = clipStart; _clipEnd = clipEnd; _hasVideo = hasVideo; _device = device; _lastFolder = lastFolder; _settings = settings;
        var bundled = Path.Combine(AppContext.BaseDirectory, "models", "translation", "model.gguf");
        var compact = Path.Combine(AppContext.BaseDirectory, "models", "translation", "Qwen3.5-4B-Q4_K_M.gguf");
        OfflineModelBox.Text = File.Exists(settings?.SubtitleTranslationModel) ? settings!.SubtitleTranslationModel : File.Exists(compact) ? compact : File.Exists(bundled) ? bundled : "";
        CurrentScope.IsEnabled = hasClip;
        ScopeBox.SelectedIndex = hasClip ? 1 : 0;
        SourceBox.Items.Add(new ComboBoxItem { Content = "Auto", Tag = "auto" });
        foreach (var (code, name) in LanguageCatalog.All.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            SourceBox.Items.Add(new ComboBoxItem { Content = name, Tag = code });
            TargetBox.Items.Add(new ComboBoxItem { Content = name, Tag = code });
        }
        SourceBox.SelectedIndex = 0;
        TargetBox.SelectedItem = TargetBox.Items.Cast<ComboBoxItem>().First(item => (string)item.Tag == "en");
        foreach (ComboBoxItem item in SourceBox.Items) if ((string)item.Tag == language) SourceBox.SelectedItem = item;
        CueList.ItemsSource = _cues;
        SaveVideoButton.IsEnabled = hasVideo;
        _progressTimer.Tick += (_, _) => UpdateProgressLabel();
        Closing += (_, e) => { if (_busy) { e.Cancel = true; EditorStatus.Text = "Please wait for the current operation to finish."; } };
    }

    private static string Choice(ComboBox box) => (string)((ComboBoxItem)box.SelectedItem).Tag;
    private void Scope_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_generated && EditorStatus is not null)
            EditorStatus.Text = "The new range takes effect after recognition. Existing subtitles and exports still use the previously recognized range.";
    }
    private void Busy(bool busy, string message)
    {
        _busy = busy; EditorStatus.Text = message;
        RecognizeButton.IsEnabled = RefreshModelsButton.IsEnabled = TranslateButton.IsEnabled = AddButton.IsEnabled =
            SaveSrtButton.IsEnabled = ScopeBox.IsEnabled = SourceBox.IsEnabled = TargetBox.IsEnabled = ModelBox.IsEnabled = ExportBox.IsEnabled = PreferGpuBox.IsEnabled =
            TranslationModeBox.IsEnabled = BrowseModelButton.IsEnabled = CheckServerButton.IsEnabled = BurnSubtitlesBox.IsEnabled = FindSkippedButton.IsEnabled = !busy;
        CueList.IsHitTestVisible = !busy;
        SaveVideoButton.IsEnabled = !busy && _hasVideo;
        if (busy)
        {
            _operationWatch.Restart(); _progressTimer.Start(); OperationProgress.Visibility = ProgressLabel.Visibility = Visibility.Visible;
            SetProgress(null, "Preparing…");
        }
        else { _progressTimer.Stop(); _operationWatch.Stop(); OperationProgress.Visibility = ProgressLabel.Visibility = Visibility.Collapsed; }
    }
    private void SetProgress(double? fraction, string text)
    {
        _progressFraction = fraction; _progressText = text;
        OperationProgress.IsIndeterminate = fraction is null;
        if (fraction is not null) OperationProgress.Value = Math.Clamp(fraction.Value * 100, 0, 99);
        UpdateProgressLabel();
    }
    private void UpdateProgressLabel()
    {
        var elapsed = _operationWatch.Elapsed;
        var remaining = _progressFraction is > .02 and < .99 ? TimeSpan.FromSeconds(elapsed.TotalSeconds * (1 - _progressFraction.Value) / _progressFraction.Value) : (TimeSpan?)null;
        ProgressLabel.Text = $"{_progressText} · elapsed {elapsed:hh\\:mm\\:ss}" + (remaining is not null ? $" · about {remaining.Value:hh\\:mm\\:ss} remaining" : "");
    }
    private void Error(Exception e) => MessageBox.Show(this, e.Message, "Subtitles", MessageBoxButton.OK, MessageBoxImage.Error);

    private async void Recognize_Click(object sender, RoutedEventArgs e)
    {
        if (_cues.Count > 0 && MessageBox.Show(this, "Replace the current subtitle text and edits?", "Subtitles", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var start = Choice(ScopeBox) == "current" ? _clipStart : 0;
        var end = Choice(ScopeBox) == "current" ? _clipEnd : _duration;
        try
        {
            Busy(true, "Recognizing speech locally. This may take a while…");
            _recognitionCancellation = new CancellationTokenSource();
            CancelRecognitionButton.IsEnabled = true;
            var count = 0;
            var progress = new UiProgress<VoiceRecognition.ProgressUpdate>(Dispatcher, update =>
            {
                if (!_busy || _recognitionCancellation is null) return;
                if (update.Text is null) SetProgress(null, update.Stage + "…");
                else { count++; SetProgress(Math.Clamp(update.End / (end - start), 0, .99), $"Recognized {count} lines ({update.Language}, {update.Device?.ToUpperInvariant()})"); }
            });
            var result = await VoiceRecognition.RecognizeAsync(_source, Choice(SourceBox), [new VoiceRecognition.Range(start, end)], device: _device, progress: progress, cancellation: _recognitionCancellation.Token);
            var segments = result.Results.FirstOrDefault()?.Segments ?? [];
            var next = segments.Where(segment => segment.End > segment.Start).Select(segment => new SubtitleCue {
                Start = Subtitles.FormatTime(Math.Clamp(segment.Start, 0, end - start)),
                End = Subtitles.FormatTime(Math.Clamp(segment.End, 0, end - start)), Original = segment.Text }).ToArray();
            _cues.Clear(); foreach (var cue in next) _cues.Add(cue);
            FindSkippedButton.Visibility = Visibility.Collapsed; _lastSkippedIndex = -1;
            _start = start; _end = end; _detectedLanguage = result.Language; _translatedLanguage = null; _generated = true;
            Busy(false, $"Recognized {_cues.Count} lines ({result.Language}) on {result.Device?.ToUpperInvariant() ?? "CPU"}. Edit times and text before saving. {result.Notice}");
        }
        catch (OperationCanceledException) when (_recognitionCancellation?.IsCancellationRequested == true) { Busy(false, "Recognition canceled. Existing subtitles were kept."); }
        catch (Exception ex) { Busy(false, "Recognition failed. Existing subtitles were kept."); Error(ex); }
        finally { CancelRecognitionButton.IsEnabled = false; _recognitionCancellation?.Dispose(); _recognitionCancellation = null; }
    }

    private void CancelRecognition_Click(object sender, RoutedEventArgs e)
    { CancelRecognitionButton.IsEnabled = false; _recognitionCancellation?.Cancel(); EditorStatus.Text = "Canceling recognition…"; }

    private async void Window_Loaded(object sender, RoutedEventArgs e) => await CheckServerAsync(false);
    private async void RefreshModels_Click(object sender, RoutedEventArgs e) => await CheckServerAsync(true);
    private async Task CheckServerAsync(bool manual)
    {
        if (_checkingServer) return;
        _checkingServer = true; CheckServerButton.IsEnabled = RefreshModelsButton.IsEnabled = false;
        try
        {
            if (manual && !_busy) EditorStatus.Text = "Checking LM Studio…";
            var selected = ModelBox.SelectedItem as string;
            var models = await _translator.GetModelsAsync();
            ModelBox.ItemsSource = models; ModelBox.SelectedItem = selected is not null && models.Contains(selected) ? selected : null;
            LmStudioPanel.Visibility = Visibility.Visible; CheckServerButton.Visibility = Visibility.Collapsed;
            ServerOnlyOption.Visibility = Visibility.Visible; ServerOnlyOption.IsEnabled = true;
            if (manual && !_busy) EditorStatus.Text = models.Length == 0 ? "LM Studio is available but has no models." : $"Found {models.Length} LM Studio models.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException)
        {
            LmStudioPanel.Visibility = Visibility.Collapsed; CheckServerButton.Visibility = Visibility.Visible;
            ServerOnlyOption.IsEnabled = false; ServerOnlyOption.Visibility = Visibility.Collapsed;
            if (Choice(TranslationModeBox) == "server") TranslationModeBox.SelectedIndex = 0;
            ModelBox.ItemsSource = null;
            if (manual && !_busy) EditorStatus.Text = "LM Studio is unavailable. Offline translation remains available.";
        }
        finally { _checkingServer = false; CheckServerButton.IsEnabled = RefreshModelsButton.IsEnabled = !_busy; }
    }

    private async void Translate_Click(object sender, RoutedEventArgs e)
    {
        if (!_generated || _cues.Count == 0) { Error(new InvalidOperationException("Recognize speech or add subtitle lines first.")); return; }
        var model = ModelBox.SelectedItem as string;
        var mode = Choice(TranslationModeBox);
        if (_detectedLanguage == "auto" && Choice(SourceBox) != "auto") _detectedLanguage = Choice(SourceBox);
        if (mode == "server" && model is null) { Error(new InvalidOperationException("Refresh and select an LM Studio model first.")); return; }
        if ((mode == "offline" || model is null) && !File.Exists(OfflineModelBox.Text)) { Error(new InvalidOperationException("Choose an offline GGUF model, or refresh and select an LM Studio model.")); return; }
        if (!LanguageCatalog.All.Any(item => item.Code == _detectedLanguage) || _detectedLanguage == Choice(TargetBox))
        { Error(new InvalidOperationException("Choose different source and target languages. If you added lines manually, select the speech language first.")); return; }
        if (_cues.Any(c => string.IsNullOrWhiteSpace(c.Original))) { Error(new InvalidOperationException("Fill in the original text in every row first.")); return; }
        if (_cues.Any(c => !string.IsNullOrWhiteSpace(c.Translation)) && MessageBox.Show(this, "Replace the current translations and edits?", "Subtitles", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            var target = Choice(TargetBox);
            var preferGpu = PreferGpuBox.IsChecked == true;
            Busy(true, "Preparing local translation…");
            _translationCancellation = new CancellationTokenSource();
            CancelTranslationButton.IsEnabled = true;
            var deviceNotice = "";
            string[]? translated = null;
            var texts = _cues.Select(c => c.Original).ToArray();
            var active = _translationCancellation;
            var started = false;
            var progress = new UiProgress<LocalSubtitleTranslator.TranslationProgress>(Dispatcher, update =>
            {
                if (!_busy || _translationCancellation != active) return;
                if (!started) { foreach (var cue in _cues) { cue.Translation = ""; cue.TranslationError = null; } FindSkippedButton.Visibility = Visibility.Collapsed; _lastSkippedIndex = -1; _translatedLanguage = target; started = true; }
                for (var i = 0; i < update.Translations.Length; i++) { var cue = _cues[update.Start + i]; cue.Translation = update.Translations[i]; cue.TranslationError = update.Warning; }
                var failed = _cues.Count(cue => cue.HasTranslationError);
                if (failed > 0) FindSkippedButton.Visibility = Visibility.Visible;
                SetProgress((double)update.Completed / update.Total, $"Processed {update.Completed} / {update.Total} lines" + (failed > 0 ? $" · {failed} skipped" : ""));
            });
            if (mode != "offline" && model is not null)
            {
                try
                {
                    deviceNotice = preferGpu ? await _translator.PrepareGpuAsync(model, _translationCancellation.Token) : "LM Studio chooses the device automatically.";
                    EditorStatus.Text = deviceNotice + " Translating…";
                    SetProgress(null, "Loading LM Studio model…");
                    translated = await _translator.TranslateAsync(model, _detectedLanguage!, target, texts, _translationCancellation.Token, progress);
                }
                catch (HttpRequestException) when (mode == "auto" && File.Exists(OfflineModelBox.Text))
                { deviceNotice = "LM Studio unavailable; used the offline model."; }
            }
            if (translated is null)
            {
                if (!File.Exists(OfflineModelBox.Text)) throw new InvalidOperationException("The offline GGUF model is missing. Choose an existing model file.");
                EditorStatus.Text = "Loading the offline model. This may take several minutes and require substantial memory…";
                SetProgress(null, "Loading the offline model…");
                await using var offline = await DirectSubtitleTranslator.StartAsync(OfflineModelBox.Text, preferGpu, _translationCancellation.Token);
                EditorStatus.Text = "Translating with the offline model…";
                translated = await offline.TranslateAsync(_detectedLanguage!, target, texts, _translationCancellation.Token, progress);
                if (string.IsNullOrEmpty(deviceNotice)) deviceNotice = preferGpu ? "Used the offline model with automatic GPU offload." : "Used the offline model on CPU.";
            }
            for (var i = 0; i < _cues.Count; i++) _cues[i].Translation = translated[i];
            _translatedLanguage = target;
            var skipped = _cues.Count(cue => cue.HasTranslationError);
            Busy(false, skipped > 0 ? $"Translated to {target}; {skipped} lines were skipped. Edit the highlighted lines or omit them when saving." : $"Translated to {target}. {deviceNotice} Review the translation before saving.");
        }
        catch (OperationCanceledException) when (_translationCancellation?.IsCancellationRequested == true) { Busy(false, "Translation canceled. Completed lines were kept."); }
        catch (Exception ex) { Busy(false, "Translation stopped. Completed lines were kept."); Error(ex); }
        finally { CancelTranslationButton.IsEnabled = false; _translationCancellation?.Dispose(); _translationCancellation = null; }
    }

    private void CancelTranslation_Click(object sender, RoutedEventArgs e)
    {
        CancelTranslationButton.IsEnabled = false;
        _translationCancellation?.Cancel();
        EditorStatus.Text = "Canceling translation…";
    }

    private void FindSkipped_Click(object sender, RoutedEventArgs e)
    {
        for (var step = 1; step <= _cues.Count; step++)
        {
            var index = (_lastSkippedIndex + step) % _cues.Count;
            if (!_cues[index].HasTranslationError) continue;
            _lastSkippedIndex = index; CueList.SelectedItem = _cues[index]; CueList.ScrollIntoView(_cues[index]);
            EditorStatus.Text = $"Subtitle {index + 1} was skipped. Edit its translation; click Find skipped again for the next one.";
            return;
        }
        FindSkippedButton.Visibility = Visibility.Collapsed; _lastSkippedIndex = -1;
        EditorStatus.Text = "No skipped translations remain.";
    }

    private void BrowseModel_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Choose an offline GGUF translation model", Filter = "GGUF model (*.gguf)|*.gguf", CheckFileExists = true, Multiselect = false };
        if (File.Exists(OfflineModelBox.Text)) dialog.InitialDirectory = Path.GetDirectoryName(OfflineModelBox.Text);
        if (dialog.ShowDialog(this) != true) return;
        OfflineModelBox.Text = dialog.FileName;
        if (_settings is null) return;
        var bundled = Path.Combine(AppContext.BaseDirectory, "models", "translation", "model.gguf");
        _settings.SubtitleTranslationModel = string.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(bundled), StringComparison.OrdinalIgnoreCase) ? "" : dialog.FileName;
        try { SettingsStore.Save(_settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Error(new InvalidOperationException("The model was selected, but its path could not be saved. " + ex.Message)); }
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (!_generated) { _start = Choice(ScopeBox) == "current" ? _clipStart : 0; _end = Choice(ScopeBox) == "current" ? _clipEnd : _duration; _detectedLanguage = Choice(SourceBox); _generated = true; }
        var start = _cues.LastOrDefault()?.End ?? Subtitles.FormatTime(0);
        _cues.Add(new SubtitleCue { Start = start, End = Subtitles.FormatTime(_end - _start) });
        CueList.ScrollIntoView(_cues.Last());
    }
    private void Remove_Click(object sender, RoutedEventArgs e) { if ((sender as Button)?.Tag is SubtitleCue cue) _cues.Remove(cue); }

    private (string Content, string Language)? ContentForExport()
    {
        if (!_generated) throw new InvalidOperationException("Recognize speech or add subtitle lines first.");
        var translated = Choice(ExportBox) == "translation";
        if (translated && _translatedLanguage is not null && _translatedLanguage != Choice(TargetBox))
            throw new InvalidOperationException("The selected target language differs from the last translation. Select the matching language or translate again.");
        var missing = _cues.Select((cue, index) => (Text: translated ? cue.Translation : cue.Original, Index: index + 1)).Where(item => string.IsNullOrWhiteSpace(item.Text)).Select(item => item.Index).ToArray();
        if (missing.Length == _cues.Count && missing.Length > 0) throw new InvalidOperationException("There are no non-empty subtitles to save.");
        if (missing.Length > 0 && MessageBox.Show(this, $"{missing.Length} subtitle lines are empty (for example: {string.Join(", ", missing.Take(8))}).\n\nSkip empty lines and continue saving?\nChoose No to return and edit them.", "Incomplete subtitles", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return null;
        return (Subtitles.ToSrt(_cues, translated, _end - _start, skipEmpty: missing.Length > 0), translated ? _translatedLanguage ?? Choice(TargetBox) : _detectedLanguage ?? "und");
    }

    private async void SaveSrt_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var export = ContentForExport(); if (export is null) return; var (content, language) = export.Value;
            var dialog = new SaveFileDialog { Title = "Save subtitles", Filter = "SubRip subtitles (*.srt)|*.srt|WebVTT subtitles (*.vtt)|*.vtt", DefaultExt = ".srt", AddExtension = true,
                FileName = Path.GetFileNameWithoutExtension(_displaySource) + "_" + language, InitialDirectory = _lastFolder ?? Path.GetDirectoryName(_displaySource), OverwritePrompt = true };
            if (dialog.ShowDialog(this) != true) return;
            if (_protectedSources.Any(path => Path.GetFullPath(path).Equals(Path.GetFullPath(dialog.FileName), StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException("Choose a different filename to preserve the source file.");
            if (Path.GetExtension(dialog.FileName).Equals(".vtt", StringComparison.OrdinalIgnoreCase))
                content = Subtitles.ToVtt(_cues, Choice(ExportBox) == "translation", _end - _start, skipEmpty: true);
            _lastFolder = Path.GetDirectoryName(dialog.FileName);
            Busy(true, "Saving subtitles…");
            var temporary = Path.Combine(_lastFolder!, ".mediascissors-" + Guid.NewGuid().ToString("N") + ".srt");
            try { await File.WriteAllTextAsync(temporary, content, new UTF8Encoding(false)); File.Move(temporary, dialog.FileName, true); }
            finally { try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            Busy(false, "Saved " + Path.GetFileName(dialog.FileName));
        }
        catch (Exception ex) { Busy(false, "Could not save subtitles."); Error(ex); }
    }

    private async void SaveVideo_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var export = ContentForExport(); if (export is null) return; var (content, language) = export.Value;
            var burn = BurnSubtitlesBox.IsChecked == true;
            var dialog = new SaveFileDialog { Title = burn ? "Save video with burned subtitles" : "Save video with selectable subtitles", Filter = "MP4 video (*.mp4)|*.mp4", DefaultExt = ".mp4", AddExtension = true,
                FileName = Path.GetFileNameWithoutExtension(_displaySource) + "_subtitled.mp4", InitialDirectory = _lastFolder ?? Path.GetDirectoryName(_displaySource), OverwritePrompt = true };
            if (dialog.ShowDialog(this) != true) return;
            if (_protectedSources.Any(path => Path.GetFullPath(path).Equals(Path.GetFullPath(dialog.FileName), StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException("Choose a different filename to preserve the source video.");
            _lastFolder = Path.GetDirectoryName(dialog.FileName);
            Busy(true, burn ? "Burning subtitles into the video…" : "Saving video with a selectable subtitle track…");
            await AudioTools.ExportVideoWithSubtitlesAsync(_source, dialog.FileName, _start, _end, content, language, burn);
            Busy(false, "Saved " + Path.GetFileName(dialog.FileName));
        }
        catch (Exception ex) { Busy(false, "Could not save the video."); Error(ex); }
    }
}
