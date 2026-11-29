using AudioCutter;
using System.Diagnostics;
using System.Text.Json;

var directory = Path.Combine(Path.GetTempPath(), "audio-cutter-tags-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(directory);
try
{
    var source = Path.Combine(directory, "source.m4a");
    var untagged = Path.Combine(directory, "untagged.mp3");
    var tagged = Path.Combine(directory, "tagged.mp3");
    async Task<string> Tool(string name, params string[] arguments)
    {
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, name + ".exe")) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await Task.WhenAll(output, error, process.WaitForExitAsync());
        if (process.ExitCode != 0) throw new Exception(await error);
        return await output;
    }
    await Tool("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "sine=frequency=440:duration=2", "-metadata", "title=source-secret", "-metadata", "comment=source-private", "-metadata", "artist=source-artist", "-metadata:s:a:0", "language=qzz", "-c:a", "aac", source);
    await AudioTools.ExportMp3Async(source, untagged, 0, 1, "32k");
    await AudioTools.ExportMp3Async(source, tagged, 0, 1, "64k", tags: new AudioTools.TrackTags("Привіт, світ!", "Artist", "Ukrainian"));
    var batch = await BatchExport.SaveAsync(source, directory, [new("batch.mp3", 0, 1, new("Batch title", "Batch artist", "Spanish"))], "48k", null);
    if (await AudioTools.GetAudioBitrateAsync(untagged) != 32000 || await AudioTools.GetAudioBitrateAsync(tagged) != 64000 || await AudioTools.GetAudioBitrateAsync(batch[0]) != 48000) throw new Exception("Low bitrate export did not use the requested bitrate.");
    foreach (var (file, expectedTitle, expectedArtist, expectedAlbum) in new[] { (untagged, "", "", ""), (tagged, "Привіт, світ!", "Artist", "Ukrainian"), (batch[0], "Batch title", "Batch artist", "Spanish") })
    {
        var json = await Tool("ffprobe", "-v", "error", "-show_entries", "format_tags:stream_tags", "-of", "json", file);
        if (json.Contains("source-secret") || json.Contains("source-private") || json.Contains("source-artist") || json.Contains("qzz")) throw new Exception("Source metadata leaked into output.");
        using var data = JsonDocument.Parse(json);
        var format = data.RootElement.GetProperty("format");
        var tags = format.TryGetProperty("tags", out var value) ? value : default;
        string Tag(string key) => tags.ValueKind == JsonValueKind.Object && tags.TryGetProperty(key, out var item) ? item.GetString() ?? "" : "";
        if (Tag("title") != expectedTitle || Tag("artist") != expectedArtist || Tag("album") != expectedAlbum) throw new Exception("Unexpected output tags: " + json);
    }
    var video = Path.Combine(directory, "video.mp4");
    var cut = Path.Combine(directory, "cut.mp4");
    var art = Path.Combine(directory, "art.mp3");
    await Tool("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=10:duration=4", "-f", "lavfi", "-i", "sine=frequency=400:duration=4", "-c:v", "libx264", "-c:a", "aac", "-shortest", video);
    if (!await AudioTools.HasVideoAsync(video) || await AudioTools.HasVideoAsync(source)) throw new Exception("Video detection failed.");
    var first = await AudioTools.ReadVideoFrameAsync(video, 1);
    var last = await AudioTools.ReadVideoFrameAsync(video, 2.8);
    if (first.Length < 100 || last.Length < 100 || first.SequenceEqual(last)) throw new Exception("Boundary frame extraction failed.");
    await AudioTools.ExportVideoAsync(video, cut, 1, 3);
    if (Math.Abs(await AudioTools.GetDurationAsync(cut) - 2) > .2 || !await AudioTools.HasVideoAsync(cut)) throw new Exception("Video fragment export failed.");
    await AudioTools.ExportMp3Async(video, art, 1, 3, "64k", tags: new("Artwork test", "", ""), coverArt: true);
    var probe = await Tool("ffprobe", "-v", "error", "-show_entries", "stream=codec_type:stream_disposition=attached_pic:format_tags", "-of", "json", art);
    var isVideo = await AudioTools.HasVideoAsync(art);
    var artDuration = await AudioTools.GetDurationAsync(art);
    if (!probe.Contains("\"attached_pic\": 1") || !probe.Contains("Artwork test") || isVideo || Math.Abs(artDuration - 2) > .2) throw new Exception($"MP3 cover art or duration failed (isVideo={isVideo}, duration={artDuration}): " + probe);
    Console.WriteLine("Single, batch, and disabled tags passed; source metadata was removed.");
    Console.WriteLine("Video detection, boundary frames, video cutting, and MP3 cover art passed.");
}
finally { foreach (var file in Directory.EnumerateFiles(directory)) File.Delete(file); Directory.Delete(directory); }
