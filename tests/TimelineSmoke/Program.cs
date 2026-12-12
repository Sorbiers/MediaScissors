using AudioCutter;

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
await AudioTools.AppendSourcesAsync([new(audio, audioDuration, false), new(audio, audioDuration, false)], wav);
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
try { await AudioTools.ExportMergedAsync(video, mergedVideo, ranges, true, "128k", null, overwrite: false); throw new Exception("Existing output was replaced."); }
catch (IOException) { }
Console.WriteLine("Audio and mixed-video append, waveform, merged MP3/video, durations, and overwrite protection passed.");
