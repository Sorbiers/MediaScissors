using System.Globalization;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AudioCutter;

public sealed class SubtitleCue : INotifyPropertyChanged
{
    public string Start { get; set; } = "00:00:00,000";
    public string End { get; set; } = "00:00:00,000";
    public string Original { get; set; } = "";
    private string _translation = "";
    private string? _translationError;
    public string Translation { get => _translation; set { if (_translation == value) return; _translation = value; if (!string.IsNullOrWhiteSpace(value)) TranslationError = null; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Translation))); } }
    public string? TranslationError { get => _translationError; set { if (_translationError == value) return; _translationError = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TranslationError))); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasTranslationError))); } }
    public bool HasTranslationError => !string.IsNullOrWhiteSpace(TranslationError);
    public event PropertyChangedEventHandler? PropertyChanged;
}

public static partial class Subtitles
{
    [GeneratedRegex(@"^(\d{2,}):(\d{2}):(\d{2})[,.](\d{3})$")]
    private static partial Regex TimePattern();

    public static string FormatTime(double seconds)
    {
        var ms = Math.Max(0, (long)Math.Round(seconds * 1000, MidpointRounding.AwayFromZero));
        return $"{ms / 3600000:00}:{ms / 60000 % 60:00}:{ms / 1000 % 60:00},{ms % 1000:000}";
    }

    private static long ParseTime(string value)
    {
        var match = TimePattern().Match(value.Trim());
        if (!match.Success || !long.TryParse(match.Groups[1].Value, out var hours) || hours > 1000000 ||
            int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) >= 60 || int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) >= 60)
            throw new InvalidOperationException($"Invalid time '{value}'. Use HH:MM:SS,mmm.");
        return hours * 3600000 + int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) * 60000L +
            int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) * 1000L + int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture);
    }

    public static string ToSrt(IEnumerable<SubtitleCue> cues, bool translated, double duration, bool skipEmpty = false)
        => Serialize(cues, translated, duration, skipEmpty, webVtt: false);

    public static string ToVtt(IEnumerable<SubtitleCue> cues, bool translated, double duration, bool skipEmpty = false)
        => Serialize(cues, translated, duration, skipEmpty, webVtt: true);

    private static string Serialize(IEnumerable<SubtitleCue> cues, bool translated, double duration, bool skipEmpty, bool webVtt)
    {
        var lines = new List<string>();
        long previousStart = -1;
        foreach (var cue in cues)
        {
            var text = (translated ? cue.Translation : cue.Original).Trim().Replace("\r\n", "\n").Replace('\r', '\n');
            if (string.IsNullOrWhiteSpace(text) && skipEmpty) continue;
            var start = ParseTime(cue.Start);
            var end = ParseTime(cue.End);
            if (end <= start || start < previousStart || end > Math.Ceiling(duration * 1000) + 1)
                throw new InvalidOperationException("Subtitle times must be ordered, have a positive duration, and stay within the selected range.");
            if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException(translated ? "A translated subtitle is empty. Translate or fill in every row before exporting." : "A subtitle is empty.");
            if (text.Contains("\n\n", StringComparison.Ordinal)) throw new InvalidOperationException("Subtitle text cannot contain empty lines.");
            var startTime = FormatTime(start / 1000d);
            var endTime = FormatTime(end / 1000d);
            if (webVtt)
            {
                startTime = startTime.Replace(',', '.'); endTime = endTime.Replace(',', '.');
                text = text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
            }
            lines.Add($"{lines.Count + 1}\r\n{startTime} --> {endTime}\r\n{text.Replace("\n", "\r\n")}\r\n");
            previousStart = start;
        }
        if (lines.Count == 0) throw new InvalidOperationException("There are no subtitles to export.");
        return (webVtt ? "WEBVTT\r\n\r\n" : "") + string.Join("\r\n", lines);
    }
}

public sealed class LocalSubtitleTranslator
{
    public sealed record TranslationProgress(int Start, string[] Translations, int Completed, int Total, string? Warning = null);
    private sealed class TranslationFormatException(string message, Exception? inner = null) : Exception(message, inner);
    private static readonly HttpClient DefaultClient = new() { BaseAddress = new Uri("http://127.0.0.1:1234/v1/"), Timeout = TimeSpan.FromMinutes(15) };
    private readonly HttpClient _client;
    public LocalSubtitleTranslator(HttpClient? client = null) => _client = client ?? DefaultClient;

