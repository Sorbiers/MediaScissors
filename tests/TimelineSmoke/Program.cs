using AudioCutter;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

if (args.Length != 3) throw new ArgumentException("Provide a short video, a short MP3, and an empty output folder.");
var (video, audio, directory) = (Path.GetFullPath(args[0]), Path.GetFullPath(args[1]), Path.GetFullPath(args[2]));
Directory.CreateDirectory(directory);
var videoDuration = await AudioTools.GetDurationAsync(video);
var audioDuration = await AudioTools.GetDurationAsync(audio);
var wav = Path.Combine(directory, "appended.wav");
var combined = Path.Combine(directory, "appended.mp4");
var reversed = Path.Combine(directory, "audio-first.mp4");
var mergedMp3 = Path.Combine(directory, "merged.mp3");
var mergedVideo = Path.Combine(directory, "merged.mp4");
var fastAudio = Path.Combine(directory, "fast.mp3");
var slowVideo = Path.Combine(directory, "slow.mp4");
var lapseVideo = Path.Combine(directory, "timelapse.mp4");
var lapseMerged = Path.Combine(directory, "timelapse-merged.mp4");
var lapseShort = Path.Combine(directory, "timelapse-short.mp4");
var tone = Path.Combine(directory, "tone.wav");
var colorSource = Path.Combine(directory, "colors.mp4");
var colorLapse = Path.Combine(directory, "colors-lapse.mp4");
var progressValues = new List<double>();
await AudioTools.AppendSourcesAsync([new(audio, audioDuration, false), new(audio, audioDuration, false)], wav, progress: new InlineProgress<double>(progressValues.Add));
if (progressValues.Count == 0 || progressValues[^1] != 1) throw new Exception("Append progress was not reported.");
if (Math.Abs(await AudioTools.GetDurationAsync(wav) - 2 * audioDuration) > .15 || await AudioTools.HasVideoAsync(wav)) throw new Exception("Audio-only append failed.");
await AudioTools.AppendSourcesAsync([new(video, videoDuration, true), new(audio, audioDuration, false)], combined);
if (!await AudioTools.HasVideoAsync(combined) || Math.Abs(await AudioTools.GetDurationAsync(combined) - videoDuration - audioDuration) > .25) throw new Exception("Mixed audio/video append failed.");
if ((await AudioTools.ReadPeaksAsync(combined)).Length == 0) throw new Exception("Appended timeline has no waveform.");
await AudioTools.AppendSourcesAsync([new(audio, audioDuration, false), new(video, videoDuration, true)], reversed);
var black = await AudioTools.ReadVideoFramePngAsync(reversed, .2);
var picture = await AudioTools.ReadVideoFramePngAsync(reversed, audioDuration + .2);
if (black.SequenceEqual(picture) || Math.Abs(await AudioTools.GetDurationAsync(reversed) - videoDuration - audioDuration) > .25) throw new Exception("Audio-first append did not preserve video order.");
var ranges = new[] { new AudioTools.MediaRange(.1, .6), new AudioTools.MediaRange(1, 1.5) };
await AudioTools.ExportMergedAsync(video, mergedMp3, ranges, false, "128k", null, new AudioTools.TrackTags("Merged title"));
await AudioTools.ExportMergedAsync(video, mergedVideo, ranges, true, "128k", null);
if (await AudioTools.HasVideoAsync(mergedMp3) || !await AudioTools.HasVideoAsync(mergedVideo)) throw new Exception("Merged output format is incorrect.");
foreach (var path in new[] { mergedMp3, mergedVideo })
    if (Math.Abs(await AudioTools.GetDurationAsync(path) - 1) > .2) throw new Exception("Merged output duration is incorrect: " + path);
await AudioTools.ExportMergedAsync(video, fastAudio, ranges, false, "128k", null, timing: new AudioTools.ExportTiming(Speed: 2));
await AudioTools.ExportMergedAsync(video, slowVideo, ranges, true, "128k", null, timing: new AudioTools.ExportTiming(Speed: .5));
if (Math.Abs(await AudioTools.GetDurationAsync(fastAudio) - .5) > .2 || Math.Abs(await AudioTools.GetDurationAsync(slowVideo) - 2) > .3)
    throw new Exception("Speed-adjusted output duration is incorrect.");
await AudioTools.ExportMergedAsync(video, lapseVideo, [new AudioTools.MediaRange(.1, 1.9)], true, "128k", null,
    timing: new AudioTools.ExportTiming(FrameIntervalSeconds: .5, FramesPerSecond: 4));
await AudioTools.ExportMergedAsync(video, lapseMerged, ranges, true, "128k", null,
    timing: new AudioTools.ExportTiming(FrameIntervalSeconds: .2, FramesPerSecond: 10));
