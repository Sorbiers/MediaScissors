using System.Text.Json;
using AudioCutter;

var settings = new AppSettings { AddBitrate = true, AddLanguage = true };
if (!settings.AddTags) throw new Exception("Tags must be enabled by default.");
if (FilenameFormatter.FromTitle("Їжак, є ґанок", true, true) != "yizhak_ye_ganok" || FilenameFormatter.FromTitle("Ça va?", false, false) != "Ça va" || FilenameFormatter.FromTitle("你好，世界", true, true) != "你好_世界") throw new Exception("Title filename sanitization failed.");
if (FilenameFormatter.Format("001_Привет", 1, "uk", "192k", settings) != "001_Привет_uk_192k.mp3") throw new Exception("Basic filename options failed.");
settings.UseMask = true;
if (FilenameFormatter.Format("001_Привет", 1, "uk", "192k", settings) != "001_Привет_uk_192k.mp3") throw new Exception("Filename mask failed.");
if (FilenameFormatter.Format("001_Привет", 1, null, "192k", settings) != "001_Привет_192k.mp3") throw new Exception("Empty language in mask failed.");
settings.UseMask = false;
settings.AddBitrate = false;
settings.AddLanguage = false;
settings.UseUnderscores = false;
if (FilenameFormatter.Format("001_hello_world.mp3", 1, null, "192k", settings) != "001 hello world.mp3") throw new Exception("Space-separated names failed.");
if (FilenameFormatter.Format("CON", 1, null, "192k", settings) != "_CON.mp3") throw new Exception("Reserved filename was not sanitized.");
if (!SettingsStore.TryParsePause("auto", out var auto) || auto is not null || !SettingsStore.TryParsePause("0.3", out var pause) || pause != .3 || SettingsStore.TryParsePause("0", out _)) throw new Exception("Pause validation failed.");
var temp = Path.GetTempFileName();
try
{
    settings.SaveMode = "Folder"; settings.SaveFolder = "example"; settings.DefaultPause = "0.3";
    SettingsStore.Save(settings, temp);
    var loaded = SettingsStore.Load(temp);
    if (loaded.SaveMode != "Folder" || loaded.SaveFolder != "example" || loaded.DefaultPause != "0.3" || loaded.UseUnderscores) throw new Exception("Settings round trip failed.");
    var newPath = Path.Combine(Path.GetTempPath(), "mediascissors-settings-" + Guid.NewGuid().ToString("N") + ".json");
    try
    {
        if (SettingsStore.LoadWithLegacy(newPath, temp).DefaultPause != "0.3") throw new Exception("Legacy settings were not loaded.");
        SettingsStore.Save(new AppSettings { DefaultPause = "0.7" }, newPath);
        if (SettingsStore.LoadWithLegacy(newPath, temp).DefaultPause != "0.7" || SettingsStore.Load(temp).DefaultPause != "0.3")
            throw new Exception("New settings did not take precedence or legacy settings were modified.");
    }
    finally { File.Delete(newPath); }
}
finally { File.Delete(temp); }
if (LanguageCatalog.All.Count != 99 || LanguageCatalog.All.Select(x => x.Code).Distinct().Count() != 99 || !new[] { "es", "de", "uk" }.All(code => LanguageCatalog.All.Any(x => x.Code == code))) throw new Exception("Language catalog failed.");
var graph = JsonSerializer.Serialize(new Dictionary<string, object> { ["1"] = new { class_type = "TextEncode", inputs = new { text = "example prompt" } }, ["2"] = new { class_type = "UNETLoader", inputs = new { unet_name = "example.safetensors" } } });
var probe = JsonSerializer.Serialize(new { format = new { tags = new { prompt = graph } } });
var metadata = ComfyMetadataParser.Parse(probe);
if (metadata?.Prompt != "example prompt" || !metadata.Models.Contains("example.safetensors") || ComfyMetadataParser.Parse("{}") is not null) throw new Exception("ComfyUI metadata parser failed.");
if (args.Length > 0)
{
    var actual = await AudioTools.GetComfyMetadataAsync(args[0]);
    if (actual is null || string.IsNullOrWhiteSpace(actual.Prompt) || actual.Models.Count == 0) throw new Exception("ComfyUI metadata was not found in the test video.");
    Console.WriteLine($"ComfyUI video: {actual.Models.Count} model entries and a prompt were found.");
}
Console.WriteLine("Settings, filename options, supported languages, pause validation, and metadata passed.");
