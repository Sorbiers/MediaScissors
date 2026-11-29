using AudioCutter;

if (args.Length != 2) throw new ArgumentException("Provide the package folder and a source audio file.");
Environment.SetEnvironmentVariable("AUDIOCUTTER_PYTHON", @"Z:\nonexistent\python.exe");
Environment.SetEnvironmentVariable("HF_HUB_OFFLINE", "1");
Environment.SetEnvironmentVariable("HF_HOME", Path.Combine(Path.GetTempPath(), "audio-cutter-missing-model-cache"));
var result = await VoiceRecognition.RecognizeAsync(args[1], "en", [new VoiceRecognition.Range(0, 2)], false, args[0]);
if (result.Results.Length != 1 || string.IsNullOrWhiteSpace(result.Results[0].Name))
    throw new Exception("Bundled recognition returned no name.");
Console.WriteLine($"Offline bundled recognition succeeded: {result.Results[0].Text} => {result.Results[0].Name}");
