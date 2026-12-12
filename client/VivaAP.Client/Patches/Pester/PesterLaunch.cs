using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VivaAP.Client.Patches.StartingPinata;
using VivaAP.Client.Patches.Tutorial;

namespace VivaAP.Client.Patches.Pester;

// Immutable options originate in session.json in the selected .aptip. The launcher
// forwards the extensible object through the existing launch environment mechanism.
internal sealed record PesterLaunch(string Server, string Seed, string SlotName, int? ExpectedSlot,
    ProfessorPesterOption Option, string ConfigurationHash)
{
    internal static PesterLaunch Read(string server, string seed, string slotName, int? expectedSlot, string? json) =>
        Read(server, seed, slotName, expectedSlot, json, out _);

    // Keep the serialized Pester entitlement binding unchanged. Its existing
    // fingerprint covers the complete configuration, including the starter.
    internal static PesterLaunch Read(string server, string seed, string slotName, int? expectedSlot, string? json,
        out StarterConfiguration starter) =>
        Read(server, seed, slotName, expectedSlot, json, out starter, out _);

    internal static PesterLaunch Read(string server, string seed, string slotName, int? expectedSlot, string? json,
        out StarterConfiguration starter, out TutorialPolicy tutorial)
    {
        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Patch configuration must be an object.");
        var properties = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
            if (!properties.TryAdd(property.Name, property.Value.Clone()))
                throw new InvalidDataException($"Duplicate patch configuration key: {property.Name}.");
        var option = ProfessorPesterOption.Disable;
        if (properties.TryGetValue("professor_pester", out var field))
        {
            if (field.ValueKind != JsonValueKind.Number || !field.TryGetInt32(out int value) || value is < 0 or > 2)
                throw new InvalidDataException("Patch professor_pester must be integer 0, 1 or 2.");
            option = (ProfessorPesterOption)value;
        }
        properties["professor_pester"] = JsonSerializer.SerializeToElement((int)option);
        if (string.IsNullOrWhiteSpace(server) || string.IsNullOrWhiteSpace(seed) || string.IsNullOrWhiteSpace(slotName) || expectedSlot is <= 0)
            throw new InvalidDataException("Invalid local AP session identity.");
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(properties)));
        starter = StarterConfiguration.ReadLocal(properties);
        tutorial = TutorialPolicy.Parse(properties);
        return new(server, seed, slotName, expectedSlot, option, fingerprint);
    }

    // Keep the same captured endpoint identity used by the connection lifetime.
    internal static string Endpoint(string host, int port) => $"{host.Trim()}:{port}";
    internal string Key => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        JsonSerializer.Serialize(new { Server, Seed, SlotName, ExpectedSlot, ConfigurationHash }))));
    internal bool Accepts(PesterSlot slot) => slot.Server == Server && slot.Seed == Seed && slot.Team >= 0 &&
        slot.Slot > 0 && (ExpectedSlot == null || ExpectedSlot == slot.Slot);
}
