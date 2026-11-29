using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace AudioCutter;

public static class VoiceRecognition
{
    public sealed record Range(double Start, double End);
    public sealed record Result(string Text, string Name);
    public sealed record Response(string Language, Result[] Results);

    public static async Task<Response> RecognizeAsync(string source, string language, Range[] clips, bool transliterate = true, string? packageDirectory = null)
    {
        var packageRoot = packageDirectory is null ? AppContext.BaseDirectory : Path.GetFullPath(packageDirectory);
        var bundledPython = Path.Combine(packageRoot, "runtime", "python.exe");
        var useBundledPython = File.Exists(bundledPython);
        var python = useBundledPython ? bundledPython : Environment.GetEnvironmentVariable("AUDIOCUTTER_PYTHON");
        if (string.IsNullOrWhiteSpace(python)) python = @"D:\phraseSplitter\.venv\Scripts\python.exe";
        if (!File.Exists(python))
            throw new InvalidOperationException("Speech recognition needs the phraseSplitter Python environment. Set AUDIOCUTTER_PYTHON to a Python executable with faster-whisper installed, or set up D:\\phraseSplitter\\.venv.");
        var script = Path.Combine(packageRoot, "recognize_voice.py");
        var ffmpeg = Path.Combine(packageRoot, "ffmpeg.exe");
        var bundledModel = Path.Combine(packageRoot, "models", "faster-whisper-small");
        if (useBundledPython && !File.Exists(Path.Combine(bundledModel, "model.bin")))
            throw new InvalidOperationException("The bundled speech model is missing. Keep the models folder beside AudioCutter.exe.");
        var model = Directory.Exists(bundledModel) ? bundledModel : "small";
        if (!File.Exists(script) || !File.Exists(ffmpeg))
            throw new InvalidOperationException("recognize_voice.py and ffmpeg.exe must be beside AudioCutter.exe.");
        var info = new ProcessStartInfo(python)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        info.Environment["PYTHONIOENCODING"] = "utf-8";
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
        await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new { input = source, language, ffmpeg, model, transliterate, clips = clips.Select(c => new { start = c.Start, end = c.End }) }));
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
}
