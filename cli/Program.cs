using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using AudioCutter;

Console.OutputEncoding = new UTF8Encoding(false);
Console.InputEncoding = new UTF8Encoding(false);
return await CommandLine.RunAsync(args, Console.Out, Console.Error);

internal static class CommandLine
{
    private sealed record Options(string Input, string Output, double? Pause, string Language, string Device,
        string Format, int? AudioKbps, int? VideoKbps, bool Transliterate, bool Underscores);

    private const string Usage = """
        Usage: MediaScissors.Cli.exe --input <file.mp4> --output <folder> [options]

        Split a video on pauses, recognize each fragment, and export without opening a window.
        Defaults: MP3, automatic pause and language, GPU when available, source audio bitrate,
        original alphabet and spaces in filenames, recognized text in the Title tag.

          -i, --input <file>          Source MP4 video
          -o, --output <folder>       Destination folder (created if necessary)
          --pause <auto|seconds>      Minimum pause length; default: auto
          --language <auto|code>      Recognition language, e.g. en, uk, de, es
          --device <auto|cpu|cuda>    Recognition device; default: auto
          --format <mp3|mp4|both>     Output format; default: mp3
          --bitrate <source|kbps>     MP3/AAC audio bitrate; default: source
          --video-bitrate <source|kbps>  MP4 video bitrate; default: source
          --transliterate             Transliterate recognized filenames when possible
          --underscores               Use underscores instead of spaces in filenames
          -h, --help                  Show this help

        Exit codes: 0 success, 1 processing failed, 2 invalid arguments.
        Existing files are never overwritten; duplicate names get numbered suffixes.
        """;

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 1 && args[0] is "--help" or "-h") { await output.WriteLineAsync(Usage); return 0; }
        Options options;
        try { options = Parse(args); }
        catch (ArgumentException exception) { await error.WriteLineAsync(exception.Message + "\n\n" + Usage); return 2; }

        try
        {
            if (!File.Exists(options.Input) || !Path.GetExtension(options.Input).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Input must be an existing MP4 video file.");
            if (!AudioTools.IsFfmpegAvailable(out var problem)) throw new InvalidOperationException(problem);
            if (!await AudioTools.HasVideoAsync(options.Input)) throw new InvalidOperationException("The input file does not contain a video stream.");
            Directory.CreateDirectory(options.Output);

            await output.WriteLineAsync("Analyzing audio and detecting pauses...");
            var durationTask = AudioTools.GetDurationAsync(options.Input);
            var audioRateTask = AudioTools.GetAudioBitrateAsync(options.Input);
            var sampleRateTask = AudioTools.GetAudioSampleRateAsync(options.Input);
            var videoRateTask = AudioTools.GetVideoBitrateAsync(options.Input);
            await Task.WhenAll(durationTask, audioRateTask, sampleRateTask, videoRateTask);
            var ranges = await AudioTools.FindPauseSplitsAsync(options.Input, durationTask.Result, options.Pause);
            if (ranges.Count == 0) throw new InvalidOperationException("No fragments were found in the input.");
            await output.WriteLineAsync($"Found {ranges.Count} fragments. Recognizing speech...");
            var recognition = await VoiceRecognition.RecognizeAsync(options.Input, options.Language,
                ranges.Select(range => new VoiceRecognition.Range(range.Start, range.End)).ToArray(), transliterate: false, device: options.Device);
            if (recognition.Results.Length != ranges.Count) throw new InvalidOperationException("Recognition returned an unexpected number of fragments.");
            await output.WriteLineAsync($"Recognition: Whisper small, {recognition.Language}, {recognition.Device?.ToUpperInvariant() ?? "CPU"}.");
            if (!string.IsNullOrWhiteSpace(recognition.Notice)) await error.WriteLineAsync(recognition.Notice);

            var audioKbps = options.AudioKbps ?? (audioRateTask.Result is long sourceRate ? AudioTools.NearestMp3Bitrate(sourceRate) : 192);
            var videoAudioRate = options.AudioKbps is int explicitRate ? explicitRate * 1000L : audioRateTask.Result;
            var videoRate = options.VideoKbps is int explicitVideoRate ? explicitVideoRate * 1000L : videoRateTask.Result;
            var sampleRate = AudioTools.Mp3SampleRateOverride(audioKbps, sampleRateTask.Result);
            if (options.Format is "mp3" or "both")
                await output.WriteLineAsync($"MP3 bitrate: {audioKbps} kbps" + (audioRateTask.Result is long source ? $" (source: {source / 1000.0:0.#} kbps)." : " (source bitrate unavailable)."));
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var saved = 0;
            for (var i = 0; i < ranges.Count; i++)
            {
                var title = recognition.Results[i].Text;
                var stem = SafeStem(title, i + 1, options.Transliterate, options.Underscores);
                var range = ranges[i];
                if (options.Format is "mp3" or "both")
                {
                    var destination = AvailablePath(options.Output, stem, ".mp3", reserved);
                    await AudioTools.ExportMp3Async(options.Input, destination, range.Start, range.End, $"{audioKbps}k", sampleRate,
                        overwrite: false, tags: new AudioTools.TrackTags(Title: title));
                    await output.WriteLineAsync($"Saved {++saved}: {destination}");
                }
                if (options.Format is "mp4" or "both")
                {
                    var destination = AvailablePath(options.Output, stem, ".mp4", reserved);
                    await AudioTools.ExportVideoAsync(options.Input, destination, range.Start, range.End,
                        new AudioTools.VideoExportOptions(title, videoAudioRate, videoRate, Overwrite: false));
                    await output.WriteLineAsync($"Saved {++saved}: {destination}");
                }
            }
            await output.WriteLineAsync($"Finished: {ranges.Count} fragments, {saved} files.");
            return 0;
        }
        catch (Exception exception)
        {
            await error.WriteLineAsync("Processing failed: " + exception.Message);
            return 1;
        }
    }

    private static Options Parse(string[] args)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            var key = args[i] switch { "-i" => "--input", "-o" => "--output", _ => args[i].ToLowerInvariant() };
            if (key is "--transliterate" or "--underscores")
            {
                if (!flags.Add(key)) throw new ArgumentException($"Duplicate option: {key}");
                continue;
            }
            if (key is not ("--input" or "--output" or "--pause" or "--language" or "--device" or "--format" or "--bitrate" or "--video-bitrate"))
                throw new ArgumentException($"Unknown option: {args[i]}");
            if (i + 1 == args.Length || args[i + 1].StartsWith('-')) throw new ArgumentException($"Missing value for {key}.");
            if (!values.TryAdd(key, args[++i])) throw new ArgumentException($"Duplicate option: {key}");
        }
        if (!values.TryGetValue("--input", out var input) || string.IsNullOrWhiteSpace(input) ||
            !values.TryGetValue("--output", out var output) || string.IsNullOrWhiteSpace(output))
            throw new ArgumentException("Both --input and --output are required.");
        if (!SettingsStore.TryParsePause(values.GetValueOrDefault("--pause", "auto"), out var pause)) throw new ArgumentException("Pause must be auto or between 0.001 and 86400 seconds.");
        var language = values.GetValueOrDefault("--language", "auto").ToLowerInvariant();
        if (language != "auto" && !LanguageCatalog.All.Any(item => item.Code == language)) throw new ArgumentException($"Unsupported recognition language: {language}");
        var device = values.GetValueOrDefault("--device", "auto").ToLowerInvariant();
        if (device is not ("auto" or "cpu" or "cuda")) throw new ArgumentException("Device must be auto, cpu, or cuda.");
        var format = values.GetValueOrDefault("--format", "mp3").ToLowerInvariant();
        if (format is not ("mp3" or "mp4" or "both")) throw new ArgumentException("Format must be mp3, mp4, or both.");
        var audio = ParseKbps(values.GetValueOrDefault("--bitrate", "source"), "audio");
        var video = ParseKbps(values.GetValueOrDefault("--video-bitrate", "source"), "video");
        if (format != "mp4" && audio is int rate && !new[] { 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 192, 224, 256, 320 }.Contains(rate))
            throw new ArgumentException("Audio bitrate must be a supported MP3 bitrate in kbps (8–320), or source.");
        try { return new Options(Path.GetFullPath(input), Path.GetFullPath(output), pause, language, device, format, audio, video, flags.Contains("--transliterate"), flags.Contains("--underscores")); }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException) { throw new ArgumentException("Invalid input or output path: " + exception.Message); }
    }

    private static int? ParseKbps(string value, string label)
    {
        if (value.Equals("source", StringComparison.OrdinalIgnoreCase)) return null;
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var rate) || rate < 1 || rate > 200000)
            throw new ArgumentException($"Invalid {label} bitrate: {value}");
        return rate;
    }

    private static string SafeStem(string title, int number, bool transliterate, bool underscores)
    {
        var stem = transliterate ? FilenameFormatter.FromTitle(title, true, underscores) :
            Regex.Replace(string.Concat(title.Normalize(NormalizationForm.FormC).Select(c =>
                char.IsControl(c) || Path.GetInvalidFileNameChars().Contains(c) || c == '_' ? ' ' : c)), @"\s+", " ").Trim().TrimEnd('.', ' ');
        if (stem.Length > 90) stem = stem[..(char.IsHighSurrogate(stem[89]) ? 89 : 90)].TrimEnd('.', ' ');
        if (string.IsNullOrWhiteSpace(stem)) stem = $"Fragment {number:000}";
        var device = stem.Split('.')[0];
        if (device.Equals("CON", StringComparison.OrdinalIgnoreCase) || device.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) || device.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase) || device.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            device.Equals("AUX", StringComparison.OrdinalIgnoreCase) || device.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
            (device.Length == 4 && (device.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || device.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && (device[3] is >= '1' and <= '9' || "¹²³".Contains(device[3]))))
            stem = "Fragment " + stem;
        return underscores ? stem.Replace(' ', '_') : stem.Replace('_', ' ');
    }

    private static string AvailablePath(string folder, string stem, string extension, HashSet<string> reserved)
    {
        var candidate = Path.Combine(folder, stem + extension);
        for (var number = 2; File.Exists(candidate) || Directory.Exists(candidate) || reserved.Contains(candidate); number++)
            candidate = Path.Combine(folder, $"{stem} ({number}){extension}");
        reserved.Add(candidate);
        return candidate;
    }
}
