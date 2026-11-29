using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.Enums;
using Archipelago.MultiClient.Net.Packets;
using VivaAP.Client.Interop;
using VivaAP.Client.Utils;

namespace VivaAP.Client.Hooks;

internal sealed class GardenerLevelObserver : MemoryObserver
{
    private readonly object goalLock = new();
    private uint? observedLevel;
    private bool victoryLogged;

    protected override string Name => "Gardener Level";
    protected override uint Address => 0x8252E798;

    protected override int RegisterHook(GameHooks hooks) =>
        hooks.Register(Address, 3, 0x14, Observe);

    protected override void Observe(HookEvent item)
    {
        if ((item.Flags & HookEventFlags.Field) == 0)
            return;

        // Setter observations count even when After == Before. Keep the latest valid native
        // value across temporary outages; an AP level model is not a native observation.
        lock (goalLock) observedLevel = item.After;

        if (item.After > item.Before)
        {
            LogUtility.Info($"Gardener Level increased: {item.Before} -> {item.After}");
            LocationChecks.Queue($"Reach Gardener Level {item.After}");
        }
    }

    internal void OnConnected(ArchipelagoSession session, CancellationToken cancel)
    {
        var slotData = ArchipelagoClient.SlotData;
        int goal = slotData != null
            && slotData.TryGetValue("reach_gardener_level", out var value)
            && int.TryParse(value?.ToString(), out var threshold) && threshold > 0
                ? threshold : 0;
        if (goal > 0)
            _ = Task.Run(() => ReportVictoryAsync(session, goal, cancel));
    }

    private async Task ReportVictoryAsync(ArchipelagoSession session, int goal, CancellationToken cancel)
    {
        bool reportedFailure = false;
        try
        {
            while (!cancel.IsCancellationRequested && session.Socket.Connected)
            {
                uint? level;
                lock (goalLock) level = observedLevel;
                if (level.HasValue && level.Value >= goal)
                {
                    // A ClientGoal send can synchronously cause automatic release messages.
                    // Presentation suppression must precede that send and survive reconnects.
                    NativeNotifications.SuppressOutgoing(session);
                    try
                    {
                        // Reconcile on each login, including a previous send whose acknowledgement
                        // was lost. Confirm the server applied ClientGoal before finishing.
                        var status = await ArchipelagoClient.GetClientStatusAsync(
                            session, TimeSpan.FromSeconds(5), cancel);
                        if (status != ArchipelagoClientState.ClientGoal)
                        {
                            await session.Socket.SendPacketAsync(new StatusUpdatePacket
                                { Status = ArchipelagoClientState.ClientGoal })
                                .WaitAsync(TimeSpan.FromSeconds(5), cancel);

                            status = await ArchipelagoClient.GetClientStatusAsync(
                                session, TimeSpan.FromSeconds(5), cancel);
                            if (status != ArchipelagoClientState.ClientGoal)
                                throw new IOException("The server did not confirm goal completion.");
                        }
                        lock (goalLock)
                        {
                            if (!victoryLogged)
                            {
                                victoryLogged = true;
                                ArchipelagoClient.SafeLog($"Archipelago goal achieved at Gardener Level {level.Value}.");
                            }
                        }
                        return; // At most one confirmed victory report per connection.
                    }
                    catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return; }
                    catch (Exception ex)
                    {
                        if (!reportedFailure)
                            ArchipelagoClient.SafeLog(
                                $"Could not report Gardener Level victory; will retry: {ex.Message}",
                                warning: true);
                        reportedFailure = true;
                    }
                }
                await Task.Delay(reportedFailure ? 5000 : 1000, cancel);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    }
}
