using System.Net;
using System.Net.Http;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using AudioCutter;

internal static class SubtitleSmokeTests
{
    public static async Task RunUserVideoAsync()
    {
        var input = @"F:\down\pods-The-Future-Mark-Zuckerberg-Is-Trying-To-Build.mp4";
        using (var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(1)))
        {
            var watch = Stopwatch.StartNew();
            try { await VoiceRecognition.RecognizeAsync(input, "auto", [new VoiceRecognition.Range(0, 60)], device: "auto", progress: new ImmediateProgress<VoiceRecognition.ProgressUpdate>(_ => { }), cancellation: cancel.Token); throw new Exception("Cancellation was ignored."); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { if (watch.Elapsed > TimeSpan.FromSeconds(15)) throw new Exception("Cancellation was too slow."); }
        }
        using (var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        {
            var received = false;
            try
            {
                await VoiceRecognition.RecognizeAsync(input, "en", [new VoiceRecognition.Range(0, 60)], device: "auto",
                    progress: new ImmediateProgress<VoiceRecognition.ProgressUpdate>(update => { if (update.Text is not null) { received = true; cancel.Cancel(); } }), cancellation: cancel.Token);
                throw new Exception("Cancellation during recognition was ignored.");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested && received) { }
        }
        var reports = new List<VoiceRecognition.ProgressUpdate>();
        var response = await VoiceRecognition.RecognizeAsync(input, "auto", [new VoiceRecognition.Range(0, 60)], device: "auto", progress: new ImmediateProgress<VoiceRecognition.ProgressUpdate>(reports.Add));
        var segments = response.Results.Single().Segments!;
        if (segments.Length < 5 || reports.Count(r => r.Text is not null) != segments.Length || response.Language != "en") throw new Exception("The real video did not produce incremental English recognition progress.");
        Console.WriteLine($"Recognized {segments.Length} lines from 60 seconds on {response.Device}; progress and cancellation passed.");
        var model = Environment.GetEnvironmentVariable("MEDIASCISSORS_TEST_GGUF") ?? throw new Exception("Set MEDIASCISSORS_TEST_GGUF for the real-video translation test.");
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        await using var translator = await DirectSubtitleTranslator.StartAsync(model, true, limit.Token);
        var excerpts = segments.Where(s => s.Start < 12).Take(8).ToArray();
        var updates = new List<LocalSubtitleTranslator.TranslationProgress>();
        var translated = await translator.TranslateAsync("en", "ru", excerpts.Select(s => s.Text).ToArray(), limit.Token, new ImmediateProgress<LocalSubtitleTranslator.TranslationProgress>(updates.Add));
        if (translated.Length != excerpts.Length || translated.Any(string.IsNullOrWhiteSpace) || updates.Count == 0 || updates[^1].Completed != excerpts.Length)
            throw new Exception("Real-video translation did not complete progressively.");
        var cues = excerpts.Select((s, i) => new SubtitleCue { Start = Subtitles.FormatTime(s.Start), End = Subtitles.FormatTime(Math.Min(s.End, 12)), Original = s.Text, Translation = translated[i] }).ToArray();
        var srt = Subtitles.ToSrt(cues, true, 12);
        var folder = Path.Combine(Path.GetFullPath("build"), "subtitle-video-check-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        var subtitlePath = Path.Combine(folder, "sample.ru.srt"); var videoPath = Path.Combine(folder, "sample.ru.mp4");
        await File.WriteAllTextAsync(subtitlePath, srt, new UTF8Encoding(false));
        await AudioTools.ExportVideoWithSubtitlesAsync(input, videoPath, 0, 12, srt, "ru");
        Console.WriteLine($"Translated {translated.Length} lines in {updates.Count} updates; saved {subtitlePath} and {videoPath}.");
        for (var i = 0; i < excerpts.Length; i++) Console.WriteLine($"{excerpts[i].Text} => {translated[i]}");
    }
    public static async Task RunOfflineLanguagesAsync()
    {
        var model = Environment.GetEnvironmentVariable("MEDIASCISSORS_TEST_GGUF") ?? throw new Exception("Set MEDIASCISSORS_TEST_GGUF.");
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        await using var translator = await DirectSubtitleTranslator.StartAsync(model, true, limit.Token);
        foreach (var (source, target, text) in new[] { ("en", "es", "Good morning, how are you?"), ("uk", "en", "Доброго ранку, як справи?") })
        {
            var output = await translator.TranslateAsync(source, target, [text], limit.Token);
            if (output.Length != 1 || string.IsNullOrWhiteSpace(output[0])) throw new Exception($"Offline translation failed for {source}-{target}.");
            Console.WriteLine($"{source} -> {target}: {output[0]}");
        }
    }
    public static async Task RunOfflineAsync()
    {
        var model = Environment.GetEnvironmentVariable("MEDIASCISSORS_TEST_GGUF") ?? @"F:\LMStudio\kronoxxvx\Qwen3.5-4B-Uncensored-HauhauCS-Aggressive\Qwen3.5-4B-Uncensored-HauhauCS-Aggressive-Q4_K_M.gguf";
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        await using var translator = await DirectSubtitleTranslator.StartAsync(model, true, limit.Token);
        var result = await translator.TranslateAsync("ru", "fr", ["Привет, как дела?"], limit.Token);
        if (result.Length != 1 || string.IsNullOrWhiteSpace(result[0])) throw new Exception("Offline translation is empty.");
        Console.WriteLine("Offline Russian -> French: " + result[0]);
        var examples = new Dictionary<string, string> { ["en"] = "Good morning, how are you?", ["fr"] = "Bonjour, comment allez-vous ?", ["ru"] = "Доброе утро, как дела?" };
        foreach (var source in examples.Keys) foreach (var target in examples.Keys)
        {
            if (source == target) continue;
            var output = await translator.TranslateAsync(source, target, [examples[source]], limit.Token);
            if (output.Length != 1 || string.IsNullOrWhiteSpace(output[0])) throw new Exception($"Offline translation failed for {source}-{target}.");
            Console.WriteLine($"{source} -> {target}: {output[0]}");
        }
    }
    public static async Task RunRecognitionAsync()
    {
        var input = Directory.EnumerateFiles(Path.GetFullPath("build"), "Shall we.mp3", SearchOption.AllDirectories).First();
        var duration = await AudioTools.GetDurationAsync(input);
        var response = await VoiceRecognition.RecognizeAsync(input, "auto", [new VoiceRecognition.Range(0, duration)], packageDirectory: AppContext.BaseDirectory, device: "auto");
        var segments = response.Results.Single().Segments;
        if (segments is not { Length: > 0 } || segments.Any(s => s.Start < 0 || s.End <= s.Start || string.IsNullOrWhiteSpace(s.Text)))
            throw new Exception("Speech recognition did not return timed segments.");
        Console.WriteLine($"Recognized {segments.Length} timed segment(s) on {response.Device}: {string.Join(" ", segments.Select(s => s.Text))} {response.Notice}");
    }
    public static async Task RunTranslationAsync()
    {
        var translator = new LocalSubtitleTranslator();
        var model = "qwen3.5-4b-uncensored-hauhaucs-aggressive";
        if (!(await translator.GetModelsAsync()).Contains(model)) throw new Exception("Test model unavailable.");
        Console.WriteLine(await translator.PrepareGpuAsync(model));
        var inputs = new Dictionary<string, string> { ["en"] = "Hello, how are you?", ["fr"] = "Bonjour, comment allez-vous ?", ["ru"] = "Привет, как дела?" };
        foreach (var source in inputs.Keys) foreach (var target in inputs.Keys)
            if (source != target)
            {
                var result = await translator.TranslateAsync(model, source, target, [inputs[source]]);
                Console.WriteLine($"{source} -> {target}: {result[0]}");
            }
    }

    public static async Task RunVideoAsync()
    {
        var configuredInput = Environment.GetEnvironmentVariable("MEDIASCISSORS_TEST_VIDEO");
        var input = string.IsNullOrWhiteSpace(configuredInput) ? Path.Combine(Path.GetTempPath(), $"mediascissors-subtitle-test-{Guid.NewGuid():N}.mp4") : Path.GetFullPath(configuredInput);
        var output = Path.Combine(Path.GetTempPath(), $"mediascissors-subs-{Guid.NewGuid():N}.mp4");
        var burned = Path.Combine(Path.GetTempPath(), $"mediascissors-'кино-{Guid.NewGuid():N}.mp4");
        var vttPath = Path.Combine(Path.GetTempPath(), $"mediascissors-{Guid.NewGuid():N}.vtt");
        try
        {
            if (string.IsNullOrWhiteSpace(configuredInput))
            {
                using var generate = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe")) {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
                    ArgumentList = { "-v", "error", "-f", "lavfi", "-i", "color=c=black:s=320x240:r=25:d=4", "-f", "lavfi", "-i", "sine=frequency=440:duration=4", "-c:v", "libx264", "-c:a", "aac", "-shortest", input } })!;
                var error = await generate.StandardError.ReadToEndAsync(); await generate.WaitForExitAsync();
                if (generate.ExitCode != 0) throw new Exception("Could not create the subtitle test video: " + error);
            }
            var srt = Subtitles.ToSrt([new SubtitleCue { Start = "00:00:00,200", End = "00:00:01,200", Original = "Привет, мир!" }], false, 2);
            var vtt = Subtitles.ToVtt([new SubtitleCue { Start = "00:00:00,200", End = "00:00:01,200", Original = "Привет, мир! A & B <C> --> D" }], false, 2);
            await File.WriteAllTextAsync(vttPath, vtt, new UTF8Encoding(false));
            using var vttExtract = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe")) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
                ArgumentList = { "-v", "error", "-i", vttPath, "-f", "srt", "-" } })!;
            var decodedVtt = await vttExtract.StandardOutput.ReadToEndAsync(); await vttExtract.WaitForExitAsync();
            if (vttExtract.ExitCode != 0 || !decodedVtt.Contains("Привет, мир! A & B <C> --> D") || !decodedVtt.Contains("00:00:00,200 --> 00:00:01,200"))
                throw new Exception("WebVTT text or timing did not round trip: " + decodedVtt);
            await AudioTools.ExportVideoWithSubtitlesAsync(input, output, 1, 3, srt, "ru");
            using var process = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "ffprobe.exe")) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                ArgumentList = { "-v", "error", "-select_streams", "s:0", "-show_entries", "stream=codec_name:stream_tags=language", "-of", "json", output } })!;
            var json = await process.StandardOutput.ReadToEndAsync(); await process.WaitForExitAsync();
            if (process.ExitCode != 0 || !json.Contains("mov_text") || !json.Contains("rus")) throw new Exception("Output MP4 has no Russian subtitle stream: " + json);
            using var extract = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe")) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
                ArgumentList = { "-v", "error", "-i", output, "-map", "0:s:0", "-f", "srt", "-" } })!;
            var decoded = await extract.StandardOutput.ReadToEndAsync(); await extract.WaitForExitAsync();
            if (extract.ExitCode != 0 || !decoded.Contains("Привет, мир!") || !decoded.Contains("00:00:00,200 --> 00:00:01,200"))
                throw new Exception("Exported subtitle text or timing did not round trip: " + decoded);
            await AudioTools.ExportVideoWithSubtitlesAsync(input, burned, 1, 3, srt, "ru", burnIn: true);
            using var burnProbe = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "ffprobe.exe")) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                ArgumentList = { "-v", "error", "-select_streams", "s", "-show_entries", "stream=codec_name", "-of", "json", burned } })!;
            var burnJson = await burnProbe.StandardOutput.ReadToEndAsync(); await burnProbe.WaitForExitAsync();
            using var burnStreams = JsonDocument.Parse(burnJson);
            if (burnProbe.ExitCode != 0 || burnStreams.RootElement.GetProperty("streams").GetArrayLength() != 0) throw new Exception("Burned output unexpectedly has a subtitle track.");
            var unburnedFrame = await AudioTools.ReadVideoFramePngAsync(output, .7);
            var burnedFrame = await AudioTools.ReadVideoFramePngAsync(burned, .7);
            if (unburnedFrame.SequenceEqual(burnedFrame)) throw new Exception("Burned subtitle did not change the video image.");
            Console.WriteLine("MP4 subtitle stream, Russian language, text, and segment-relative timing passed.");
            Console.WriteLine("Burned subtitles changed the image and did not create a selectable track; Unicode output path passed.");
        }
        finally { if (File.Exists(output)) File.Delete(output); if (File.Exists(burned)) File.Delete(burned); if (File.Exists(vttPath)) File.Delete(vttPath); if (string.IsNullOrWhiteSpace(configuredInput) && File.Exists(input)) File.Delete(input); }
    }
    public static void Run()
    {
        var cues = new[] { new SubtitleCue { Start = "00:00:01,234", End = "00:00:03,500", Original = "Привет, мир!", Translation = "Hello, world!" },
            new SubtitleCue { Start = "00:00:04,000", End = "00:00:06,120", Original = "Merci !", Translation = "Thank you!" } };
        var original = Subtitles.ToSrt(cues, false, 8);
        if (!original.Contains("1\r\n00:00:01,234 --> 00:00:03,500\r\nПривет, мир!\r\n\r\n2\r\n") || !original.Contains("Merci !"))
            throw new Exception("Original subtitles or timing were serialized incorrectly.");
        if (!Subtitles.ToSrt(cues, true, 8).Contains("Hello, world!")) throw new Exception("Translated subtitles were not serialized.");
        var vtt = Subtitles.ToVtt(cues, false, 8);
        if (!vtt.StartsWith("WEBVTT\r\n\r\n1\r\n00:00:01.234 --> 00:00:03.500\r\nПривет, мир!\r\n\r\n2\r\n") || !vtt.Contains("Merci !"))
            throw new Exception("WebVTT header, timing, or text were serialized incorrectly.");
        var special = new SubtitleCue { Start = "00:00:00,000", End = "00:00:01,000", Original = "A & B <C> --> D" };
        if (!Subtitles.ToVtt([special], false, 1).Contains("A &amp; B &lt;C&gt; --&gt; D") || !Subtitles.ToSrt([special], false, 1).Contains(special.Original))
            throw new Exception("WebVTT special characters were not escaped correctly.");
        var invalid = new SubtitleCue { Start = "00:00:03,000", End = "00:00:02,000", Original = "bad" };
        try { Subtitles.ToSrt([invalid], false, 8); throw new Exception("Invalid timing was accepted."); } catch (InvalidOperationException) { }
        try { Subtitles.ToSrt([new SubtitleCue { End = "00:00:01,000", Original = "Hi" }], true, 8); throw new Exception("Empty translation was accepted."); } catch (InvalidOperationException) { }
        var emptyCue = new SubtitleCue { Start = "00:00:00,000", End = "00:00:01,000", Original = "Not translated" };
        emptyCue.TranslationError = "Failed";
        if (!emptyCue.HasTranslationError) throw new Exception("A failed subtitle was not marked.");
        var partialSrt = Subtitles.ToSrt([emptyCue, cues[0]], true, 8, skipEmpty: true);
        if (partialSrt.Contains("00:00:00,000") || !partialSrt.Contains("Hello, world!")) throw new Exception("Skipping empty subtitles failed.");
        var partialVtt = Subtitles.ToVtt([emptyCue, cues[0]], true, 8, skipEmpty: true);
        if (!partialVtt.StartsWith("WEBVTT\r\n\r\n1\r\n00:00:01.234") || !partialVtt.Contains("Hello, world!")) throw new Exception("Skipping empty WebVTT subtitles failed.");
        emptyCue.Translation = "Ручной перевод";
        if (emptyCue.HasTranslationError) throw new Exception("Editing a skipped line did not clear its warning.");
        var window = new SubtitleWindow("test.mp4", 8, 1, 6, true, true, "fr", "cpu", null);
        if (window.FindName("CueList") is null || window.FindName("SaveVideoButton") is null) throw new Exception("Subtitle editor could not be created.");
        var sourceBox = (ComboBox)window.FindName("SourceBox");
        var targetBox = (ComboBox)window.FindName("TargetBox");
        var codes = LanguageCatalog.All.Select(item => item.Code).ToHashSet();
        if (!sourceBox.Items.Cast<ComboBoxItem>().Select(item => (string)item.Tag).ToHashSet().SetEquals(codes.Append("auto")) ||
            !targetBox.Items.Cast<ComboBoxItem>().Select(item => (string)item.Tag).ToHashSet().SetEquals(codes) ||
            (string)((ComboBoxItem)sourceBox.SelectedItem).Tag != "fr" || (string)((ComboBoxItem)targetBox.SelectedItem).Tag != "en")
            throw new Exception("Subtitle language choices or defaults are incorrect.");
        if (LanguageCatalog.ToIso639ThreeLetter("uk") != "ukr" || LanguageCatalog.ToIso639ThreeLetter("es") != "spa" || LanguageCatalog.ToIso639ThreeLetter("bad") != "und")
            throw new Exception("Subtitle language metadata mapping is incorrect.");
        if (((CheckBox)window.FindName("PreferGpuBox")).IsChecked != true) throw new Exception("GPU preference should be enabled by default.");
        if (((FrameworkElement)window.FindName("LmStudioPanel")).Visibility != Visibility.Collapsed) throw new Exception("Unavailable LM Studio controls were shown.");
        var busy = typeof(SubtitleWindow).GetMethod("Busy", BindingFlags.NonPublic | BindingFlags.Instance)!;
        busy.Invoke(window, [true, "Testing progress"]);
        if (((ProgressBar)window.FindName("OperationProgress")).Visibility != Visibility.Visible || ((Button)window.FindName("CancelRecognitionButton")) is null)
            throw new Exception("Recognition progress controls are missing.");
        busy.Invoke(window, [false, "Done"]);
        window.Close();
        Task.Run(async () =>
        {
            using var client = new HttpClient(new TranslationHandler()) { BaseAddress = new Uri("http://localhost/v1/") };
            var translator = new LocalSubtitleTranslator(client);
            if ((await translator.GetModelsAsync()).Single() != "test-model") throw new Exception("Local model listing failed.");
            foreach (var source in new[] { "en", "fr", "ru" }) foreach (var target in new[] { "en", "fr", "ru" })
                if (source != target && !(await translator.TranslateAsync("test-model", source, target, ["Hello", "Привет"])).SequenceEqual(new[] { "one", "two" }))
                    throw new Exception($"Translation failed for {source}-{target}.");
            foreach (var (code, _) in LanguageCatalog.All.Where(item => item.Code != "en"))
                if (!(await translator.TranslateAsync("test-model", code, "en", ["Hello", "Привет"])).SequenceEqual(new[] { "one", "two" }) ||
                    !(await translator.TranslateAsync("test-model", "en", code, ["Hello", "Привет"])).SequenceEqual(new[] { "one", "two" }))
                    throw new Exception($"Translation rejected {code}.");
            using var fallbackClient = new HttpClient(new IncompleteTranslationHandler()) { BaseAddress = new Uri("http://localhost/v1/") };
            var reports = new List<LocalSubtitleTranslator.TranslationProgress>();
            var translated = await new LocalSubtitleTranslator(fallbackClient).TranslateAsync("test-model", "en", "ru", ["a", "b", "c"], progress: new ImmediateProgress<LocalSubtitleTranslator.TranslationProgress>(reports.Add));
            if (!translated.SequenceEqual(new[] { "a-translated", "b-translated", "c-translated" }) || reports.Count != 3 || reports[^1].Completed != 3)
                throw new Exception("Incomplete batches were not retried and progressively reported.");
            var failures = new List<LocalSubtitleTranslator.TranslationProgress>();
            var withFailure = await new LocalSubtitleTranslator(fallbackClient).TranslateAsync("test-model", "en", "ru", ["a", "bad", "c"], progress: new ImmediateProgress<LocalSubtitleTranslator.TranslationProgress>(failures.Add));
            if (!withFailure.SequenceEqual(new[] { "a-translated", "", "c-translated" }) || failures.Count != 3 || failures[1].Warning is null || failures[^1].Completed != 3)
                throw new Exception("A failed line stopped translation or was not reported.");
            var malformed = await new LocalSubtitleTranslator(fallbackClient).TranslateAsync("test-model", "en", "ru", ["badjson", "c"]);
            if (!malformed.SequenceEqual(new[] { "", "c-translated" })) throw new Exception("A malformed response stopped later translations.");
            using var cancel = new CancellationTokenSource();
            var partial = new List<LocalSubtitleTranslator.TranslationProgress>();
            try
            {
                await new LocalSubtitleTranslator(fallbackClient).TranslateAsync("test-model", "en", "ru", ["a", "b", "c"], cancel.Token,
                    new ImmediateProgress<LocalSubtitleTranslator.TranslationProgress>(update => { partial.Add(update); cancel.Cancel(); }));
                throw new Exception("Translation cancellation was ignored.");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { if (partial.Count != 1 || partial[0].Completed != 1) throw new Exception("Completed translation was not reported before cancellation."); }
        }).GetAwaiter().GetResult();
        Console.WriteLine("Subtitle editor, language choices and metadata, SRT timing, and translation language validation passed.");
    }

    private sealed class ImmediateProgress<T>(Action<T> callback) : IProgress<T> { public void Report(T value) => callback(value); }
    private sealed class IncompleteTranslationHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var input = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var prompt = input.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
            var batch = JsonSerializer.Deserialize<string[]>(prompt[(prompt.IndexOf("Input: ", StringComparison.Ordinal) + 7)..])!;
            if (batch.Length == 1 && batch[0] == "badjson") return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            var items = batch.Length > 1 ? new[] { "incomplete" } : batch[0] == "bad" ? Array.Empty<string>() : new[] { batch[0] + "-translated" };
            var payload = JsonSerializer.Serialize(new { translations = items });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = payload } } } }), Encoding.UTF8, "application/json") };
        }
    }

    private sealed class TranslationHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get) return Json("{\"data\":[{\"id\":\"test-model\"}]}");
            using var input = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            if (input.RootElement.GetProperty("model").GetString() != "test-model") throw new Exception("Wrong model sent.");
            return Json(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = "{\"translations\":[\"one\",\"two\"]}" } } } }));
        }
        private static HttpResponseMessage Json(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
    }
}