await AudioTools.ExportMergedAsync(video, lapseShort, [new AudioTools.MediaRange(.1, .2)], true, "128k", null,
    timing: new AudioTools.ExportTiming(FrameIntervalSeconds: 1, FramesPerSecond: 30));
async Task<(int Count, string Rate)> VideoFrames(string path)
{
    using var process = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "ffprobe.exe")) {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        ArgumentList = { "-v", "error", "-count_frames", "-select_streams", "v:0", "-show_entries", "stream=nb_read_frames,r_frame_rate", "-of", "json", path } })!;
    var json = await process.StandardOutput.ReadToEndAsync(); var error = await process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync();
    if (process.ExitCode != 0) throw new Exception(error);
    using var doc = JsonDocument.Parse(json);
    var stream = doc.RootElement.GetProperty("streams")[0];
    return (int.Parse(stream.GetProperty("nb_read_frames").GetString()!), stream.GetProperty("r_frame_rate").GetString()!);
}
var singleFrames = await VideoFrames(lapseVideo);
var mergedFrames = await VideoFrames(lapseMerged);
var shortFrames = await VideoFrames(lapseShort);
if (singleFrames.Count != 4 || singleFrames.Rate != "4/1" || mergedFrames.Count < 4 || mergedFrames.Rate != "10/1" ||
    shortFrames.Count != 1 || shortFrames.Rate != "30/1" ||
    await AudioTools.GetAudioBitrateAsync(lapseVideo) is not null || await AudioTools.GetAudioBitrateAsync(lapseMerged) is not null)
    throw new Exception($"Time-lapse frames, FPS, or audio are incorrect: {singleFrames}, {mergedFrames}.");
using (var generateColors = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe")) {
    UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
    ArgumentList = { "-v", "error", "-f", "lavfi", "-i", "color=c=red:s=64x64:r=10:d=1", "-f", "lavfi", "-i", "color=c=green:s=64x64:r=10:d=1",
        "-f", "lavfi", "-i", "color=c=blue:s=64x64:r=10:d=1", "-f", "lavfi", "-i", "sine=frequency=440:duration=3",
        "-filter_complex", "[0:v][1:v][2:v]concat=n=3:v=1:a=0[v]", "-map", "[v]", "-map", "3:a", "-c:v", "libx264", "-c:a", "aac", "-shortest", colorSource } })!)
{
    var error = await generateColors.StandardError.ReadToEndAsync(); await generateColors.WaitForExitAsync();
    if (generateColors.ExitCode != 0) throw new Exception(error);
}
await AudioTools.ExportMergedAsync(colorSource, colorLapse, [new AudioTools.MediaRange(0, 3)], true, "128k", null,
    timing: new AudioTools.ExportTiming(FrameIntervalSeconds: .8, FramesPerSecond: 2));
async Task<byte[]> Pixel(double time)
{
    using var decode = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe")) {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        ArgumentList = { "-v", "error", "-ss", time.ToString(CultureInfo.InvariantCulture), "-i", colorLapse, "-frames:v", "1", "-vf", "scale=1:1", "-pix_fmt", "rgb24", "-c:v", "rawvideo", "-threads", "1", "-f", "rawvideo", "-" } })!;
    using var data = new MemoryStream(); var read = decode.StandardOutput.BaseStream.CopyToAsync(data); var error = decode.StandardError.ReadToEndAsync();
    await Task.WhenAll(read, error, decode.WaitForExitAsync());
    if (decode.ExitCode != 0 || data.Length != 3) throw new Exception("Could not read time-lapse pixel: " + await error);
    return data.ToArray();
}
var colors = new[] { await Pixel(0), await Pixel(.49), await Pixel(.99), await Pixel(1.49) };
if (!(colors[0][0] > 180 && colors[1][0] > 180 && colors[2][1] > 80 && colors[3][2] > 180))
    throw new Exception("Time-lapse did not sample the expected source-frame intervals.");
