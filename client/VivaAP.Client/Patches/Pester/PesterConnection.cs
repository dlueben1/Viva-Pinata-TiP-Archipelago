using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.Models;
using Archipelago.MultiClient.Net.Packets;
using Newtonsoft.Json.Linq;

namespace VivaAP.Client.Patches.Pester;

// Subscribed before login, just like NativeNotifications.Connection. The library's
// packet handlers publish AllItemsReceived before this observer. No guest access here.
internal sealed class PesterConnection : IDisposable
{
    private readonly object gate = new();
    private readonly ArchipelagoSession session;
    private IReadOnlyList<ItemInfo>? history;
    private long lease;
    private bool disposed;

    internal PesterConnection(ArchipelagoSession session)
    {
        this.session = session;
        session.Socket.PacketReceived += OnPacket;
    }

    private void OnPacket(ArchipelagoPacketBase packet)
    {
        if (packet is not ReceivedItemsPacket receipts) return;
        lock (gate)
        {
            if (disposed) return;
            var snapshot = session.Items.AllItemsReceived;
            if (snapshot.Count != receipts.Index + receipts.Items.Length ||
                (history == null && receipts.Index != 0))
                return;
            history = snapshot;
            if (lease != 0) PesterPolicy.Current.Observe(lease, snapshot.Select(item => item.ItemId));
        }
    }

    internal void Activate(PesterSlot slot, IReadOnlyDictionary<string, object>? slotData)
    {
        lock (gate)
        {
            if (disposed) throw new ObjectDisposedException(nameof(PesterConnection));
            // JSON.NET normally materializes scalar slot options as Int64; also accept
            // its integer token representation without accepting strings, floats or null.
            ProfessorPesterOption? serverOption = null;
            try
            {
                if (slotData != null && slotData.TryGetValue("professor_pester", out var raw) && raw is JValue value)
                {
                    if (value.Type != JTokenType.Integer) throw new InvalidDataException("Invalid professor_pester JSON value.");
                    var normalized = new Dictionary<string, object>(slotData) { ["professor_pester"] = (long)value };
                    slotData = normalized;
                }
                serverOption = PesterPolicy.ReadOption(slotData);
            }
            catch (Exception ex) when (ex is InvalidDataException or OverflowException or ArgumentException)
            { PesterPolicy.Log($"Server option validation failed; keeping patch policy: {ex.Message}"); }
            // Missing/partial history cannot revoke cached ownership. An index-zero
            // baseline or later valid indexed update supplies positive ownership.
            lease = PesterPolicy.Current.Bind(slot, serverOption,
                history?.Select(item => item.ItemId) ?? Enumerable.Empty<long>());
        }
    }

    public void Dispose()
    {
        lock (gate) disposed = true;
        session.Socket.PacketReceived -= OnPacket;
        // Keep local configuration and durable ownership during disconnection.
    }
}
