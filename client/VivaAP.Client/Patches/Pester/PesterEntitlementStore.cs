using System.Security.Cryptography;
using System.Text.Json;

namespace VivaAP.Client.Patches.Pester;

internal sealed record PesterEntitlement(PesterSlot Identity, bool Owned);
internal interface IPesterEntitlementStore
{
    PesterEntitlement? Load(PesterLaunch launch);
    void Save(PesterLaunch launch, PesterEntitlement entitlement);
}

// Extends the launcher's seed/slot user-data directory. Full validated network
// identity is stored inside the record, rather than assuming team zero offline.
internal sealed class PesterEntitlementStore(string userDataRoot) : IPesterEntitlementStore
{
    private sealed record Payload(int Version, PesterLaunch Binding, PesterEntitlement Entitlement);
    private sealed record Envelope(Payload Payload, string Checksum);
    private readonly string directory = Path.Combine(Path.GetFullPath(userDataRoot), "vivaap", "entitlements");
    private string Filename(PesterLaunch launch) => Path.Combine(directory, launch.Key + ".json");

    public PesterEntitlement? Load(PesterLaunch launch)
    {
        string path = Filename(launch);
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 65536) throw new InvalidDataException("Oversized Pester entitlement cache.");
        var record = JsonSerializer.Deserialize<Envelope>(File.ReadAllBytes(path)) ??
            throw new InvalidDataException("Empty Pester entitlement cache.");
        if (record.Payload == null || record.Payload.Version != 1 || record.Payload.Binding != launch ||
            record.Payload.Entitlement == null || !launch.Accepts(record.Payload.Entitlement.Identity) ||
            record.Checksum != Digest(record.Payload))
            throw new InvalidDataException("Pester entitlement cache identity/checksum mismatch.");
        return record.Payload.Entitlement;
    }

    public void Save(PesterLaunch launch, PesterEntitlement entitlement)
    {
        if (!launch.Accepts(entitlement.Identity)) throw new InvalidDataException("Refusing an unrelated Pester entitlement.");
        Directory.CreateDirectory(directory);
        string path = Filename(launch);
        // Serialize cooperating processes; a same-slot writer must never revoke a
        // previously persisted positive entitlement with a shorter receipt replay.
        using var writerLease = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            var previous = Load(launch);
            if (previous?.Identity == entitlement.Identity && previous.Owned)
                entitlement = entitlement with { Owned = true };
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            PesterPolicy.Log($"Replacing invalid local entitlement cache after validated AP reconciliation: {ex.Message}");
        }
        var payload = new Payload(1, launch, entitlement);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new Envelope(payload, Digest(payload)));
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true); // Same-directory atomic replacement.
        }
        finally
        {
            try { File.Delete(temporary); } catch { /* An orphan temp file is never loaded. */ }
        }
    }
    private static string Digest(Payload payload) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(payload)));
}
