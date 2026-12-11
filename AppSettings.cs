using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text;
using System.Text.RegularExpressions;

namespace AudioCutter;

public sealed class AppSettings
{
    public bool KeepNumber { get; set; } = true;
    public bool AddBitrate { get; set; }
    public bool AddLanguage { get; set; }
    public bool UseUnderscores { get; set; } = true;
    public bool Transliterate { get; set; } = true;
    public bool AddTags { get; set; } = true;
    public bool AddCoverArt { get; set; }
    public string RecognitionDevice { get; set; } = "auto";
    public string SubtitleTranslationModel { get; set; } = "";
    public string DefaultArtist { get; set; } = "";
    public string DefaultAlbum { get; set; } = "";
    public bool UseMask { get; set; }
    public string FilenameMask { get; set; } = "###_*%name%_%lang%_*%bitrate%";
    public string SaveMode { get; set; } = "Ask";
    public string SaveFolder { get; set; } = "";
    public string DefaultPause { get; set; } = "auto";

    public AppSettings Copy() => (AppSettings)MemberwiseClone();
}

public static class SettingsStore
{
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MediaScissors", "settings.json");
    public static string LegacyPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AudioCutter", "settings.json");

    public static AppSettings Load(string? path = null) => path is null ? LoadWithLegacy(DefaultPath, LegacyPath) : Read(path);

    internal static AppSettings LoadWithLegacy(string path, string legacyPath) => Read(File.Exists(path) ? path : legacyPath);

    private static AppSettings Read(string path)
    {
        try
        {
            var text = File.ReadAllText(path);
            return JsonSerializer.Deserialize<AppSettings>(text) ?? new AppSettings();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new AppSettings(); }
    }

    public static void Save(AppSettings settings, string? path = null)
    {
        path ??= DefaultPath;
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".settings-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public static bool TryParsePause(string text, out double? value)
    {
        text = text.Trim();
        value = null;
        if (text.Length == 0 || text.Equals("auto", StringComparison.OrdinalIgnoreCase)) return true;
        if ((!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var parsed) &&
             !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)) ||
            !double.IsFinite(parsed) || parsed < .001 || parsed > 86400) return false;
        value = parsed;
        return true;
    }
}

public static class FilenameFormatter
{
    public static string FromTitle(string title, bool transliterate, bool underscores)
    {
        var map = new Dictionary<char, string>();
        const string letters = "абвгдеёжзийклмнопрстуфхцчшщъыьэюяіїєґ";
        string[] values = ["a", "b", "v", "g", "d", "e", "yo", "zh", "z", "i", "y", "k", "l", "m", "n", "o", "p", "r", "s", "t", "u", "f", "kh", "ts", "ch", "sh", "shch", "", "y", "", "e", "yu", "ya", "i", "yi", "ye", "g"];
        for (int i = 0; i < letters.Length; i++) map[letters[i]] = values[i];
        var input = transliterate ? title.ToLowerInvariant() : title;
        if (transliterate) input = string.Concat(input.Select(c => map.TryGetValue(c, out var replacement) ? replacement : c.ToString())).Replace("œ", "oe").Replace("æ", "ae").Normalize(NormalizationForm.FormKD);
        else input = input.Normalize(NormalizationForm.FormC);
        var output = new StringBuilder();
        var pendingSeparator = false;
        foreach (var character in input)
        {
            var category = char.GetUnicodeCategory(character);
            if (char.IsLetterOrDigit(character) || (!transliterate && category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark))
            {
                if (pendingSeparator && output.Length > 0) output.Append(underscores ? '_' : ' ');
                output.Append(character);
                pendingSeparator = false;
            }
            else if (category is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)) pendingSeparator = true;
            if (output.Length >= 90) break;
        }
        return output.ToString().TrimEnd('_', ' ');
    }

    public static string Format(string name, int number, string? language, string bitrate, AppSettings options)
    {
        if (name.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        var separator = options.UseUnderscores ? "_" : " ";
        if (!options.UseUnderscores) name = name.Replace('_', ' ');
        if (options.UseMask)
        {
            var prefix = Regex.Match(name, @"^(\d+)[_\s-]+(.+)$");
            if (prefix.Success && int.TryParse(prefix.Groups[1].Value, out var n) && n == number) name = prefix.Groups[2].Value;
            var mask = Regex.Replace(options.FilenameMask ?? "", @"\*(?=%(?:name|lang|bitrate)%)", "", RegexOptions.IgnoreCase);
            mask = Regex.Replace(mask, @"#{1,20}", match => number.ToString(new string('0', match.Length), CultureInfo.InvariantCulture));
            mask = Regex.Replace(mask, "%name%", _ => name, RegexOptions.IgnoreCase);
            mask = Regex.Replace(mask, "%lang%", _ => language ?? "", RegexOptions.IgnoreCase);
            mask = Regex.Replace(mask, "%bitrate%", _ => bitrate, RegexOptions.IgnoreCase);
            name = Regex.Replace(mask, @"_{2,}", "_").Trim('_', ' ', '.', '-');
        }
        else
        {
            if (options.AddLanguage && !string.IsNullOrWhiteSpace(language)) name += separator + language;
            if (options.AddBitrate) name += separator + bitrate;
        }
        var invalid = Path.GetInvalidFileNameChars();
        name = string.Concat(name.Select(c => invalid.Contains(c) ? '_' : c)).Trim().TrimEnd('.', ' ');
        if (string.IsNullOrWhiteSpace(name)) name = "audio_fragment";
        var device = name.Split('.')[0];
        if (device.Equals("CON", StringComparison.OrdinalIgnoreCase) || device.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            device.Equals("AUX", StringComparison.OrdinalIgnoreCase) || device.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
            (device.Length == 4 && (device.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || device.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && device[3] is >= '1' and <= '9'))
            name = "_" + name;
        return name + ".mp3";
    }
}
