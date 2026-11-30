using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.Models;
using Archipelago.MultiClient.Net.Packets;
using Newtonsoft.Json.Linq;
using VivaAP.Client.Patches;
using VivaAP.Client.Utils;

namespace VivaAP.Client;

internal static class CoinRewards
{
    private const string StorageKey = "vivaap_coins_granted";
    private const long TenCoins = (long)APItemType.Coin;
    private const long FiveHundredCoins = TenCoins + 1;
    private static readonly TimeSpan StorageTimeout = TimeSpan.FromSeconds(5);
    private static readonly object Gate = new();
    private static (string Seed, int Team, int Slot)? scope;
    private static CancellationTokenSource? connection;
    private static long entitled;
    private static long applied;
    private static bool ready;

    internal static void Start(ArchipelagoSession session)
    {
        lock (Gate)
        {
            // Retire any earlier worker before publishing this connection's snapshot.
            ready = false;
            connection?.Cancel();
            var slot = (session.RoomState.Seed, session.ConnectionInfo.Team, session.ConnectionInfo.Slot);
            if (scope != slot)
            {
                applied = 0;
                scope = slot;
            }

            var cancel = new CancellationTokenSource();
            connection = cancel;
            _ = Task.Run(() => SynchronizeAsync(session, cancel));
        }
    }

    internal static void Disconnect()
    {
        lock (Gate)
        {
            ready = false;
            entitled = 0;
            connection?.Cancel();
            connection = null;
        }
    }

    internal static void TryGrant(PatchContext context, uint controller)
    {
        // Skip this tick if the AP worker is publishing a snapshot.
        if (!Monitor.TryEnter(Gate))
            return;

        try
        {
            if (ready && entitled > applied)
                applied += Patch_CoinRewards.Grant(context, controller, entitled - applied);
        }
        finally
        {
            Monitor.Exit(Gate);
        }
    }

    private static async Task SynchronizeAsync(ArchipelagoSession session, CancellationTokenSource cancelSource)
    {
        var cancel = cancelSource.Token;
        IReadOnlyList<ItemInfo>? previousHistory = null;
        long historyTotal = 0;
        long? stored = null;
        bool reportedFailure = false;

        try
        {
            while (!cancel.IsCancellationRequested && session.Socket.Connected)
            {
                try
                {
                    stored ??= await LoadCounterAsync(session, cancel);
                    var history = session.Items.AllItemsReceived;
                    if (!ReferenceEquals(history, previousHistory))
                    {
                        historyTotal = 0;
                        // The library reconciles packets by index and exposes each receipt at its list position.
                        for (int index = 0; index < history.Count; index++)
                            historyTotal += history[index].ItemId switch
                            {
                                TenCoins => 10,
                                FiveHundredCoins => 500,
                                _ => 0
                            };
                        previousHistory = history;
                    }

                    long pending;
                    lock (Gate)
                    {
                        if (cancel.IsCancellationRequested || !ReferenceEquals(connection, cancelSource))
                            return;

                        applied = Math.Max(applied, stored.Value);
                        entitled = historyTotal;
                        ready = true;
                        pending = applied;
                    }

                    if (pending > stored.Value)
                        stored = await StoreAtLeastAsync(session, pending, cancel);
                    reportedFailure = false;
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    if (!reportedFailure)
                        ArchipelagoClient.SafeLog(
                            $"Archipelago coin counter synchronization will retry: {ex.Message}",
                            warning: true);
                    reportedFailure = true;
                }

                await Task.Delay(reportedFailure ? 1000 : 200, cancel);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
        }
        finally
        {
            lock (Gate)
            {
                if (ReferenceEquals(connection, cancelSource))
                {
                    ready = false;
                    // Unpublish under Gate before disposal so Start/Disconnect cannot cancel it.
                    connection = null;
                }
            }
            cancelSource.Dispose();
        }
    }

    private static async Task<long> LoadCounterAsync(ArchipelagoSession session, CancellationToken cancel)
    {
        string key = $"Slot:{session.ConnectionInfo.Slot}:{StorageKey}";
        var value = await ArchipelagoClient.GetDataStorageValueAsync(session, key, StorageTimeout, cancel);
        if (value is null || value.Type == JTokenType.Null)
            return 0L;
        if (value.Type != JTokenType.Integer || (long)value < 0)
            throw new InvalidOperationException("The server did not return a valid coin counter.");
        return (long)value;
    }

    private static async Task<long> StoreAtLeastAsync(ArchipelagoSession session, long total, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        string key = $"Slot:{session.ConnectionInfo.Slot}:{StorageKey}";
        string reference = Guid.NewGuid().ToString("N");
        var reply = new TaskCompletionSource<JToken?>(TaskCreationOptions.RunContinuationsAsynchronously);

        void OnPacket(ArchipelagoPacketBase packet)
        {
            if (packet is SetReplyPacket { AdditionalArguments: not null } setReply &&
                setReply.AdditionalArguments.TryGetValue("Reference", out var token) &&
                token.Type == JTokenType.String &&
                (string?)token == reference)
            {
                reply.TrySetResult(setReply.Value);
            }
        }
        void OnClosed(string _) => reply.TrySetException(new IOException("Archipelago socket closed."));
        void OnError(Exception ex, string _)
        {
            if (!session.Socket.Connected)
                reply.TrySetException(new IOException("Archipelago socket faulted.", ex));
        }

        session.Socket.PacketReceived += OnPacket;
        session.Socket.SocketClosed += OnClosed;
        session.Socket.ErrorReceived += OnError;
        try
        {
            if (!session.Socket.Connected)
                throw new IOException("Archipelago socket is not connected.");

            // Explicitly supply a numeric default: 6.7.1's DataStorageHelper omits DefaultValue,
            // which serializes "default": null and fails Max on servers when the key is absent.
            var packet = new SetPacket
            {
                Key = key,
                DefaultValue = 0L,
                Operations = [Operation.Max(total)],
                WantReply = true,
                AdditionalArguments = new Dictionary<string, JToken> { ["Reference"] = reference }
            };
            await session.Socket.SendPacketAsync(packet).WaitAsync(StorageTimeout, cancel);
            var value = await reply.Task.WaitAsync(StorageTimeout, cancel);
            if (value is null || value.Type != JTokenType.Integer || (long)value < total)
                throw new InvalidOperationException("The server did not confirm the cumulative coin total.");
            return (long)value;
        }
        finally
        {
            session.Socket.PacketReceived -= OnPacket;
            session.Socket.SocketClosed -= OnClosed;
            session.Socket.ErrorReceived -= OnError;
        }
    }
}
