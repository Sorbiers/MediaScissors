using System.Diagnostics;
using AudioCutter;

var samplePath = Path.GetTempFileName();
try
{
    var ffmpeg = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
    var source = @"aevalsrc=if(lt(t\,0.8)\,0.5*sin(2*PI*440*t)\,if(lt(t\,0.88)\,0\,if(lt(t\,1.68)\,0.5*sin(2*PI*440*t)\,if(lt(t\,1.98)\,0\,if(lt(t\,2.78)\,0.5*sin(2*PI*440*t)\,if(lt(t\,3.38)\,0\,0.5*sin(2*PI*440*t))))))):s=16000:d=4.18";
    var info = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
    foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", source, "-f", "wav", samplePath }) info.ArgumentList.Add(arg);
    using var process = Process.Start(info) ?? throw new Exception("Could not start FFmpeg.");
    var error = await process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    if (process.ExitCode != 0) throw new Exception(error);
    var duration = await AudioTools.GetDurationAsync(samplePath);
    foreach (var (seconds, expected) in new[] { (0.05, 4), (0.2, 3), (0.5, 2), (0.8, 1) })
    {
        var clips = await AudioTools.FindPauseSplitsAsync(samplePath, duration, seconds);
        if (clips.Count != expected) throw new Exception($"Pause {seconds}: expected {expected} cuts, got {clips.Count}.");
        if (clips.Zip(clips.Skip(1), (a, b) => a.End > b.Start).Any(overlaps => overlaps)) throw new Exception("Cuts overlap.");
        Console.WriteLine($"{seconds} seconds: {clips.Count} cuts");
    }
    var auto = await AudioTools.FindPauseSplitsAsync(samplePath, duration);
    if (auto.Count < 1) throw new Exception("Automatic splitting failed.");
    try { await AudioTools.FindPauseSplitsAsync(samplePath, duration, 0); throw new Exception("Zero pause was accepted."); }
    catch (ArgumentOutOfRangeException) { }
    Console.WriteLine($"Auto: {auto.Count} cuts; invalid pause rejected.");
}
finally { File.Delete(samplePath); }

if (args.Length > 0)
{
    var duration = await AudioTools.GetDurationAsync(args[0]);
    var shortPauses = await AudioTools.FindPauseSplitsAsync(args[0], duration, .2);
    var longPauses = await AudioTools.FindPauseSplitsAsync(args[0], duration, .8);
    if (shortPauses.Count < longPauses.Count) throw new Exception("Shorter pauses unexpectedly produced fewer cuts.");
    Console.WriteLine($"Recording: 0.2 seconds = {shortPauses.Count} cuts; 0.8 seconds = {longPauses.Count} cuts.");
}
