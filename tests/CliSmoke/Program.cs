using System.IO;
using System.Reflection;

var command = Assembly.Load("MediaScissors.Cli").GetType("CommandLine")!;
var flags = BindingFlags.Static | BindingFlags.NonPublic;
var run = command.GetMethod("RunAsync", BindingFlags.Static | BindingFlags.Public)!;
async Task<(int Exit, string Output, string Error)> Run(params string[] arguments)
{
    using var stdout = new StringWriter();
    using var stderr = new StringWriter();
    var result = (Task<int>)run.Invoke(null, [arguments, stdout, stderr])!;
    return (await result, stdout.ToString(), stderr.ToString());
}
var help = await Run("--help");
var invalid = await Run("--input", "test.mp4", "--output", "folder", "--pause", "0");
var missing = await Run("--input", "missing.mp4", "--output", "folder");
if (help.Exit != 0 || !help.Output.Contains("--format") || invalid.Exit != 2 || missing.Exit != 1)
    throw new Exception("CLI help or exit codes failed.");
var parse = command.GetMethod("Parse", flags)!;
try { parse.Invoke(null, [new[] { "-i", "in.mp4", "-o", "folder", "--format", "mp4", "--bitrate", "135" }]); }
catch (TargetInvocationException exception) { throw new Exception("MP4 AAC bitrate was incorrectly rejected.", exception.InnerException); }
try
{
    parse.Invoke(null, [new[] { "-i", "in.mp4", "-o", "folder", "--format", "mp3", "--bitrate", "135" }]);
    throw new Exception("Unsupported MP3 bitrate was accepted.");
}
catch (TargetInvocationException exception) when (exception.InnerException is ArgumentException) { }
var safeStem = command.GetMethod("SafeStem", flags)!;
string Name(string text, bool transliterate = false, bool underscores = false) => (string)safeStem.Invoke(null, [text, 1, transliterate, underscores])!;
if (Name("Привіт, світ? Так/ні.") != "Привіт, світ Так ні" ||
    Name("Привіт_світ") != "Привіт світ" || Name("CON") != "Fragment CON" || Name("COM¹.txt") != "Fragment COM¹.txt" ||
    Name("...?") != "Fragment 001" || Name("Привіт світ", underscores: true) != "Привіт_світ" ||
    Name("Привіт світ", transliterate: true) != "privit svit")
    throw new Exception("CLI filename sanitization failed.");
var longTitle = new string('a', 89) + "😀";
var shortened = Name(longTitle);
if (shortened.Length > 90 || char.IsHighSurrogate(shortened[^1])) throw new Exception("Long Unicode filename was truncated incorrectly.");
var folder = Path.Combine(Path.GetTempPath(), "audio-cutter-cli-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
var existing = Path.Combine(folder, "Привіт.mp3");
try
{
    File.WriteAllText(existing, "sentinel");
    var available = command.GetMethod("AvailablePath", flags)!;
    var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    string Next() => (string)available.Invoke(null, [folder, "Привіт", ".mp3", reserved])!;
    if (Path.GetFileName(Next()) != "Привіт (2).mp3" || Path.GetFileName(Next()) != "Привіт (3).mp3" || File.ReadAllText(existing) != "sentinel")
        throw new Exception("CLI filename collision handling failed.");
}
finally { File.Delete(existing); Directory.Delete(folder); }
Console.WriteLine("CLI Unicode names, sanitization, reserved names, and collision handling passed.");
