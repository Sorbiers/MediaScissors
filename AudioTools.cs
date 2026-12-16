using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace AudioCutter;

public static class AudioTools
{
    public sealed record TrackTags(string? Title = null, string? Artist = null, string? Album = null);
    public sealed record VideoExportOptions(string? Title = null, long? AudioBitrate = null, long? VideoBitrate = null, bool Overwrite = true, string? SubtitleWorkingDirectory = null);
    public sealed record MediaRange(double Start, double End);
    public sealed record ExportTiming(double Speed = 1, double? FrameIntervalSeconds = null, int FramesPerSecond = 30)
    {
        public bool IsTimeLapse => FrameIntervalSeconds is not null;
        public bool IsDefault => !IsTimeLapse && Math.Abs(Speed - 1) < 0.000001;
    }
    public sealed record SourcePart(string Path, double Duration, bool HasVideo);

    public static async Task AppendSourcesAsync(IReadOnlyList<SourcePart> sources, string output, CancellationToken cancellation = default, IProgress<double>? progress = null)
    {
        if (sources.Count < 2 || sources.Any(s => !double.IsFinite(s.Duration) || s.Duration <= 0))
            throw new ArgumentException("At least two valid sources are required.", nameof(sources));
        var hasVideo = sources.Any(s => s.HasVideo);
        var width = 0; var height = 0; var fps = "30";
        if (hasVideo)
        {
            var probe = await RunTextAsync("ffprobe", ["-v", "error", "-select_streams", "V:0", "-show_entries", "stream=width,height,avg_frame_rate", "-of", "json", sources.First(s => s.HasVideo).Path]);
            using var json = JsonDocument.Parse(probe);
            var stream = json.RootElement.GetProperty("streams")[0];
            width = stream.GetProperty("width").GetInt32(); height = stream.GetProperty("height").GetInt32();
            width += width % 2; height += height % 2;
            var rate = stream.GetProperty("avg_frame_rate").GetString()?.Split('/');
            if (rate is { Length: 2 } && int.TryParse(rate[0], out var num) && int.TryParse(rate[1], out var den) && num > 0 && den > 0 && (double)num / den <= 120)
                fps = $"{num}/{den}";
        }
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-y" };
        foreach (var source in sources) args.AddRange(["-i", source.Path]);
        var filters = new List<string>();
        for (var i = 0; i < sources.Count; i++)
        {
            var duration = sources[i].Duration.ToString("0.######", CultureInfo.InvariantCulture);
            filters.Add($"[{i}:a:0]aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo,apad,atrim=duration={duration},asetpts=PTS-STARTPTS[a{i}]");
            if (hasVideo)
            {
                if (sources[i].HasVideo)
                    filters.Add($"[{i}:V:0]fps={fps},scale={width}:{height}:force_original_aspect_ratio=decrease,pad={width}:{height}:(ow-iw)/2:(oh-ih)/2,setsar=1,setpts=PTS-STARTPTS[v{i}]");
                else filters.Add($"color=c=black:s={width}x{height}:r={fps}:d={duration},setsar=1[v{i}]");
            }
        }
        var inputs = string.Concat(Enumerable.Range(0, sources.Count).Select(i => hasVideo ? $"[v{i}][a{i}]" : $"[a{i}]"));
        filters.Add(inputs + $"concat=n={sources.Count}:v={(hasVideo ? 1 : 0)}:a=1" + (hasVideo ? "[vout][aout]" : "[aout]"));
        args.AddRange(["-filter_complex", string.Join(';', filters), "-map", "[aout]", "-map_metadata", "-1", "-map_chapters", "-1"]);
        if (hasVideo) args.AddRange(["-map", "[vout]", "-c:v", "libx264", "-preset", "veryfast", "-crf", "18", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "256k", "-movflags", "+faststart"]);
        else args.AddRange(["-c:a", "pcm_s16le"]);
        args.AddRange(["-progress", "pipe:1", "-nostats", output]);
        await RunProgressAsync(args, sources.Sum(s => s.Duration), cancellation, progress);
    }

