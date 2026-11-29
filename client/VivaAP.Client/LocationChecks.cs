using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.Packets;

namespace VivaAP.Client;

/// <summary>Process-local observations, retained until the server acknowledges them.</summary>
internal static class LocationChecks
{
    private const long RetryUnacknowledgedAfterMs = 15_000;
    private static readonly object Gate = new();
    private static readonly HashSet<long> Pending = new();
    private static readonly HashSet<string> PendingNames = new();
    private static readonly Dictionary<long, long> SentAt = new();
    private static ArchipelagoSession? attachedSession;

    internal static void Queue(long location)
    {
        lock (Gate) Pending.Add(location);
    }

    internal static void Queue(string location)
    {
        lock (Gate) PendingNames.Add(location);
    }

    internal static void Attach(ArchipelagoSession session)
    {
        lock (Gate)
        {
            DetachCore();
            attachedSession = session;
            session.Socket.PacketReceived += OnPacketReceived;
            Pending.ExceptWith(session.Locations.AllLocationsChecked);
        }
    }

    internal static void Detach()
    {
        lock (Gate) DetachCore();
    }

    private static void DetachCore()
    {
        if (attachedSession != null)
            attachedSession.Socket.PacketReceived -= OnPacketReceived;
        attachedSession = null;
        SentAt.Clear();
    }

    private static void OnPacketReceived(ArchipelagoPacketBase packet)
    {
        if (packet is RoomUpdatePacket { CheckedLocations: not null } update)
        {
            lock (Gate)
            {
                if (attachedSession == null)
                    return;
                Pending.ExceptWith(update.CheckedLocations);
                foreach (var id in update.CheckedLocations)
                    SentAt.Remove(id);
            }
        }
    }

    internal static async Task FlushAsync(ArchipelagoSession session, CancellationToken cancel)
    {
        long[] checks;
        long now = Environment.TickCount64;
        lock (Gate)
        {
            if (attachedSession != session)
                return;

            foreach (var name in PendingNames.ToArray())
            {
                long id = session.Locations.GetLocationIdFromName(Mod.GameName, name);
                if (id == -1) continue; // The datapackage may still be arriving.
                Pending.Add(id);
                PendingNames.Remove(name);
            }
            Pending.ExceptWith(session.Locations.AllLocationsChecked);
            Pending.IntersectWith(session.Locations.AllLocations);

            foreach (var id in SentAt.Keys.ToArray())
            {
                if (!Pending.Contains(id) || now - SentAt[id] >= RetryUnacknowledgedAfterMs)
                    SentAt.Remove(id);
            }

            checks = Pending.Where(static id => !SentAt.ContainsKey(id)).ToArray();
        }
        if (checks.Length == 0) return;

        // 6.7.1's CompleteLocationChecksAsync returns an outer Task before its send finishes;
        // the synchronous version can hang on a broken socket. Await the socket API directly.
        await session.Socket.SendPacketAsync(new LocationChecksPacket { Locations = checks })
            .WaitAsync(TimeSpan.FromSeconds(5), cancel);

        long sentTick = Environment.TickCount64;
        lock (Gate)
        {
            if (attachedSession != session)
                return;
            foreach (var id in checks)
            {
                if (Pending.Contains(id))
                    SentAt[id] = sentTick;
            }
        }
    }
}
