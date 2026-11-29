using AudioCutter;

if (args.Length != 1) throw new ArgumentException("Provide an audio or video file.");
var folder = Path.Combine(Path.GetTempPath(), "audio-cutter-batch-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
var existing = Path.Combine(folder, "same.mp3");
var created = new List<string> { existing };
try
{
    await File.WriteAllTextAsync(existing, "existing file sentinel");
    var items = new[]
    {
        new BatchExport.Item("same.mp3", 0, 1),
        new BatchExport.Item("same.mp3", 1, 2),
        new BatchExport.Item("different.mp3", 2, 3),
    };
    var outputs = await BatchExport.SaveAsync(args[0], folder, items, "128k", null);
    created.AddRange(outputs);
    if (outputs.Count != 3 || Path.GetFileName(outputs[0]) != "same_002.mp3" || Path.GetFileName(outputs[1]) != "same_003.mp3")
        throw new Exception("Batch names did not avoid collisions.");
    if (await File.ReadAllTextAsync(existing) != "existing file sentinel") throw new Exception("Existing file was changed.");
    foreach (var output in outputs)
    {
        var duration = await AudioTools.GetDurationAsync(output);
        if (Math.Abs(duration - 1) > .15) throw new Exception("Unexpected output duration.");
    }
    try
    {
        await AudioTools.ExportMp3Async(args[0], existing, 0, 1, "128k", overwrite: false);
        throw new Exception("Export unexpectedly replaced an existing file.");
    }
    catch (IOException) { }
    if (await File.ReadAllTextAsync(existing) != "existing file sentinel") throw new Exception("No-overwrite export changed the existing file.");
    var firstRaceOutput = Path.Combine(folder, "race_first.mp3");
    var raceTarget = Path.Combine(folder, "race_target.mp3");
    created.Add(firstRaceOutput);
    created.Add(raceTarget);
    try
    {
        await BatchExport.SaveAsync(args[0], folder,
            [new BatchExport.Item("race_first.mp3", 0, 1), new BatchExport.Item("race_target.mp3", 1, 2)], "128k", null,
            (current, _, _) => { if (current == 2) File.WriteAllText(raceTarget, "race sentinel"); });
        throw new Exception("A newly created destination was not detected.");
    }
    catch (BatchExport.BatchExportException exception)
    {
        if (exception.SavedCount != 1 || exception.Target != raceTarget) throw new Exception("Partial batch failure was reported incorrectly.");
    }
    if (await File.ReadAllTextAsync(raceTarget) != "race sentinel") throw new Exception("Newly created destination was changed.");
    if (Directory.EnumerateFiles(folder, ".audio-cutter-*.mp3").Any()) throw new Exception("A temporary export file was left behind.");
    Console.WriteLine("Saved three clips, avoided duplicate names, preserved existing file, and rejected overwrite.");
    Console.WriteLine("A newly created destination stopped the batch after one successful file and was preserved.");
}
finally
{
    foreach (var file in created) if (File.Exists(file)) File.Delete(file);
    if (Directory.Exists(folder)) Directory.Delete(folder);
}
