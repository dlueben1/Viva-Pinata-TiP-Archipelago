using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.Enums;
using Archipelago.MultiClient.Net.MessageLog.Messages;
using Archipelago.MultiClient.Net.Models;
using Archipelago.MultiClient.Net.Packets;
using System.Runtime.InteropServices;
using System.Text;
using VivaAP.Client.Utils;

namespace VivaAP.Client;

// Presentation only. Receipt/grant and location-check bookkeeping never depend on this queue.
internal static class NativeNotifications
{
    internal sealed record Request(int Generation, string Preview, string Body, bool Outgoing);
    private const int QueueLimit = 128;
    private static readonly object Gate = new();
    private static readonly Queue<Request> Pending = new();
    private static volatile bool hasPending;
    internal static bool HasPending => hasPending;
    private static readonly HashSet<long> NotifiedLocations = new();
    private static (string Seed, int Team, int Slot)? scope;
    private static Connection? active;
    private static int generation;
    private static int? receiptHighWater;
    private static volatile bool victorious;
    private static long batchStarted;
    private static int batchCount;
    private static string batchItem = "", batchSender = "";
    private static long dropped;
    private static CancellationTokenSource? worker;

    internal static void Start()
    {
        worker = new();
        _ = Task.Run(() => PumpAsync(worker.Token));
    }

    internal static void Stop()
    {
        worker?.Cancel();
        lock (Gate)
        {
            active = null;
            Pending.Clear();
            hasPending = false;
            batchCount = 0;
            Interlocked.Increment(ref generation);
        }
    }

    internal static void SuppressOutgoing(ArchipelagoSession session)
    {
        lock (Gate)
            if (active?.Session == session) SuppressOutgoingCore();
    }

    private static void SuppressOutgoingCore()
    {
        if (victorious) return;
        victorious = true; // Set before any ClientGoal packet can cause an automatic release.
        var retained = Pending.Where(r => !r.Outgoing).ToArray();
        Pending.Clear();
        foreach (var request in retained) Pending.Enqueue(request);
        hasPending = Pending.Count != 0;
        active?.DeferredChecks.Clear();
        Log("victory: outgoing notifications disabled; incoming notifications remain enabled.");
    }

    internal static bool IsCurrent(Request request) => request.Generation == Volatile.Read(ref generation);

    internal static bool CanDisplay(Request request)
    {
        return IsCurrent(request) && (!request.Outgoing || !victorious);
    }

    internal static Request? Take()
    {
        // Never wait for networking work on the guest UI thread.
        if (!Monitor.TryEnter(Gate)) return null;
        try
        {
            Pending.TryDequeue(out var request);
            hasPending = Pending.Count != 0;
            return request;
        }
        finally { Monitor.Exit(Gate); }
    }

    private static void Enqueue(string preview, string body, bool outgoing = false)
    {
        if (Pending.Count >= QueueLimit)
        {
            dropped++;
            if (dropped == 1 || dropped % 100 == 0)
                Log($"host queue full; omitted {dropped} notification(s). Individual AP log messages are retained.");
            return;
        }
        body = PlainText(body);
        preview = Shorten(PlainText(preview), Math.Min(50, body.Length));
        Pending.Enqueue(new(generation, preview, body, outgoing));
        hasPending = true;
        Log($"queued {(outgoing ? "check" : "receipt/debug")}: {preview}");
    }

    private static void Receive(string item, string sender, long now)
    {
        FlushBatch(now);
        if (batchCount == 0)
        {
            batchStarted = now; // Fixed window; subsequent receipts do not move this deadline.
            batchItem = item;
            batchSender = sender;
        }
        batchCount++;
    }

    private static void FlushBatch(long now)
    {
        if (batchCount == 0 || now - batchStarted < 2000) return;
        string body = batchCount == 1
            ? $"You received {batchItem} from {batchSender}!"
            : $"You received {batchCount} items! Press ~ to view the Archipelago log.";
        string preview = batchCount == 1 ? body : $"You received {batchCount} items!";
        Enqueue(preview, body);
        Log($"closed two-second receipt batch: {batchCount} item(s).");
        batchCount = 0;
    }

    private static void ObserveReceipts(IReadOnlyList<ItemInfo> history)
    {
        if (!receiptHighWater.HasValue)
        {
            receiptHighWater = history.Count;
            Log($"initial history baseline: {history.Count} receipt(s); no replay notifications.");
            return;
        }
        if (history.Count <= receiptHighWater.Value) return;
        long now = Environment.TickCount64;
        for (int i = receiptHighWater.Value; i < history.Count; i++)
            Receive(history[i].ItemDisplayName, history[i].Player.Name, now);
        receiptHighWater = history.Count;
    }

