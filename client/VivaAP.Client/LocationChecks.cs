using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.Packets;

namespace VivaAP.Client;

/// <summary>Process-local observations, retained until the server acknowledges them.</summary>
internal static class LocationChecks
{
    private static readonly object Gate = new();
    private static readonly HashSet<long> Pending = new();
    private static readonly HashSet<string> PendingNames = new();
    private static readonly HashSet<long> Sent = new();

    internal static void Queue(long location)
    {
        lock (Gate) Pending.Add(location);
    }

    internal static void Queue(string location)
    {
        lock (Gate) PendingNames.Add(location);
    }

    internal static void OnLogin(ArchipelagoSession session)
    {
        lock (Gate)
        {
            Sent.Clear();
            Pending.ExceptWith(session.Locations.AllLocationsChecked);
        }
    }

    internal static void OnPacketReceived(ArchipelagoPacketBase packet)
    {
        if (packet is RoomUpdatePacket { CheckedLocations: not null } update)
        {
            lock (Gate) Pending.ExceptWith(update.CheckedLocations);
        }
    }

    internal static async Task FlushAsync(ArchipelagoSession session, CancellationToken cancel)
    {
        long[] checks;
        lock (Gate)
        {
            foreach (var name in PendingNames.ToArray())
            {
                long id = session.Locations.GetLocationIdFromName(Mod.GameName, name);
                if (id == -1) continue; // The datapackage may still be arriving.
                Pending.Add(id);
                PendingNames.Remove(name);
            }
            Pending.ExceptWith(session.Locations.AllLocationsChecked);
            Pending.IntersectWith(session.Locations.AllLocations);
            checks = Pending.Except(Sent).ToArray();
        }
        if (checks.Length == 0) return;

        // 6.7.1's CompleteLocationChecksAsync returns an outer Task before its send finishes;
        // the synchronous version can hang on a broken socket. Await the socket API directly.
        await session.Socket.SendPacketAsync(new LocationChecksPacket { Locations = checks })
            .WaitAsync(TimeSpan.FromSeconds(5), cancel);
        lock (Gate) Sent.UnionWith(checks);
    }
}
