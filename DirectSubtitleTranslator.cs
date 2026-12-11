using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json;

namespace AudioCutter;

// A private, short-lived llama.cpp process; it does not depend on LM Studio.
public sealed class DirectSubtitleTranslator : IAsyncDisposable
{
    private readonly Process _process;
    private readonly HttpClient _client;
    private readonly Task<string> _stdout, _stderr;
    private readonly string _alias;
    private DirectSubtitleTranslator(Process process, HttpClient client, Task<string> stdout, Task<string> stderr, string alias)
    { _process = process; _client = client; _stdout = stdout; _stderr = stderr; _alias = alias; }

    public static async Task<DirectSubtitleTranslator> StartAsync(string model, bool preferGpu, CancellationToken cancellation)
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "llama", "llama-server.exe");
        if (!File.Exists(executable)) throw new InvalidOperationException("The offline translation engine is missing. Use the full portable build, or install llama.cpp in the llama folder beside the application.");
        if (!File.Exists(model) || !Path.GetExtension(model).Equals(".gguf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose an existing GGUF translation model.");
        var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start(); var port = ((IPEndPoint)reservation.LocalEndpoint).Port; reservation.Stop();
        var key = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        var alias = Path.GetFileNameWithoutExtension(model);
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "-m", model, "--alias", alias, "--host", "127.0.0.1", "--port", port.ToString(), "--api-key", key,
            "--no-webui", "--ctx-size", "8192", "--parallel", "1", "--reasoning", "off", "--n-gpu-layers", preferGpu ? "auto" : "0" }) info.ArgumentList.Add(argument);
        var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start the offline translation engine.");
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/v1/"), Timeout = TimeSpan.FromMinutes(15) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        var result = new DirectSubtitleTranslator(process, client, stdout, stderr, alias);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            limit.CancelAfter(TimeSpan.FromMinutes(10));
            while (true)
            {
                limit.Token.ThrowIfCancellationRequested();
                if (process.HasExited)
                {
                    var error = (await stderr).Trim();
                    throw new InvalidOperationException("The offline model could not be loaded. Check available RAM and GPU memory.\n\n" + (error.Length > 1500 ? error[^1500..] : error));
                }
                try
                {
                    using var requestLimit = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
                    requestLimit.CancelAfter(TimeSpan.FromSeconds(2));
                    using var response = await client.GetAsync(new Uri(client.BaseAddress!, "/health"), requestLimit.Token);
                    if (response.IsSuccessStatusCode)
                    {
                        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(requestLimit.Token));
                        if (json.RootElement.TryGetProperty("status", out var status) && status.GetString() == "ok") return result;
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException) { limit.Token.ThrowIfCancellationRequested(); }
                await Task.Delay(500, limit.Token);
            }
        }
        catch { await result.DisposeAsync(); throw; }
    }

    public Task<string[]> TranslateAsync(string source, string target, IReadOnlyList<string> texts, CancellationToken cancellation, IProgress<LocalSubtitleTranslator.TranslationProgress>? progress = null) =>
        new LocalSubtitleTranslator(_client).TranslateAsync(_alias, source, target, texts, cancellation, progress);

    public async ValueTask DisposeAsync()
    {
        try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
        try { await _process.WaitForExitAsync(); await Task.WhenAll(_stdout, _stderr); } catch (InvalidOperationException) { }
        _process.Dispose(); _client.Dispose();
    }
}
