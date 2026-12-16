using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace AudioCutter;

public static class VoiceRecognition
{
    public sealed record Range(double Start, double End);
    public sealed record Segment(double Start, double End, string Text);
    public sealed record ProgressUpdate(string Stage, int Clip = 0, double End = 0, string? Text = null, string? Language = null, string? Device = null);
    public sealed record Result(string Text, string Name, Segment[]? Segments = null);
    public sealed record Response(string Language, Result[] Results, string? Device = null, string? Notice = null);

    public static async Task<Response> RecognizeAsync(string source, string language, Range[] clips, bool transliterate = true, string? packageDirectory = null, string device = "auto", IProgress<ProgressUpdate>? progress = null, CancellationToken cancellation = default)
    {
        var packageRoot = packageDirectory is null ? AppContext.BaseDirectory : Path.GetFullPath(packageDirectory);
        var bundledPython = Path.Combine(packageRoot, "runtime", "python.exe");
        var useBundledPython = File.Exists(bundledPython);
        var configuredPython = Environment.GetEnvironmentVariable("MEDIASCISSORS_PYTHON");
        if (string.IsNullOrWhiteSpace(configuredPython)) configuredPython = Environment.GetEnvironmentVariable("AUDIOCUTTER_PYTHON");
        var python = useBundledPython ? bundledPython : configuredPython;
        if (string.IsNullOrWhiteSpace(python)) python = @"D:\phraseSplitter\.venv\Scripts\python.exe";
        if (!File.Exists(python))
            throw new InvalidOperationException("Speech recognition needs its Python runtime. Run install_prerequisites.bat in the MediaScissors folder, or set MEDIASCISSORS_PYTHON to a Python executable with faster-whisper installed.");
        var script = Path.Combine(packageRoot, "recognize_voice.py");
        var ffmpeg = Path.Combine(packageRoot, "ffmpeg.exe");
        var bundledModel = Path.Combine(packageRoot, "models", "faster-whisper-small");
        // The portable package downloads the pinned model into its models folder on first use.
        var downloadModel = useBundledPython && !File.Exists(Path.Combine(bundledModel, "model.bin")) ? bundledModel : null;
        var model = useBundledPython || Directory.Exists(bundledModel) ? bundledModel : "small";
        if (!File.Exists(script) || !File.Exists(ffmpeg))
            throw new InvalidOperationException("recognize_voice.py and ffmpeg.exe must be beside MediaScissors.exe.");
        async Task<Response> RunAsync(string chosenDevice)
        {
        var info = new ProcessStartInfo(python)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        var cudaFolder = Path.Combine(packageRoot, "cuda");
        if (Directory.Exists(cudaFolder)) info.Environment["PATH"] = cudaFolder + Path.PathSeparator + (info.Environment.TryGetValue("PATH", out var path) ? path : "");
        if (useBundledPython)
        {
            info.Environment["PYTHONHOME"] = Path.GetDirectoryName(bundledPython)!;
            info.Environment.Remove("PYTHONPATH");
            info.Environment["PYTHONNOUSERSITE"] = "1";
            info.Environment["HF_HUB_OFFLINE"] = downloadModel is null ? "1" : "0";
            info.Environment["HF_HUB_DISABLE_TELEMETRY"] = "1";
            info.Environment["HF_HUB_DISABLE_PROGRESS_BARS"] = "1";
            info.Environment["HF_HUB_VERBOSITY"] = "error";
        }
        info.ArgumentList.Add(script);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start speech recognition.");
        using var registration = cancellation.Register(() => { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } });
        async Task<string> ReadOutputAsync()
        {
            if (progress is null) return await process.StandardOutput.ReadToEndAsync(cancellation);
            string? result = null;
            while (await process.StandardOutput.ReadLineAsync(cancellation) is { } line)
            {
                using var json = JsonDocument.Parse(line);
                var value = json.RootElement;
                var kind = value.GetProperty("event").GetString();
                if (kind == "stage") progress.Report(new ProgressUpdate(value.GetProperty("message").GetString() ?? "Working"));
                else if (kind == "segment") progress.Report(new ProgressUpdate("Recognizing speech", value.GetProperty("clip").GetInt32(), value.GetProperty("end").GetDouble(),
                    value.GetProperty("text").GetString(), value.GetProperty("language").GetString(), value.GetProperty("device").GetString()));
                else if (kind == "result") result = value.GetProperty("value").GetRawText();
            }
            return result ?? "";
        }
        var output = ReadOutputAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new { input = source, language, ffmpeg, model, download_model = downloadModel, transliterate, device = chosenDevice, stream = progress is not null, clips = clips.Select(c => new { start = c.Start, end = c.End }) }).AsMemory(), cancellation);
        process.StandardInput.Close();
        await Task.WhenAll(output, error, process.WaitForExitAsync());
        cancellation.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
        {
            var detail = (await error).Trim();
            throw new InvalidOperationException(string.IsNullOrEmpty(detail) ? "Speech recognition failed." : detail);
        }
        return JsonSerializer.Deserialize<Response>(await output, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("Speech recognition returned no results.");
        }
        try { return await RunAsync(device); }
        catch (InvalidOperationException exception) when (device == "auto" && exception.Message.Contains("AUDIOCUTTER_GPU_ATTEMPT", StringComparison.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            progress?.Report(new ProgressUpdate("GPU unavailable; retrying on CPU"));
            var result = await RunAsync("cpu");
            var detail = exception.Message.Replace("AUDIOCUTTER_GPU_ATTEMPT", "").Replace("AUDIOCUTTER_GPU_ERROR:", "").Trim();
            return result with { Notice = "NVIDIA GPU unavailable; used CPU. " + detail };
        }
    }
}
