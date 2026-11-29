using System.Text.Json;

namespace AudioCutter;

public sealed record ComfyMetadata(string Prompt, IReadOnlyList<string> Models);

public static class ComfyMetadataParser
{
    private static readonly HashSet<string> PromptKeys = new(StringComparer.OrdinalIgnoreCase) { "prompt", "text", "positive_prompt", "negative_prompt", "text_positive", "text_negative" };
    private static readonly HashSet<string> ModelKeys = new(StringComparer.OrdinalIgnoreCase) { "unet_name", "ckpt_name", "model_name", "clip_name", "vae_name", "lora_name" };

    public static ComfyMetadata? Parse(string probeJson)
    {
        try
        {
            using var probe = JsonDocument.Parse(probeJson);
            if (!probe.RootElement.TryGetProperty("format", out var format) || !format.TryGetProperty("tags", out var tags) || !tags.TryGetProperty("prompt", out var promptTag) || promptTag.ValueKind != JsonValueKind.String)
                return null;
            using var graph = JsonDocument.Parse(promptTag.GetString() ?? "");
            if (graph.RootElement.ValueKind != JsonValueKind.Object) return null;
            var prompts = new List<string>();
            var models = new List<string>();
            var nodeCount = 0;
            foreach (var node in graph.RootElement.EnumerateObject())
            {
                if (node.Value.ValueKind != JsonValueKind.Object || !node.Value.TryGetProperty("class_type", out _) || !node.Value.TryGetProperty("inputs", out var inputs) || inputs.ValueKind != JsonValueKind.Object) continue;
                nodeCount++;
                foreach (var input in inputs.EnumerateObject())
                {
                    if (input.Value.ValueKind != JsonValueKind.String) continue;
                    var value = input.Value.GetString()?.Trim();
                    if (string.IsNullOrEmpty(value)) continue;
                    if (PromptKeys.Contains(input.Name) && !prompts.Contains(value)) prompts.Add(value);
                    if (ModelKeys.Contains(input.Name) && !models.Contains(value, StringComparer.OrdinalIgnoreCase)) models.Add(value);
                }
            }
            return nodeCount == 0 || (prompts.Count == 0 && models.Count == 0) ? null : new ComfyMetadata(string.Join("\n\n", prompts), models);
        }
        catch (JsonException) { return null; }
    }
}
