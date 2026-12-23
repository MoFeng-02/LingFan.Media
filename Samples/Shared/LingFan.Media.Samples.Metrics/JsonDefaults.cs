using System.Text.Encodings.Web;
using System.Text.Json;

namespace LingFan.Media.Samples.Metrics;

/// <summary>
/// Shared JSON options: camelCase property names and unescaped non-ASCII text for readable artifacts.
/// </summary>
public static class JsonDefaults
{
    /// <summary>Indented JSON used for manifest.json, metrics.json and frames/index.json.</summary>
    public static readonly JsonSerializerOptions Indented = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Single-line JSON used for logs/events.jsonl.</summary>
    public static readonly JsonSerializerOptions Compact = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}