    public static async Task ExportMergedAsync(string input, string output, IReadOnlyList<MediaRange> ranges, bool video,
        string bitrate, int? sampleRate, TrackTags? tags = null, bool coverArt = false, bool overwrite = true,
        CancellationToken cancellation = default, IProgress<double>? progress = null, ExportTiming? timing = null)
    {
        timing ??= new ExportTiming();
        if (!double.IsFinite(timing.Speed) || timing.Speed < .25 || timing.Speed > 4 ||
            (timing.IsTimeLapse && (!video || Math.Abs(timing.Speed - 1) > .000001 || !double.IsFinite(timing.FrameIntervalSeconds!.Value) || timing.FrameIntervalSeconds < .01 || timing.FrameIntervalSeconds > 3600 || timing.FramesPerSecond is < 1 or > 120)))
            throw new ArgumentException("Use a speed from 0.25 to 4, or a video frame interval from 0.01 to 3600 seconds and 1 to 120 FPS.", nameof(timing));
        if (ranges.Count == 0 || ranges.Any(r => !double.IsFinite(r.Start) || !double.IsFinite(r.End) || r.Start < 0 || r.End <= r.Start))
            throw new ArgumentException("At least one valid segment is required.", nameof(ranges));
        if (Path.GetFullPath(input).Equals(Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose a different filename to preserve the source file.");
        var directory = Path.GetDirectoryName(Path.GetFullPath(output))!;
        var temporary = Path.Combine(directory, $".mediascissors-{Guid.NewGuid():N}" + (video ? ".mp4" : ".mp3"));
        string? cover = null;
        try
        {
            var arguments = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-i", input };
            if (coverArt && !video)
            {
                cover = Path.Combine(directory, $".mediascissors-cover-{Guid.NewGuid():N}.png");
                cancellation.ThrowIfCancellationRequested();
                await File.WriteAllBytesAsync(cover, await ReadVideoFramePngAsync(input, ranges[0].Start, cancellation), cancellation);
                arguments.AddRange(["-i", cover]);
            }
            var filters = new List<string>();
            if (!timing.IsTimeLapse) filters.Add(ranges.Count == 1 ? "[0:a:0]anull[a0]" : $"[0:a:0]asplit={ranges.Count}" + string.Concat(Enumerable.Range(0, ranges.Count).Select(i => $"[a{i}]")));
            if (video) filters.Add(ranges.Count == 1 ? "[0:v:0]null[v0]" : $"[0:v:0]split={ranges.Count}" + string.Concat(Enumerable.Range(0, ranges.Count).Select(i => $"[v{i}]")));
            for (var i = 0; i < ranges.Count; i++)
            {
                var start = ranges[i].Start.ToString("0.######", CultureInfo.InvariantCulture);
                var end = ranges[i].End.ToString("0.######", CultureInfo.InvariantCulture);
                if (!timing.IsTimeLapse) filters.Add($"[a{i}]atrim=start={start}:end={end},asetpts=PTS-STARTPTS[at{i}]");
                if (video)
                {
                    var select = timing.IsTimeLapse ? $",select='isnan(prev_selected_t)+gte(t-prev_selected_t\\,{timing.FrameIntervalSeconds!.Value.ToString("0.######", CultureInfo.InvariantCulture)})',setpts=PTS-STARTPTS" : "";
                    filters.Add($"[v{i}]trim=start={start}:end={end},setpts=PTS-STARTPTS{select},pad=ceil(iw/2)*2:ceil(ih/2)*2[vt{i}]");
                }
            }
            var inputs = string.Concat(Enumerable.Range(0, ranges.Count).Select(i => timing.IsTimeLapse ? $"[vt{i}]" : video ? $"[vt{i}][at{i}]" : $"[at{i}]"));
            filters.Add(inputs + $"concat=n={ranges.Count}:v={(video ? 1 : 0)}:a={(timing.IsTimeLapse ? 0 : 1)}" + (video ? (timing.IsTimeLapse ? "[joinedv]" : "[joinedv][joineda]") : "[joineda]"));
            if (!timing.IsTimeLapse)
            {
                var tempo = new List<double>();
                var remaining = timing.Speed;
                while (remaining < .5) { tempo.Add(.5); remaining /= .5; }
                while (remaining > 2) { tempo.Add(2); remaining /= 2; }
                if (Math.Abs(remaining - 1) > .000001) tempo.Add(remaining);
                filters.Add("[joineda]" + (tempo.Count == 0 ? "anull" : string.Join(',', tempo.Select(t => "atempo=" + t.ToString("0.######", CultureInfo.InvariantCulture)))) + "[outa]");
            }
            if (video)
            {
                var retime = timing.IsTimeLapse ? $"setpts=N/({timing.FramesPerSecond}*TB),fps={timing.FramesPerSecond}" : $"setpts=PTS/{timing.Speed.ToString("0.######", CultureInfo.InvariantCulture)}";
                filters.Add($"[joinedv]{retime}[outv]");
            }
            arguments.AddRange(["-filter_complex", string.Join(';', filters)]);
            if (!timing.IsTimeLapse) arguments.AddRange(["-map", "[outa]"]);
            if (video)
            {
                arguments.AddRange(["-map", "[outv]", "-c:v", "libx264", "-preset", "medium", "-crf", "18", "-pix_fmt", "yuv420p"]);
                if (timing.IsTimeLapse) arguments.Add("-an"); else arguments.AddRange(["-c:a", "aac", "-b:a", "192k"]);
                arguments.AddRange(["-movflags", "+faststart"]);
            }
            else
            {
                if (cover is not null) arguments.AddRange(["-map", "1:v:0", "-c:v", "copy", "-disposition:v:0", "attached_pic"]);
                arguments.AddRange(["-c:a", "libmp3lame", "-b:a", bitrate, "-write_id3v1", "0"]);
                if (sampleRate is not null) arguments.AddRange(["-ar", sampleRate.Value.ToString(CultureInfo.InvariantCulture)]);
            }
            arguments.AddRange(["-map_metadata", "-1", "-map_metadata:s", "-1", "-map_chapters", "-1"]);
            if (!video && tags is not null)
            {
                if (!string.IsNullOrWhiteSpace(tags.Title)) arguments.AddRange(["-metadata", "title=" + tags.Title]);
                if (!string.IsNullOrWhiteSpace(tags.Artist)) arguments.AddRange(["-metadata", "artist=" + tags.Artist]);
                if (!string.IsNullOrWhiteSpace(tags.Album)) arguments.AddRange(["-metadata", "album=" + tags.Album]);
            }
            arguments.AddRange(["-progress", "pipe:1", "-nostats", temporary]);
            var duration = timing.IsTimeLapse ? ranges.Sum(r => Math.Ceiling((r.End - r.Start) / timing.FrameIntervalSeconds!.Value)) / timing.FramesPerSecond : ranges.Sum(r => r.End - r.Start) / timing.Speed;
            await RunProgressAsync(arguments, duration, cancellation, progress);
            cancellation.ThrowIfCancellationRequested();
            File.Move(temporary, output, overwrite);
        }
        finally
        {
            foreach (var path in new[] { temporary, cover }.OfType<string>())
                try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
    public static async Task<bool> HasVideoAsync(string input)
    {
        var output = await RunTextAsync("ffprobe", ["-v", "error", "-select_streams", "v", "-show_entries", "stream=index:stream_disposition=attached_pic", "-of", "json", input]);
        using var json = JsonDocument.Parse(output);
        return json.RootElement.TryGetProperty("streams", out var streams) && streams.EnumerateArray().Any(stream =>
            !stream.TryGetProperty("disposition", out var disposition) || !disposition.TryGetProperty("attached_pic", out var attached) || attached.GetInt32() == 0);
    }

    public static Task<byte[]> ReadVideoFrameAsync(string input, double time) => RunBinaryAsync("ffmpeg",
        ["-hide_banner", "-loglevel", "error", "-nostdin", "-ss", Math.Max(0, time).ToString("0.######", CultureInfo.InvariantCulture), "-i", input, "-map", "0:v:0", "-frames:v", "1", "-vf", "scale=640:-2:out_range=pc,format=yuvj420p", "-color_range", "pc", "-f", "image2pipe", "-vcodec", "mjpeg", "-"]);

    public static Task<byte[]> ReadVideoFramePngAsync(string input, double time, CancellationToken cancellation = default) => RunBinaryAsync("ffmpeg",
        ["-hide_banner", "-loglevel", "error", "-nostdin", "-ss", Math.Max(0, time).ToString("0.######", CultureInfo.InvariantCulture), "-i", input, "-map", "0:v:0", "-frames:v", "1", "-c:v", "png", "-threads", "1", "-f", "image2pipe", "-"], cancellation);

    public static async Task<double[]> GetVideoFrameTimesAsync(string input, double start, double end, CancellationToken cancellation, IProgress<int>? progress = null)
    {
        var originText = await RunTextAsync("ffprobe", ["-v", "error", "-show_entries", "format=start_time", "-of", "default=noprint_wrappers=1:nokey=1", input]);
        var origin = double.TryParse(originText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
        var interval = $"{(start + origin).ToString("0.######", CultureInfo.InvariantCulture)}%";
        using var process = Start("ffprobe", ["-v", "error", "-select_streams", "v:0", "-read_intervals", interval, "-show_frames", "-show_entries", "frame=best_effort_timestamp_time", "-of", "csv=p=0", input], true);
        using var registration = cancellation.Register(() => { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } });
        var error = process.StandardError.ReadToEndAsync();
        var times = new List<double>();
        var reachedEnd = false;
        while (await process.StandardOutput.ReadLineAsync(cancellation) is { } line)
        {
            var value = line.Split(',')[0].Trim();
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var pts)) continue;
            var time = pts - origin;
            if (time >= end - 0.0000001) { reachedEnd = true; break; }
            if (time >= start - 0.0000001) { times.Add(time); if (times.Count % 100 == 0) progress?.Report(times.Count); }
        }
        if (reachedEnd) { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } }
        await process.WaitForExitAsync(cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (process.ExitCode != 0 && !reachedEnd) throw new InvalidOperationException(CompactError(await error));
        times.Sort();
        return times.ToArray();
    }

    public static async Task ExportAllVideoFramesAsync(string input, string directory, double start, double end, CancellationToken cancellation, IProgress<int>? progress = null)
    {
        cancellation.ThrowIfCancellationRequested();
        if (Directory.EnumerateFileSystemEntries(directory).Any()) throw new InvalidOperationException("The frame output folder must be empty.");
        var work = Path.Combine(directory, ".partial_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var pattern = Path.Combine(work, "frame_%06d.png");
        using var process = Start("ffmpeg", ["-hide_banner", "-loglevel", "error", "-nostdin", "-n", "-ss", start.ToString("0.######", CultureInfo.InvariantCulture), "-i", input, "-t", (end - start).ToString("0.######", CultureInfo.InvariantCulture), "-map", "0:v:0", "-fps_mode", "passthrough", "-c:v", "png", "-threads", "1", "-progress", "pipe:1", "-nostats", pattern], true);
        using var registration = cancellation.Register(() => { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } });
        var error = process.StandardError.ReadToEndAsync();
        while (await process.StandardOutput.ReadLineAsync(cancellation) is { } line)
            if (line.StartsWith("frame=", StringComparison.Ordinal) && int.TryParse(line.AsSpan(6).Trim(), out var count)) progress?.Report(count);
        await process.WaitForExitAsync(cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new InvalidOperationException(CompactError(await error));
        foreach (var frame in Directory.EnumerateFiles(work, "frame_*.png"))
        {
            cancellation.ThrowIfCancellationRequested();
            File.Move(frame, Path.Combine(directory, Path.GetFileName(frame)), overwrite: false);
        }
        Directory.Delete(work);
    }

    public static async Task ExportVideoAsync(string input, string output, double start, double end, VideoExportOptions? options = null)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, $".audio-cutter-{Guid.NewGuid():N}.mp4");
        try
        {
            var arguments = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-ss", start.ToString("0.######", CultureInfo.InvariantCulture), "-i", Path.GetFullPath(input), "-t", (end - start).ToString("0.######", CultureInfo.InvariantCulture), "-map", "0:v:0", "-map", "0:a:0?", "-map_metadata", "-1", "-map_metadata:s", "-1", "-map_chapters", "-1", "-c:v", "libx264", "-preset", "medium" };
            if (options?.VideoBitrate is > 0) arguments.AddRange(["-b:v", options.VideoBitrate.Value.ToString(CultureInfo.InvariantCulture)]);
            else arguments.AddRange(["-crf", "18"]);
            var filter = "pad=ceil(iw/2)*2:ceil(ih/2)*2" + (options?.SubtitleWorkingDirectory is null ? "" : ",subtitles=subtitles.srt");
            arguments.AddRange(["-vf", filter, "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", options?.AudioBitrate is > 0 ? options.AudioBitrate.Value.ToString(CultureInfo.InvariantCulture) : "192k"]);
            if (!string.IsNullOrWhiteSpace(options?.Title)) arguments.AddRange(["-metadata", "title=" + options.Title]);
            arguments.AddRange(["-movflags", "+faststart", temporary]);
            await RunTextAsync("ffmpeg", arguments, options?.SubtitleWorkingDirectory);
            File.Move(temporary, output, overwrite: options?.Overwrite ?? true);
        }
        finally { try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    public static async Task ExportVideoWithSubtitlesAsync(string input, string output, double start, double end, string subtitles, string language, bool burnIn = false)
    {
        if (Path.GetFullPath(input).Equals(Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose a different file to preserve the source video.");
        if (burnIn)
        {
            var work = Path.Combine(Path.GetTempPath(), "mediascissors-subtitles-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            var subtitleFile = Path.Combine(work, "subtitles.srt");
            try
            {
                await File.WriteAllTextAsync(subtitleFile, subtitles, new System.Text.UTF8Encoding(false));
                await ExportVideoAsync(input, output, start, end, new VideoExportOptions(SubtitleWorkingDirectory: work));
            }
            finally
            {
                try { File.Delete(subtitleFile); Directory.Delete(work); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            return;
        }
        var folder = Path.GetDirectoryName(Path.GetFullPath(output))!;
        var prefix = Path.Combine(folder, ".mediascissors-" + Guid.NewGuid().ToString("N"));
        var video = prefix + "-video.mp4";
        var srt = prefix + ".srt";
        var result = prefix + "-result.mp4";
        try
        {
            await File.WriteAllTextAsync(srt, subtitles, new System.Text.UTF8Encoding(false));
            await ExportVideoAsync(input, video, start, end);
            var iso = LanguageCatalog.ToIso639ThreeLetter(language);
            await RunTextAsync("ffmpeg", ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-i", video, "-i", srt,
                "-map", "0:v:0", "-map", "0:a:0?", "-map", "1:0", "-c:v", "copy", "-c:a", "copy", "-c:s", "mov_text",
                "-metadata:s:s:0", "language=" + iso, "-disposition:s:0", "default", "-movflags", "+faststart", result]);
            File.Move(result, output, overwrite: true);
        }
        finally
        {
            foreach (var path in new[] { video, srt, result })
                try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
    private static readonly Regex SilenceRegex = new(@"silence_(start|end):\s*(-?\d+(?:\.\d+)?)", RegexOptions.Compiled);

    public static bool IsFfmpegAvailable(out string message)
    {
        var ffmpeg = ResolveTool("ffmpeg");
        var ffprobe = ResolveTool("ffprobe");
        if (ffmpeg is null || ffprobe is null)
        {
            message = "FFmpeg and FFprobe are required. Install a working FFmpeg build or place ffmpeg.exe and ffprobe.exe next to MediaScissors.exe.";
            return false;
        }
        try
        {
            VerifyTool(ffmpeg);
            VerifyTool(ffprobe);
            message = string.Empty;
            return true;
        }
        catch (Exception exception)
        {
            message = "FFmpeg was found but could not run. Replace it with a working FFmpeg build, or place working ffmpeg.exe and ffprobe.exe next to MediaScissors.exe.\n\n" + exception.Message;
            return false;
        }
    }

    public static async Task<double> GetDurationAsync(string input)
    {
        var output = await RunTextAsync("ffprobe", ["-v", "error", "-show_entries", "format=duration", "-of", "default=noprint_wrappers=1:nokey=1", input]);
        if (!double.TryParse(output.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var duration) || !double.IsFinite(duration) || duration <= 0)
            throw new InvalidOperationException("Could not determine the audio duration.");
        return duration;
    }

    public static async Task<ComfyMetadata?> GetComfyMetadataAsync(string input)
    {
        try
        {
            var output = await RunTextAsync("ffprobe", ["-v", "error", "-show_entries", "format_tags=prompt", "-of", "json", input]);
            return ComfyMetadataParser.Parse(output);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or JsonException) { return null; }
    }

    public static async Task<long?> GetAudioBitrateAsync(string input)
    {
        var output = await RunTextAsync("ffprobe", ["-v", "error", "-select_streams", "a:0", "-show_entries", "stream=bit_rate", "-of", "json", input]);
        using var json = JsonDocument.Parse(output);
        if (json.RootElement.TryGetProperty("streams", out var streams) && streams.GetArrayLength() > 0 &&
            streams[0].TryGetProperty("bit_rate", out var value) &&
            long.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bitrate) && bitrate > 0)
            return bitrate;
        return null;
    }

    public static async Task<long?> GetVideoBitrateAsync(string input)
    {
        var output = await RunTextAsync("ffprobe", ["-v", "error", "-select_streams", "v:0", "-show_entries", "stream=bit_rate", "-of", "json", input]);
        using var json = JsonDocument.Parse(output);
        if (json.RootElement.TryGetProperty("streams", out var streams) && streams.GetArrayLength() > 0 &&
            streams[0].TryGetProperty("bit_rate", out var value) &&
            long.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bitrate) && bitrate > 0)
            return bitrate;
        return null;
    }

    public static int NearestMp3Bitrate(long bitrate)
    {
        int[] rates = [8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 192, 224, 256, 320];
        return rates.MinBy(rate => Math.Abs(bitrate - (long)rate * 1000));
    }

    public static async Task<int?> GetAudioSampleRateAsync(string input)
    {
        var output = await RunTextAsync("ffprobe", ["-v", "error", "-select_streams", "a:0", "-show_entries", "stream=sample_rate", "-of", "json", input]);
        using var json = JsonDocument.Parse(output);
        if (json.RootElement.TryGetProperty("streams", out var streams) && streams.GetArrayLength() > 0 &&
            streams[0].TryGetProperty("sample_rate", out var value) && int.TryParse(value.ToString(), out var rate) && rate > 0)
            return rate;
        return null;
    }

    public static int? Mp3SampleRateOverride(int bitrateKbps, int? sourceSampleRate)
    {
        // Low-rate MPEG-2 and high-rate MPEG-1 use different bitrate tables.
        if ((bitrateKbps < 32 || bitrateKbps == 144) && (sourceSampleRate is null || sourceSampleRate >= 32000)) return 24000;
        if (bitrateKbps > 160 && (sourceSampleRate is null || sourceSampleRate < 32000)) return 44100;
        return null;
    }

    public static async Task<float[]> ReadPeaksAsync(string input, int peakCount = 2400, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var duration = await GetDurationAsync(input);
        var expected = Math.Max(1L, (long)Math.Ceiling(duration * 4000));
        var peaks = new float[(int)Math.Min(peakCount, expected)];
        using var process = Start("ffmpeg", ["-hide_banner", "-loglevel", "error", "-nostdin", "-i", input, "-map", "0:a:0", "-vn", "-ac", "1", "-ar", "4000", "-f", "s16le", "-"], true);
        using var registration = cancellation.Register(() => { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } });
        var errors = process.StandardError.ReadToEndAsync();
        var buffer = new byte[65536];
        var leftover = 0; long samples = 0;
        int read;
        while ((read = await process.StandardOutput.BaseStream.ReadAsync(buffer.AsMemory(leftover), cancellation)) > 0)
        {
            var length = read + leftover;
            for (var offset = 0; offset + 1 < length; offset += 2)
            {
                var index = (int)Math.Min(peaks.Length - 1, samples * peaks.Length / expected);
                var value = Math.Abs((int)System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(offset, 2))) / 32768f;
                if (value > peaks[index]) peaks[index] = value;
                samples++;
            }
            leftover = length % 2;
            if (leftover != 0) buffer[0] = buffer[length - 1];
        }
        await process.WaitForExitAsync(cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new InvalidOperationException(CompactError(await errors));
        if (samples == 0) throw new InvalidOperationException("No audio stream was found in this file.");
        for (var i = 0; i < peaks.Length; i++) peaks[i] = MathF.Pow(peaks[i], .48f);
        return peaks;
    }

    public static async Task<IReadOnlyList<(double Start, double End)>> FindPauseSplitsAsync(string input, double duration, double? pauseSeconds = null)
    {
        if (pauseSeconds is not null && (!double.IsFinite(pauseSeconds.Value) || pauseSeconds.Value < .001 || pauseSeconds.Value > 86400))
            throw new ArgumentOutOfRangeException(nameof(pauseSeconds), "Pause must be between 0.001 and 86400 seconds.");
        // Auto mode detects short pauses first; a specified duration is passed directly to silencedetect.
        var detectionDuration = (pauseSeconds ?? .15).ToString("0.################", CultureInfo.InvariantCulture);
        var log = await RunTextAsync("ffmpeg", ["-hide_banner", "-nostdin", "-i", input, "-af", $"silencedetect=noise=-35dB:d={detectionDuration}", "-f", "null", "-"]);
        var silent = new List<(double Start, double End)>();
        double? start = null;
        foreach (Match match in SilenceRegex.Matches(log))
        {
            var value = Math.Clamp(double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture), 0, duration);
            if (match.Groups[1].Value == "start") start = value;
            else if (start is not null) { silent.Add((start.Value, value)); start = null; }
        }
        if (start is not null) silent.Add((start.Value, duration));
        var threshold = pauseSeconds ?? AutoPause(silent.Where(g => g.Start > 0 && g.End < duration).Select(g => g.End - g.Start));
        var clips = new List<(double Start, double End)>();
        const double padding = .1;
        var cursor = 0d;
        foreach (var pause in silent.Where(g => g.End - g.Start + 0.000001 >= threshold))
        {
            if (pause.Start > cursor + .001)
                clips.Add((Math.Max(0, cursor - padding), Math.Min(duration, pause.Start + padding)));
            cursor = Math.Max(cursor, pause.End);
        }
        if (cursor < duration - .001) clips.Add((Math.Max(0, cursor - padding), duration));
        for (var i = 1; i < clips.Count; i++)
        {
            if (clips[i - 1].End > clips[i].Start)
            {
                var middle = (clips[i - 1].End + clips[i].Start) / 2;
                clips[i - 1] = (clips[i - 1].Start, middle);
                clips[i] = (middle, clips[i].End);
            }
        }
        return clips;
    }

    public static async Task ExportMp3Async(string input, string output, double start, double end, string bitrate, int? sampleRate = null, bool overwrite = true, TrackTags? tags = null, bool coverArt = false)
    {
        if (!overwrite && Path.Exists(output)) throw new IOException($"The destination already exists: {output}");
        var directory = Path.GetDirectoryName(Path.GetFullPath(output))!;
        var temporary = Path.Combine(directory, $".audio-cutter-{Guid.NewGuid():N}.mp3");
        using (new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        var ownsTemporary = true;
        try
        {
            await EncodeMp3Async(input, temporary, start, end, bitrate, sampleRate, tags, coverArt);
            File.Move(temporary, output, overwrite);
            ownsTemporary = false;
        }
        finally
        {
            if (ownsTemporary) { try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }
    }

    private static async Task EncodeMp3Async(string input, string output, double start, double end, string bitrate, int? sampleRate, TrackTags? tags, bool coverArt)
    {
        var position = start.ToString("0.######", CultureInfo.InvariantCulture);
        var arguments = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-ss", position, "-i", input };
        string? coverPath = null;
        try
        {
        if (coverArt)
        {
            var frame = await ReadVideoFrameAsync(input, start);
            if (frame.Length == 0) throw new InvalidOperationException("No video frame was found for cover art.");
            coverPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, $".audio-cutter-cover-{Guid.NewGuid():N}.jpg");
            await File.WriteAllBytesAsync(coverPath, frame);
            arguments.AddRange(["-i", coverPath]);
        }
        arguments.AddRange(["-t", (end - start).ToString("0.######", CultureInfo.InvariantCulture), "-map", "0:a:0"]);
        if (coverArt) arguments.AddRange(["-map", "1:v:0", "-c:v", "copy", "-disposition:v:0", "attached_pic"]);
        else arguments.Add("-vn");
        arguments.AddRange(["-c:a", "libmp3lame", "-b:a", bitrate]);
        arguments.AddRange(["-map_metadata", "-1", "-map_metadata:s", "-1", "-map_chapters", "-1", "-write_id3v1", "0"]);
        if (tags is not null)
        {
            if (!string.IsNullOrWhiteSpace(tags.Title)) arguments.AddRange(["-metadata", "title=" + tags.Title]);
            if (!string.IsNullOrWhiteSpace(tags.Artist)) arguments.AddRange(["-metadata", "artist=" + tags.Artist]);
            if (!string.IsNullOrWhiteSpace(tags.Album)) arguments.AddRange(["-metadata", "album=" + tags.Album]);
        }
        if (sampleRate is not null) { arguments.Add("-ar"); arguments.Add(sampleRate.Value.ToString(CultureInfo.InvariantCulture)); }
        arguments.Add(output);
        await RunTextAsync("ffmpeg", arguments);
        }
        finally { if (coverPath is not null) { try { File.Delete(coverPath); } catch (IOException) { } catch (UnauthorizedAccessException) { } } }
    }

    private static double AutoPause(IEnumerable<double> gaps)
    {
        var values = gaps.Where(g => g is >= .15 and <= 3).OrderBy(g => g).ToArray();
        if (values.Length < 3) return .45;
        var candidates = values.Zip(values.Skip(1), (a, b) => (Ratio: b / a, A: a, B: b))
            .Where(x => x.B - x.A >= .12 && x.A <= 1 && x.B >= .3).ToArray();
        if (candidates.Length == 0) return .45;
        var choice = candidates.MaxBy(x => x.Ratio);
        return choice.Ratio < 1.8
            ? Math.Clamp(values[values.Length / 2], .25, .8)
            : Math.Clamp(Math.Sqrt(choice.A * choice.B), .2, 1);
    }

    private static async Task<string> RunTextAsync(string tool, IEnumerable<string> arguments, string? workingDirectory = null)
    {
        using var process = Start(tool, arguments, redirectOutput: true, workingDirectory);
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await Task.WhenAll(output, error);
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidOperationException(CompactError(await error));
        return (await output) + "\n" + (await error);
    }

    private static async Task RunProgressAsync(IEnumerable<string> arguments, double duration, CancellationToken cancellation, IProgress<double>? progress)
    {
        cancellation.ThrowIfCancellationRequested();
        using var process = Start("ffmpeg", arguments, redirectOutput: true);
        using var registration = cancellation.Register(() => { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } });
        var error = process.StandardError.ReadToEndAsync();
        while (await process.StandardOutput.ReadLineAsync() is { } line)
        {
            if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out var micros) && duration > 0)
                progress?.Report(Math.Clamp(micros / 1_000_000d / duration, 0, 1));
        }
        await process.WaitForExitAsync();
        cancellation.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new InvalidOperationException(CompactError(await error));
        progress?.Report(1);
    }

    private static async Task<byte[]> RunBinaryAsync(string tool, IEnumerable<string> arguments, CancellationToken cancellation = default)
    {
        using var process = Start(tool, arguments, redirectOutput: true);
        using var registration = cancellation.Register(() => { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } });
        using var stream = new MemoryStream();
        var copy = process.StandardOutput.BaseStream.CopyToAsync(stream, cancellation);
        var errors = process.StandardError.ReadToEndAsync();
        await Task.WhenAll(copy, errors);
        await process.WaitForExitAsync(cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new InvalidOperationException(CompactError(await errors));
        return stream.ToArray();
    }

    private static Process Start(string tool, IEnumerable<string> arguments, bool redirectOutput, string? workingDirectory = null)
    {
        var path = ResolveTool(tool) ?? throw new InvalidOperationException($"{tool}.exe was not found. Run install_prerequisites.bat in the MediaScissors folder, or put {tool}.exe next to the app.");
        var info = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = redirectOutput };
        if (workingDirectory is not null) info.WorkingDirectory = workingDirectory;
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return Process.Start(info) ?? throw new InvalidOperationException($"Could not start {tool}.exe.");
    }

    private static string? ResolveTool(string tool)
    {
        var local = Path.Combine(AppContext.BaseDirectory, tool + ".exe");
        if (File.Exists(local)) return local;
        try
        {
            var info = new ProcessStartInfo("where.exe", tool + ".exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var where = Process.Start(info);
            var result = where?.StandardOutput.ReadLine();
            where?.WaitForExit();
            return string.IsNullOrWhiteSpace(result) ? null : result.Trim();
        }
        catch { return null; }
    }

    private static void VerifyTool(string path)
    {
        using var process = Process.Start(new ProcessStartInfo(path, "-version")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        }) ?? throw new InvalidOperationException($"Could not start {Path.GetFileName(path)}.");
        if (!process.WaitForExit(4000))
        {
            try { process.Kill(entireProcessTree: true); } catch { /* Best-effort cleanup. */ }
            throw new InvalidOperationException($"{Path.GetFileName(path)} did not respond.");
        }
        if (process.ExitCode != 0) throw new InvalidOperationException($"{Path.GetFileName(path)} exited with code {process.ExitCode}.");
    }

    private static string CompactError(string error)
    {
        var text = error.Trim();
        if (string.IsNullOrWhiteSpace(text)) return "FFmpeg did not complete the operation.";
        return text.Length > 900 ? text[^900..] : text;
    }
}
