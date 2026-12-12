using System.Text.Json;
using Newtonsoft.Json.Linq;
using VivaAP.Client.Patches.Pester;
using VivaAP.Client.Utils;

namespace VivaAP.Client.Patches.Tutorial;

// Null is the legacy wire contract. No native tutorial changes or implied starts.
internal sealed class TutorialPolicy
{
    internal static readonly TutorialPolicy Legacy = new(null, []);
    internal bool? Enabled { get; }
    private readonly int[] starts;
    internal ReadOnlySpan<int> Starts => starts;

    private TutorialPolicy(bool? enabled, int[] items) => (Enabled, starts) = (enabled, items);

    internal static TutorialPolicy Parse(IReadOnlyDictionary<string, JsonElement> fields)
    {
        bool hasItems = fields.TryGetValue("tutorial_start_items", out var items);
        if (!fields.TryGetValue("tutorial", out var mode) && !hasItems) return Legacy;
        if (mode.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            items.ValueKind != JsonValueKind.Array || items.GetArrayLength() > 3)
            throw new InvalidDataException("Incomplete tutorial policy or invalid tutorial flag.");
        var result = new List<int>();
        foreach (var id in items.EnumerateArray())
        {
            if (id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out int code) ||
                code is not (103 or 412 or 430) || (result.Count != 0 && code <= result[^1]))
                throw new InvalidDataException("Invalid tutorial starting item IDs.");
            result.Add(code);
        }
        if (mode.GetBoolean() && result.Count != 3)
            throw new InvalidDataException("Enabled tutorial requires all three starting items.");
        return new(mode.GetBoolean(), result.ToArray());
    }

    internal bool Owns(long id) => id is 103 or 412 or 430 && starts.Contains((int)id);
    internal bool OwnsSeed(uint tag) => tag switch { 441 => Owns(412), 444 => Owns(430), _ => false };

    internal void PublishStarts(Action<uint, bool> publish)
    {
        foreach (int id in starts)
        {
            uint tag = id switch
            {
                103 => GameUtility.BlueprintLookupTable["Bispotti"].HouseblockTag,
                412 => GameUtility.ShopSeedLookupTable["Daisy Seeds"].NativeTag,
                430 => GameUtility.ShopSeedLookupTable["Poppy Seeds"].NativeTag,
                _ => throw new InvalidDataException("Unknown starting entitlement.")
            };
            if ((id, tag) is not ((103, 1514) or (412, 441) or (430, 444)))
                throw new InvalidDataException($"Starting entitlement {id} resolved to unexpected tag {tag}.");
            publish(tag, true);
            LogUtility.Info($"[Tutorial] Published starting item {id}, native tag {tag}.");
        }
    }

    internal void CheckServer(IReadOnlyDictionary<string, object>? slotData)
    {
        var fields = new Dictionary<string, JsonElement>();
        foreach (string key in new[] { "tutorial", "tutorial_start_items" })
            if (slotData != null && slotData.TryGetValue(key, out var raw))
                fields[key] = raw is JToken token
                    ? JsonSerializer.Deserialize<JsonElement>(token.ToString(Newtonsoft.Json.Formatting.None))
                    : JsonSerializer.SerializeToElement(raw);
        CheckMatch(Parse(fields));
    }

    internal void CheckMatch(TutorialPolicy other)
    {
        if (Enabled != other.Enabled || !Starts.SequenceEqual(other.Starts))
            throw new InvalidDataException("Tutorial policy or starts differ from the local patch. Use the original session.");
    }
}

// The launcher writes this identity only in an empty per-player root. Keep its
// exclusive writer lease until shutdown. Never acquire authority from game flags.
internal sealed class TutorialProfile : IDisposable
{
    private readonly FileStream lease;
    private FileStream? ready;
    private readonly string attempt;
    private int reserved;
    internal bool CanInitialize => Volatile.Read(ref reserved) == 0;

    private TutorialProfile(FileStream lease, string root)
    {
        this.lease = lease;
        attempt = Path.Combine(root, ".vivaap-cursor-attempt");
        reserved = File.Exists(attempt) ? 1 : 0;
    }

    internal static TutorialProfile? Open(string? root, PesterLaunch launch, TutorialPolicy policy, bool required)
    {
        string marker = Path.Combine(root ?? "", ".vivaap-tutorial.json");
        if (policy.Enabled == null && !required && !File.Exists(marker)) return null;
        if (!required || policy.Enabled == null || launch.ExpectedSlot == null ||
            string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root) ||
            (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0 ||
            (File.GetAttributes(marker) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Missing or incompatible managed tutorial profile binding.");
        var lease = new FileStream(marker, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        try
        {
            using var doc = JsonDocument.Parse(lease);
            var fields = doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
            if (fields.Count != 6 || fields["version"].GetInt32() != 1 ||
                fields["seed"].GetString() != launch.Seed || fields["slot"].GetString() != launch.SlotName ||
                fields["player"].GetInt32() != launch.ExpectedSlot)
                throw new InvalidDataException("Profile does not belong to this AP player.");
            policy.CheckMatch(TutorialPolicy.Parse(fields));
            return new(lease, root);
        }
        catch { lease.Dispose(); throw; }
    }

    // Reserve before guest execution. Even ambiguous failures must survive a restart.
    internal void Reserve()
    {
        if (Interlocked.Exchange(ref reserved, 1) != 0)
            throw new InvalidOperationException("Tutorial initialization already attempted.");
        using var file = new FileStream(attempt, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.WriteByte(1);
        file.Flush(true);
    }

    // This process-specific acknowledgment exists only while the client owns the
    // profile. The launcher can distinguish a disabled mod from an offline login.
    internal void SignalReady(string? launchId)
    {
        if (!Guid.TryParseExact(launchId, "N", out _))
            throw new InvalidDataException("Missing launcher startup identity.");
        string path = Path.Combine(Path.GetDirectoryName(lease.Name)!, ".vivaap-ready-" + launchId);
        ready = new FileStream(path, FileMode.CreateNew, FileAccess.Write,
            FileShare.Read | FileShare.Delete, 1, FileOptions.DeleteOnClose);
    }

    public void Dispose()
    {
        try { ready?.Dispose(); }
        finally { lease.Dispose(); }
    }
}

internal sealed class TutorialDiagnostics
{
    private int count;
    internal void Report(string message)
    {
        if (Interlocked.Increment(ref count) > 12) return;
        try
        {
            ThreadPool.UnsafeQueueUserWorkItem(static text =>
            {
                try { LogUtility.Warn($"[Tutorial] {text}"); } catch { }
            }, message, preferLocal: false);
        }
        catch { /* A logging failure cannot change a native outcome. */ }
    }
}