    // Native text is parsed as rich text twice. Untrusted bracket/format tokens must never
    // reach that parser. Preserve printable Unicode, normalize controls and invalid UTF-16.
    internal static string PlainText(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsControl(rune)) result.Append(' ');
            else result.Append(rune.Value switch
            {
                '[' => "(", ']' => ")", '{' => "(", '}' => ")", '<' => "(", '>' => ")",
                _ => rune.ToString()
            });
        }
        // A bounded native payload. The unmodified complete AP message stays in the log.
        return Shorten(result.ToString(), 4096);
    }

    internal static string Shorten(string text, int limit)
    {
        if (text.Length <= limit) return text;
        int end = Math.Max(0, limit >= 4 ? limit - 3 : limit);
        if (end > 0 && char.IsHighSurrogate(text[end - 1])) end--;
        return text[..end] + (limit >= 4 ? "..." : "");
    }

    internal static void Log(string message)
    {
        using var perfScope = PerfProfiler.Time(PerfProfiler.Stat.Log);
        ArchipelagoClient.SafeLog($"[AP notifications] {message}");
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    private static async Task PumpAsync(CancellationToken cancel)
    {
        bool debug = Environment.GetEnvironmentVariable("AP_NOTIFICATION_DEBUG") == "1";
        bool previousSingle = false, previousBatch = false, previousBurst = false, previousLong = false;
        if (debug) Log("debug enabled: Ctrl+Shift+F9 = one card, F10 = 14 receipts, F11 = 250 receipts, F12 = long names (no grants/checks).");
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
            while (await timer.WaitForNextTickAsync(cancel))
            {
                try
                {
                    PerfProfiler.ReportIfDue();
                    bool chord = debug && GetAsyncKeyState(0x11) < 0 && GetAsyncKeyState(0x10) < 0;
                    bool single = chord && GetAsyncKeyState(0x78) < 0;
                    bool batch = chord && GetAsyncKeyState(0x79) < 0;
                    bool burst = chord && GetAsyncKeyState(0x7A) < 0;
                    bool longNames = chord && GetAsyncKeyState(0x7B) < 0;
                    lock (Gate)
                    {
                        long now = Environment.TickCount64;
                        FlushBatch(now);
                        if (active != null && single && !previousSingle)
                            Enqueue("You received Carrot Seeds from Doug!", "You received Carrot Seeds from Doug! (Presentation debug; no item was granted.)");
                        int count = batch && !previousBatch ? 14 : burst && !previousBurst ? 250 : 0;
                        if (active != null && count != 0)
                        {
                            for (int i = 0; i < count; i++) Receive("Carrot Seeds", "Doug (debug)", now);
                            Log($"simulated {count} receipts for presentation only; waiting for the fixed window.");
                        }
                        if (active != null && longNames && !previousLong)
                            Enqueue("Sent Extremely Long Rocketbarrel Boost Name to Doug!",
                                "Completing Chippopotamus (Master Romancer) with an extremely long location name sent Extremely Long Rocketbarrel Boost Name to Doug [AP] {player} <name> Piñata! (Presentation debug; no check or item was granted.)");
                    }
                    previousSingle = single;
                    previousBatch = batch;
                    previousBurst = burst;
                    previousLong = longNames;
                }
                catch (Exception ex) { Log($"presentation worker: {ex.Message}"); }
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    }

    // One adapter per transport, subscribed before login. Captures the first complete history
    // packet even if it arrives before login continuation; no native calls are made here.
    internal sealed class Connection : IDisposable
    {
        internal ArchipelagoSession Session { get; }
        internal readonly Queue<ItemSendLogMessage> DeferredChecks = new();
        private IReadOnlyList<ItemInfo>? firstHistory, latestHistory;
        private readonly List<LogMessage> earlyMessages = new();
        private bool activated, disposed, outgoingReady;

        internal Connection(ArchipelagoSession session)
        {
            Session = session;
            session.MessageLog.OnMessageReceived += OnMessage;
            session.Socket.PacketReceived += OnPacket;
        }

        internal void Activate(CancellationToken cancel)
        {
            lock (Gate)
            {
                var identity = (Session.RoomState.Seed, Session.ConnectionInfo.Team, Session.ConnectionInfo.Slot);
                if (scope != identity)
                {
                    scope = identity;
                    Interlocked.Increment(ref generation);
                    Pending.Clear();
                    hasPending = false;
                    NotifiedLocations.Clear();
                    NotifiedLocations.UnionWith(Session.Locations.AllLocationsChecked);
                    receiptHighWater = null;
                    victorious = false;
                    batchCount = 0;
                    dropped = 0;
                }
                active = this;
                activated = true;
                if (firstHistory != null) ObserveReceipts(firstHistory);
                if (latestHistory != null) ObserveReceipts(latestHistory);
                foreach (var message in earlyMessages) Filter(message);
                earlyMessages.Clear();
            }
            _ = Task.Run(() => ReconcileVictoryAsync(cancel));
        }

        private void OnPacket(ArchipelagoPacketBase packet)
        {
            if (packet is not ReceivedItemsPacket receipts) return;
            try
            {
                lock (Gate)
                {
                    if (disposed) return;
                    // Library packet handlers run first and publish the immutable full snapshot.
                    var history = Session.Items.AllItemsReceived;
                    if (history.Count != receipts.Index + receipts.Items.Length ||
                        (firstHistory == null && receipts.Index != 0)) return;
                    firstHistory ??= history;
                    latestHistory = history;
                    if (activated && active == this) ObserveReceipts(history);
                }
            }
            catch (Exception ex) { Log($"receipt presentation skipped: {ex.Message}"); }
        }

        private void OnMessage(LogMessage message)
        {
            try
            {
                lock (Gate)
                {
                    if (disposed) return;
                    if (activated && active == this) Filter(message);
                    else if (earlyMessages.Count < QueueLimit) earlyMessages.Add(message);
                }
            }
            catch (Exception ex) { Log($"message presentation skipped: {ex.Message}"); }
        }

        private void Filter(LogMessage message)
        {
            if (message is GoalLogMessage goal && goal.Player.Team == Session.ConnectionInfo.Team &&
                goal.Player.Slot == Session.ConnectionInfo.Slot)
            {
                SuppressOutgoingCore();
                return;
            }
            // Exact type excludes HintItemSendLogMessage and ItemCheatLogMessage subclasses.
            if (message.GetType() != typeof(ItemSendLogMessage)) return;
            var sent = (ItemSendLogMessage)message;
            if (sent.Sender.Team != Session.ConnectionInfo.Team || sent.Sender.Slot != Session.ConnectionInfo.Slot ||
                sent.Item.LocationId < 0 || victorious) return;
            if (!outgoingReady)
            {
                if (DeferredChecks.Count < QueueLimit) DeferredChecks.Enqueue(sent);
                return;
            }
            if (!NotifiedLocations.Add(sent.Item.LocationId)) return;
            Enqueue($"Sent {sent.Item.ItemDisplayName} to {sent.Receiver.Name}!",
                $"Completing {sent.Item.LocationDisplayName} sent {sent.Item.ItemDisplayName} to {sent.Receiver.Name}!", true);
        }

        private async Task ReconcileVictoryAsync(CancellationToken cancel)
        {
            bool warned = false;
            try
            {
                while (!cancel.IsCancellationRequested)
                {
                    try
                    {
                        var status = await ArchipelagoClient.GetClientStatusAsync(Session, TimeSpan.FromSeconds(5), cancel);
                        lock (Gate)
                        {
                            if (disposed || active != this) return;
                            // This acknowledged round trip also fences the login reply.
                            // Empty inventories have no initial ReceivedItems packet;
                            // establish their zero baseline here without gating gameplay
                            // or the AP login on Pester receipt reconciliation.
                            if (receiptHighWater == null) ObserveReceipts(Session.Items.AllItemsReceived);
                            if (status == ArchipelagoClientState.ClientGoal) SuppressOutgoingCore();
                            outgoingReady = true;
                            while (DeferredChecks.TryDequeue(out var message)) Filter(message);
                        }
                        return;
                    }
                    catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return; }
                    catch (Exception ex)
                    {
                        if (!warned) Log($"waiting for victory reconciliation before showing checks: {ex.Message}");
                        warned = true;
                    }
                    await Task.Delay(5000, cancel);
                }
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        }

        public void Dispose()
        {
            lock (Gate)
            {
                disposed = true;
                if (active == this) active = null;
                DeferredChecks.Clear();
                earlyMessages.Clear();
            }
            Session.MessageLog.OnMessageReceived -= OnMessage;
            Session.Socket.PacketReceived -= OnPacket;
        }
    }
}
