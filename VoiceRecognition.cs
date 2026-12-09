using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace AudioCutter;

public static class VoiceRecognition
{
    public sealed record Range(double Start, double End);
    public sealed record Result(string Text, string Name);
    public sealed record Response(string Language, Result[] Results, string? Device = null, string? Notice = null);

    public static async Task<Response> RecognizeAsync(string source, string language, Range[] clips, bool transliterate = true, string? packageDirectory = null, string device = "auto")
    {
        var packageRoot = packageDirectory is null ? AppContext.BaseDirectory : Path.GetFullPath(packageDirectory);
        var bundledPython = Path.Combine(packageRoot, "runtime", "python.exe");
        var useBundledPython = File.Exists(bundledPython);
        var configuredPython = Environment.GetEnvironmentVariable("MEDIASCISSORS_PYTHON");
        if (string.IsNullOrWhiteSpace(configuredPython)) configuredPython = Environment.GetEnvironmentVariable("AUDIOCUTTER_PYTHON");
        var python = useBundledPython ? bundledPython : configuredPython;
        if (string.IsNullOrWhiteSpace(python)) python = @"D:\phraseSplitter\.venv\Scripts\python.exe";
        if (!File.Exists(python))
            throw new InvalidOperationException("Speech recognition needs the phraseSplitter Python environment. Set MEDIASCISSORS_PYTHON to a Python executable with faster-whisper installed, or set up D:\\phraseSplitter\\.venv.");
        var script = Path.Combine(packageRoot, "recognize_voice.py");
        var ffmpeg = Path.Combine(packageRoot, "ffmpeg.exe");
        var bundledModel = Path.Combine(packageRoot, "models", "faster-whisper-small");
        if (useBundledPython && !File.Exists(Path.Combine(bundledModel, "model.bin")))
            throw new InvalidOperationException("The bundled speech model is missing. Keep the models folder beside MediaScissors.exe.");
        var model = Directory.Exists(bundledModel) ? bundledModel : "small";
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
            info.Environment["HF_HUB_OFFLINE"] = "1";
        }
        info.ArgumentList.Add(script);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start speech recognition.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new { input = source, language, ffmpeg, model, transliterate, device = chosenDevice, clips = clips.Select(c => new { start = c.Start, end = c.End }) }));
        process.StandardInput.Close();
        await Task.WhenAll(output, error, process.WaitForExitAsync());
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
            var result = await RunAsync("cpu");
            var detail = exception.Message.Replace("AUDIOCUTTER_GPU_ATTEMPT", "").Replace("AUDIOCUTTER_GPU_ERROR:", "").Trim();
            return result with { Notice = "NVIDIA GPU unavailable; used CPU. " + detail };
        }
    }
}