    // Never unload or alter a model that the user already has loaded.
    public async Task<string> PrepareGpuAsync(string model, CancellationToken cancellation = default)
    {
        var cli = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".lmstudio", "bin", "lms.exe");
        if (!File.Exists(cli)) return "LM Studio chooses the device automatically (lms CLI was not found).";
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            using var models = await _client.GetFromJsonAsync<JsonDocument>(new Uri(_client.BaseAddress!, "/api/v1/models"), timeout.Token);
            var matching = models!.RootElement.GetProperty("models").EnumerateArray().FirstOrDefault(item =>
                item.GetProperty("key").GetString() == model ||
                (item.TryGetProperty("loaded_instances", out var loaded) && loaded.EnumerateArray().Any(instance => instance.GetProperty("id").GetString() == model)));
            if (matching.ValueKind == JsonValueKind.Undefined) return "LM Studio chooses the device automatically.";
            if (matching.TryGetProperty("loaded_instances", out var instances) && instances.GetArrayLength() > 0)
                return "Using the model already loaded in LM Studio; its existing CPU/GPU settings are unchanged.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        { return "LM Studio chooses the device automatically; loaded models could not be checked."; }
        var info = new ProcessStartInfo(cli) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "load", model, "--gpu", "max", "--ttl", "1800", "--yes" }) info.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start LM Studio CLI.");
            var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { try { process.Kill(entireProcessTree: true); } catch { } cancellation.ThrowIfCancellationRequested(); return "GPU loading timed out; LM Studio will choose the device automatically."; }
            await Task.WhenAll(stdout, stderr);
            return process.ExitCode == 0 ? "Loaded the model with GPU offload." : "GPU loading was unavailable; LM Studio will choose the device automatically.";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return "GPU loading was unavailable; LM Studio will choose the device automatically."; }
    }
    public async Task<string[]> GetModelsAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var json = await _client.GetFromJsonAsync<JsonDocument>("models", timeout.Token) ?? throw new InvalidOperationException("LM Studio returned an empty model list.");
        return json.RootElement.GetProperty("data").EnumerateArray().Select(item => item.GetProperty("id").GetString()).Where(id => !string.IsNullOrEmpty(id)).Cast<string>().ToArray();
    }

    public async Task<string[]> TranslateAsync(string model, string source, string target, IReadOnlyList<string> texts, CancellationToken cancellation = default, IProgress<TranslationProgress>? progress = null)
    {
        var languages = new Dictionary<string, string> { ["en"] = "English", ["fr"] = "French", ["ru"] = "Russian" };
        if (!languages.TryGetValue(source, out var from) || !languages.TryGetValue(target, out var to) || source == target)
            throw new InvalidOperationException("Choose different English, French or Russian source and target languages.");
        var all = new string[texts.Count];
        var completed = 0;
        async Task TranslatePart(int offset, int count, bool retry = false)
        {
            cancellation.ThrowIfCancellationRequested();
            var batch = texts.Skip(offset).Take(count).ToArray();
            try
            {
            var prompt = $"Translate each subtitle from {from} to {to}. Preserve meaning, names and order. Do not merge, add or omit entries. Return only a JSON object with a translations array containing exactly {batch.Length} strings. Input: " + JsonSerializer.Serialize(batch, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            if (model.Contains("qwen3", StringComparison.OrdinalIgnoreCase)) prompt += " /no_think";
            using var response = await _client.PostAsJsonAsync("chat/completions", new { model, temperature = 0.1, stream = false,
                messages = new[] { new { role = "system", content = "You are a precise subtitle translator. Reply only with valid JSON." }, new { role = "user", content = prompt } } }, cancellation);
            var body = await response.Content.ReadAsStringAsync(cancellation);
            if (!response.IsSuccessStatusCode) throw new HttpRequestException($"Translation server returned {(int)response.StatusCode}: {body}", null, response.StatusCode);
            string[] items;
            try
            {
                using var json = JsonDocument.Parse(body);
                var content = json.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
                var first = content.IndexOf('{'); var last = content.LastIndexOf('}');
                if (first < 0 || last < first) throw new TranslationFormatException("The model did not return JSON.");
                using var translated = JsonDocument.Parse(content[first..(last + 1)]);
                items = translated.RootElement.GetProperty("translations").EnumerateArray().Select(v => v.GetString() ?? "").ToArray();
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException)
            { throw new TranslationFormatException("The model returned invalid translation data.", ex); }
            if (items.Length != batch.Length || items.Any(string.IsNullOrWhiteSpace))
                throw new TranslationFormatException("The model returned an incomplete translation.");
            Array.Copy(items, 0, all, offset, count);
            completed += count;
            progress?.Report(new TranslationProgress(offset, items, completed, texts.Count));
            }
            catch (TranslationFormatException ex)
            {
                if (count > 1) { await TranslatePart(offset, count / 2); await TranslatePart(offset + count / 2, count - count / 2); }
                else if (!retry) await TranslatePart(offset, 1, true);
                else
                {
                    all[offset] = "";
                    completed++;
                    progress?.Report(new TranslationProgress(offset, [""], completed, texts.Count, ex.Message));
                }
            }
        }
        for (var offset = 0; offset < texts.Count; offset += 2) await TranslatePart(offset, Math.Min(2, texts.Count - offset));
        return all;
    }
}
