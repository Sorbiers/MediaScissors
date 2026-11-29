using AudioCutter;

if (args.Length is < 2 or > 3) throw new ArgumentException("Pass a source, an output path, and optionally a package directory.");
if (!AudioTools.IsFfmpegAvailable(out var error)) throw new Exception(error);
var duration = await AudioTools.GetDurationAsync(args[0]);
var bitrate = await AudioTools.GetAudioBitrateAsync(args[0]);
var sampleRate = await AudioTools.GetAudioSampleRateAsync(args[0]);
var peaks = await AudioTools.ReadPeaksAsync(args[0]);
var clips = await AudioTools.FindPauseSplitsAsync(args[0], duration);
if (duration <= 0 || peaks.Length == 0 || peaks.Max() <= 0 || clips.Count == 0) throw new Exception("Audio analysis failed.");
if (bitrate is null) throw new Exception("The test file has no reported audio bitrate.");
var targetBitrate = AudioTools.NearestMp3Bitrate(bitrate.Value);
if (AudioTools.NearestMp3Bitrate(134796) != 128 || AudioTools.NearestMp3Bitrate(192000) != 192 || AudioTools.NearestMp3Bitrate(16000) != 16 || AudioTools.NearestMp3Bitrate(900000) != 320)
    throw new Exception("Unexpected source bitrate mapping.");
await AudioTools.ExportMp3Async(args[0], args[1], clips[0].Start, clips[0].End, $"{targetBitrate}k", AudioTools.Mp3SampleRateOverride(targetBitrate, sampleRate));
var exportedDuration = await AudioTools.GetDurationAsync(args[1]);
var exportedBitrate = await AudioTools.GetAudioBitrateAsync(args[1]);
if (Math.Abs(exportedDuration - (clips[0].End - clips[0].Start)) > .15) throw new Exception("Unexpected output duration.");
if (exportedBitrate != targetBitrate * 1000) throw new Exception($"Expected {targetBitrate} kbps, got {exportedBitrate} bps.");
Console.WriteLine($"Source duration: {duration:F3}s; waveform peaks: {peaks.Length}; auto clips: {clips.Count}; first clip: {clips[0].Start:F3}–{clips[0].End:F3}s; exported: {exportedDuration:F3}s.");
Console.WriteLine($"Audio bitrate: {bitrate} bps; MP3 export: {exportedBitrate} bps.");
foreach (var lowRate in new[] { 16, 144 })
{
    var target = Path.Combine(Path.GetDirectoryName(args[1])!, $"test-{lowRate}k.mp3");
    await AudioTools.ExportMp3Async(args[0], target, clips[0].Start, clips[0].End, $"{lowRate}k", AudioTools.Mp3SampleRateOverride(lowRate, sampleRate));
    var actual = await AudioTools.GetAudioBitrateAsync(target);
    if (actual != lowRate * 1000) throw new Exception($"Expected {lowRate} kbps, got {actual} bps.");
    Console.WriteLine($"Verified {lowRate} kbps export.");
}
var voice = await VoiceRecognition.RecognizeAsync(args[0], "en", clips.Take(3).Select(c => new VoiceRecognition.Range(c.Start, c.End)).ToArray(), packageDirectory: args.Length == 3 ? args[2] : null);
if (voice.Results.Length != 3 || voice.Results.All(r => string.IsNullOrEmpty(r.Name))) throw new Exception("Speech recognition returned no names.");
if (voice.Device is not ("cpu" or "cuda")) throw new Exception("Recognition device was not reported.");
Console.WriteLine($"Recognition device: {voice.Device}; {voice.Notice}");
foreach (var item in voice.Results) Console.WriteLine($"{item.Text} => {item.Name}");
var original = await VoiceRecognition.RecognizeAsync(args[0], "en", clips.Take(1).Select(c => new VoiceRecognition.Range(c.Start, c.End)).ToArray(), false, packageDirectory: args.Length == 3 ? args[2] : null);
if (original.Results.Length != 1 || string.IsNullOrEmpty(original.Results[0].Name)) throw new Exception("Recognition without transliteration returned no name.");
if (original.Results[0].Text.Any(char.IsUpper) && !original.Results[0].Name.Any(char.IsUpper)) throw new Exception("Original case was not preserved.");
Console.WriteLine($"Original alphabet: {original.Results[0].Text} => {original.Results[0].Name}");