using (var generate = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe")) {
    UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
    ArgumentList = { "-v", "error", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=8000:duration=2", "-c:a", "pcm_s16le", tone } })!)
{
    var error = await generate.StandardError.ReadToEndAsync(); await generate.WaitForExitAsync();
    if (generate.ExitCode != 0) throw new Exception(error);
}
async Task<double> Pitch(string path)
{
    using var decode = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe")) {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        ArgumentList = { "-v", "error", "-ss", "0.1", "-i", path, "-t", "0.3", "-ac", "1", "-ar", "8000", "-f", "s16le", "-" } })!;
    using var data = new MemoryStream(); var read = decode.StandardOutput.BaseStream.CopyToAsync(data); var error = decode.StandardError.ReadToEndAsync();
    await Task.WhenAll(read, error, decode.WaitForExitAsync());
    if (decode.ExitCode != 0) throw new Exception(await error);
    var pcm = data.ToArray(); var transitions = 0; short previous = 0;
    for (var i = 0; i + 1 < pcm.Length; i += 2) { var sample = BitConverter.ToInt16(pcm, i); if (previous <= 0 && sample > 0) transitions++; previous = sample; }
    return transitions * 8000d / (pcm.Length / 2);
}
foreach (var speed in new[] { .25, 4.0 })
{
    var target = Path.Combine(directory, $"tone-{speed.ToString(System.Globalization.CultureInfo.InvariantCulture)}.mp3");
    await AudioTools.ExportMergedAsync(tone, target, [new AudioTools.MediaRange(0, 2)], false, "128k", null, timing: new AudioTools.ExportTiming(Speed: speed));
    var pitch = await Pitch(target); var length = await AudioTools.GetDurationAsync(target);
    if (pitch is < 420 or > 460 || Math.Abs(length - 2 / speed) > .2) throw new Exception($"Speed {speed} changed pitch or duration: {pitch} Hz, {length} s.");
}
var separate = Path.Combine(directory, "separate"); Directory.CreateDirectory(separate);
var items = new[] { new BatchExport.Item("part.mp3", .1, .6), new BatchExport.Item("part.mp3", 1, 1.5) };
var batchProgress = new List<double>();
var processedAudio = await BatchExport.SaveProcessedAsync(video, separate, items, false, "128k", null, new AudioTools.ExportTiming(Speed: 2), CancellationToken.None, new InlineProgress<double>(batchProgress.Add));
if (processedAudio.Count != 2 || Path.GetFileName(processedAudio[1]) != "part_002.mp3" || batchProgress.Count == 0 || batchProgress[^1] < .99 ||
    Math.Abs(await AudioTools.GetDurationAsync(processedAudio[0]) - .25) > .15) throw new Exception("Separate speed-adjusted audio export failed.");
var processedVideo = await BatchExport.SaveProcessedAsync(video, separate, items, true, "128k", null, new AudioTools.ExportTiming(FrameIntervalSeconds: .2, FramesPerSecond: 10), CancellationToken.None);
if (processedVideo.Count != 2 || (await VideoFrames(processedVideo[0])).Count < 2 || await AudioTools.GetAudioBitrateAsync(processedVideo[0]) is not null)
    throw new Exception("Separate time-lapse video export failed.");
var single = Path.Combine(directory, "single.mp3");
await AudioTools.ExportMergedAsync(video, single, ranges.Take(1).ToArray(), false, "128k", null);
if (Math.Abs(await AudioTools.GetDurationAsync(single) - .5) > .2) throw new Exception("Single merged segment export failed.");
var sentinel = Path.Combine(directory, "existing.mp3");
await File.WriteAllTextAsync(sentinel, "original file");
try { await AudioTools.ExportMp3Async(video, sentinel, 0, .5, "128k", 1); throw new Exception("Invalid encoding unexpectedly succeeded."); }
catch (InvalidOperationException) { }
if (await File.ReadAllTextAsync(sentinel) != "original file") throw new Exception("An encoding failure damaged the existing output.");
using (var cancel = new CancellationTokenSource())
{
    cancel.Cancel();
    try { await AudioTools.ExportMergedAsync(video, sentinel, ranges, false, "128k", null, cancellation: cancel.Token); throw new Exception("Canceled export unexpectedly succeeded."); }
    catch (OperationCanceledException) { }
    if (await File.ReadAllTextAsync(sentinel) != "original file") throw new Exception("Canceled export damaged the existing output.");
}
using (var cancel = new CancellationTokenSource())
{
    var pending = AudioTools.ExportMergedAsync(video, sentinel, ranges, false, "128k", null, cancellation: cancel.Token);
    cancel.Cancel();
    try { await pending; throw new Exception("Running export did not cancel."); }
    catch (OperationCanceledException) { }
    if (await File.ReadAllTextAsync(sentinel) != "original file" || Directory.EnumerateFiles(directory, ".mediascissors-*.mp3").Any())
        throw new Exception("Canceling a running export did not preserve and clean up files.");
}
try { await AudioTools.ExportMergedAsync(video, mergedVideo, ranges, true, "128k", null, overwrite: false); throw new Exception("Existing output was replaced."); }
catch (IOException) { }
Console.WriteLine("Append, speed and pitch, time-lapse sampling/FPS, separate and merged exports, cancellation, and overwrite protection passed.");

sealed class InlineProgress<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }
