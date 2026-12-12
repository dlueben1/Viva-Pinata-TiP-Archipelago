using System.Text.Json;
using Newtonsoft.Json.Linq;
using VivaAP.Client.Utils;

namespace VivaAP.Client.Patches.StartingPinata;

// Only validated, resolved choices reach the guest callbacks. Native is the
// missing-field policy for old patches. None is an explicit empty pen.
internal sealed record StarterConfiguration
{
    private static readonly Dictionary<string, uint> Tags = new(StringComparer.Ordinal)
    {
        ["raisant"] = 3, ["pretztail"] = 43, ["lickatoad"] = 44,
        ["syrupent"] = 54, ["fudgehog"] = 58, ["bunnycomb"] = 96
    };

    internal static readonly StarterConfiguration Native = new("native", null);
    internal static readonly StarterConfiguration None = new("none", null);
    internal string Species { get; }
    internal uint? Tag { get; }
    private StarterConfiguration(string species, uint? tag) => (Species, Tag) = (species, tag);

    internal static bool IsStarter(ulong tag) => tag <= uint.MaxValue && Tags.ContainsValue((uint)tag);

    internal static StarterConfiguration Parse(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != 2 ||
            !value.TryGetProperty("species", out var name) || name.ValueKind != JsonValueKind.String ||
            !value.TryGetProperty("tag", out var tag))
            throw new InvalidDataException("starting_pinata requires a species and a tag.");
        string species = name.GetString()!;
        if (species == "none" && tag.ValueKind == JsonValueKind.Null) return None;
        if (!Tags.TryGetValue(species, out uint expected) || tag.ValueKind != JsonValueKind.Number ||
            !tag.TryGetUInt32(out uint actual) || actual != expected)
            throw new InvalidDataException("Unsupported starting_pinata species or incorrect retail tag.");
        return new(species, expected);
    }

    internal static StarterConfiguration ReadLocal(IReadOnlyDictionary<string, JsonElement> fields)
    {
        if (!fields.TryGetValue("starting_pinata", out var value)) return Native;
        try { return Parse(value); }
        catch (InvalidDataException ex)
        {
            Warn($"Invalid local configuration. {ex.Message} Using native random starters.");
            return Native;
        }
    }

    internal void CheckServer(IReadOnlyDictionary<string, object>? slotData)
    {
        try
        {
            var server = Native;
            if (slotData != null && slotData.TryGetValue("starting_pinata", out var raw))
            {
                // MultiClient.Net supplies JObject for nested JSON.
                var value = raw is JToken token
                    ? JsonSerializer.Deserialize<JsonElement>(token.ToString(Newtonsoft.Json.Formatting.None))
                    : JsonSerializer.SerializeToElement(raw);
                server = Parse(value);
            }
            if (server != this)
                Warn($"CONFIGURATION MISMATCH for starting_pinata. Keeping patch={Species}, server={server.Species}.");
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or NotSupportedException)
        {
            Warn($"Invalid server starting_pinata. Keeping patch={Species}. {ex.Message}");
        }
    }

    internal static void Warn(string message)
    {
        try { LogUtility.Warn($"[StartingPinata] {message}"); }
        catch { /* Diagnostics must never change the outcome. */ }
    }
}
