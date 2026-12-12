using System.Net.WebSockets;
using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.Enums;
using Archipelago.MultiClient.Net.MessageLog.Messages;
using Archipelago.MultiClient.Net.Models;
using Archipelago.MultiClient.Net.Packets;
using Newtonsoft.Json.Linq;
using VivaAP.Client.Interop;
using VivaAP.Client.Patches.Pester;
using VivaAP.Client.Utils;

namespace VivaAP.Client;

public static class ArchipelagoClient
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DisconnectTimeout = TimeSpan.FromSeconds(2);
    internal static TimeSpan HandshakeSettleTimeout { get; set; } = TimeSpan.FromSeconds(2);
    internal static TimeSpan HandshakeProbeTimeout { get; set; } = TimeSpan.FromSeconds(4);
    internal static TimeSpan LivenessIdleInterval { get; set; } = TimeSpan.FromSeconds(20);
    internal static TimeSpan LivenessProbeTimeout { get; set; } = TimeSpan.FromSeconds(10);

    private static readonly object Gate = new();
    private static readonly CancellationTokenSource Shutdown = new();
    private static Task? connectionTask;
    private static TaskCompletionSource<bool>? firstLogin;
    private static (string Host, int Port, string Slot, string? Password)? parameters;
    private static volatile ArchipelagoSession? session;
    private static IReadOnlyList<ItemInfo> receivedItems = Array.Empty<ItemInfo>();

    public static string? Host { get; set; } = Environment.GetEnvironmentVariable("AP_SERVER");
    public static int? Port { get; set; } =
        int.TryParse(Environment.GetEnvironmentVariable("AP_PORT"), out var port) ? port : null;
    public static string? Slot { get; set; } = Environment.GetEnvironmentVariable("AP_SLOT");
    public static string? Seed { get; set; } = Environment.GetEnvironmentVariable("AP_SEED");
    public static string? Password { get; set; } = Environment.GetEnvironmentVariable("AP_PASSWORD");
    public static ArchipelagoSession? Session => session;
    public static IReadOnlyDictionary<string, object>? SlotData { get; private set; }
    internal static event Action<ArchipelagoSession, CancellationToken>? LoggedIn;

    // A replacement session briefly replays a partial history. Keep the last complete snapshot
    // available to gameplay policies until its indexed history has caught up.
    public static IReadOnlyList<ItemInfo> ReceivedItems
    {
        get
        {
            RefreshReceivedItems(session?.Items.AllItemsReceived);
            return Volatile.Read(ref receivedItems);
        }
    }

    internal static void RefreshReceivedItems(IReadOnlyList<ItemInfo>? history)
    {
        if (history == null)
            return;

        while (true)
        {
            var previous = Volatile.Read(ref receivedItems);
            if (ReferenceEquals(previous, history) || history.Count < previous.Count)
                return;
            if (Interlocked.CompareExchange(ref receivedItems, history, previous) == previous)
                return;
        }
    }

    public static bool HasReceivedItem(long itemId) =>
        Mod.Tutorial.Owns(itemId) || ReceivedItems.Any(item => item.ItemId == itemId);

    /// <summary>Starts one background connection lifetime. Concurrent callers share its first login.</summary>
    public static Task<bool> ConnectAsync(string host, int port, string slot, string? password = null)
    {
        lock (Gate)
        {
            if (Shutdown.IsCancellationRequested)
                return Task.FromResult(false);
            var requested = (host, port, slot, password);
            if (parameters != null && parameters != requested)
                throw new InvalidOperationException("This client is already bound to a server and slot.");
            if (connectionTask == null)
            {
                parameters = requested;
                firstLogin = new(TaskCreationOptions.RunContinuationsAsynchronously);
                connectionTask = Task.Run(() => RunAsync(host, port, slot, password, Shutdown.Token));
            }
            return firstLogin!.Task;
        }
    }

    private static async Task RunAsync(string host, int port, string slot, string? password,
        CancellationToken cancel)
    {
        int delaySeconds = 2;
        int failures = 0;
        bool connectedBefore = false;
        string uuid = Guid.NewGuid().ToString();
        string? roomSeed = Seed;
        (int Team, int Slot)? identity = null;
        var unsettledHandshakes = new List<Task>();

        try
        {
            while (!cancel.IsCancellationRequested)
            {
                unsettledHandshakes.RemoveAll(static t => t.IsCompleted);

                bool permanentFailure = false;
                bool online = false;

                // If a retired session's non-cancellable handshake is still in flight, verify
                // handshake responsiveness with a disposable WebSocket before creating another
                // session so stalled handshakes cannot accumulate unboundedly.
                Uri? probedUri = null;
                if (unsettledHandshakes.Count > 0)
                {
                    try
                    {
                        probedUri = await ProbeHandshakeAsync(host, port, cancel);
                    }
                    catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        failures++;
                        if (failures == 1 || failures % 10 == 0)
                            SafeLog($"Archipelago connection failed (attempt {failures}); retrying in {delaySeconds}s: {ex.Message}",
                                warning: true);
                        await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cancel);
                        delaySeconds = Math.Min(delaySeconds * 2, 30);
                        continue;
                    }
                }

                // 6.7.1's ClientWebSocket is not recreated for an explicit ws/wss URI.
                // Replace the session; keep native ownership, receipt positions and pending checks.
                var current = probedUri != null
                    ? ArchipelagoSessionFactory.CreateSession(probedUri)
                    : ArchipelagoSessionFactory.CreateSession(host, port);
                current.MessageLog.OnMessageReceived += OnMessageReceived;
                using var notifications = new NativeNotifications.Connection(current);
                using var pester = new PesterConnection(current);
                using var connection = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var transportSettled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var dataPackageReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                bool connectStarted = false;
                int retired = 0;
                int socketOpened = 0;
                int closeStarted = 0;
                int awaitingDataPackage = 0;
                int connectionRefusedReceived = 0;
                long lastInboundTick = Environment.TickCount64;

                Task RetireTransportAsync()
                {
                    if (Interlocked.Exchange(ref closeStarted, 1) != 0)
                        return Task.CompletedTask;
                    current.Socket.SocketOpened -= OnOpened;
                    current.Socket.ErrorReceived -= OnError;
                    return CloseAsync(current, nudgeSendLoop: Volatile.Read(ref socketOpened) != 0);
                }

                void OnOpened()
                {
                    Interlocked.Exchange(ref socketOpened, 1);
                    transportSettled.TrySetResult();
                    // 6.7.1 cannot cancel a handshake and invokes SocketOpened synchronously before
                    // starting PollingLoop/SendLoop. Always close a retired open asynchronously.
                    if (Volatile.Read(ref retired) != 0)
                        _ = Task.Run(RetireTransportAsync);
                }

                void OnClosed(string reason) => closed.TrySetResult();

                void OnError(Exception error, string message)
                {
                    // Abrupt transport failures need not raise SocketClosed in 6.7.1.
                    if (!current.Socket.Connected)
                    {
                        transportSettled.TrySetResult();
                        closed.TrySetResult();
                        if (Volatile.Read(ref retired) != 0)
                            _ = Task.Run(RetireTransportAsync);
                    }
                }

                void OnPacketsSent(ArchipelagoPacketBase[] packets)
                {
                    foreach (var packet in packets)
                    {
                        if (packet is GetDataPackagePacket { Games: not null } request &&
                            request.Games.Contains(Mod.GameName))
                        {
                            Volatile.Write(ref awaitingDataPackage, 1);
                        }
                    }
                }

                void OnSocketPacketReceived(ArchipelagoPacketBase packet)
                {
                    Volatile.Write(ref lastInboundTick, Environment.TickCount64);
                    if (packet is ConnectionRefusedPacket)
                        Volatile.Write(ref connectionRefusedReceived, 1);
                    else if (packet is DataPackagePacket { DataPackage.Games: not null } pkg &&
                             pkg.DataPackage.Games.ContainsKey(Mod.GameName))
                        dataPackageReady.TrySetResult();
                }

                current.Socket.SocketClosed += OnClosed;
                current.Socket.SocketOpened += OnOpened;
                current.Socket.ErrorReceived += OnError;
                current.Socket.PacketsSent += OnPacketsSent;
                current.Socket.PacketReceived += OnSocketPacketReceived;

                try
                {
                    cancel.ThrowIfCancellationRequested();
                    connectStarted = true;
                    var room = await current.ConnectAsync().WaitAsync(ConnectTimeout, cancel);
                    if (roomSeed != null && room.SeedName != roomSeed)
                    {
                        permanentFailure = true;
                        throw new InvalidOperationException("The server is hosting a different seed; reconnect stopped.");
                    }

                    if (Volatile.Read(ref awaitingDataPackage) != 0 && !dataPackageReady.Task.IsCompleted)
                    {
                        var completed = await Task.WhenAny(dataPackageReady.Task, closed.Task)
                            .WaitAsync(ConnectTimeout, cancel);
                        if (completed == closed.Task || !current.Socket.Connected)
                            throw new IOException("The connection closed while receiving the data package.");
                    }

                    cancel.ThrowIfCancellationRequested();
                    if (closed.Task.IsCompleted || !current.Socket.Connected)
                        throw new IOException("The connection closed before login.");

                    // LoginAsync synchronously sends its Connect packet before returning a Task.
                    // Isolate that send too: 6.7.1 can leave a failed send's task incomplete.
                    var result = await Task.Run(() => current.LoginAsync(Mod.GameName, slot,
                        ItemsHandlingFlags.AllItems, uuid: uuid, password: password, requestSlotData: true), cancel)
                        .WaitAsync(ConnectTimeout, cancel);
                    if (result is LoginFailure failure)
                    {
                        bool serverRefused = Volatile.Read(ref connectionRefusedReceived) != 0 ||
                                             failure.ErrorCodes.Length > 0;
                        // SlotAlreadyTaken may clear after the old connection times out; local timeouts remain transient.
                        permanentFailure = serverRefused &&
                            (failure.ErrorCodes.Length == 0 ||
                             failure.ErrorCodes.Any(code => code != ConnectionRefusedError.SlotAlreadyTaken));
                        string reason = failure.Errors.Length > 0
                            ? string.Join("; ", failure.Errors)
                            : "Connection refused by server.";
                        throw new InvalidOperationException(reason);
                    }
                    var login = (LoginSuccessful)result;
                    var loggedInIdentity = (login.Team, login.Slot);
                    if (identity != null && identity != loggedInIdentity)
                    {
                        permanentFailure = true;
                        throw new InvalidOperationException("The server slot identity changed; reconnect stopped.");
                    }
                    roomSeed ??= room.SeedName;
                    identity = loggedInIdentity;
                    cancel.ThrowIfCancellationRequested();
                    if (closed.Task.IsCompleted || !current.Socket.Connected)
                        throw new IOException("The connection closed during login.");

                    lock (Gate)
                    {
                        cancel.ThrowIfCancellationRequested();
                        try
                        {
                            if (Mod.Tutorial.Enabled != null && login.Slot != Mod.ExpectedPlayer)
                                throw new InvalidDataException("Managed tutorial session belongs to a different AP slot.");
                            Mod.Tutorial.CheckServer(login.SlotData);
                            pester.Activate(new PesterSlot(PesterLaunch.Endpoint(host, port), room.SeedName, login.Team, login.Slot), login.SlotData);
                        }
                        catch (InvalidDataException)
                        {
                            permanentFailure = true;
                            throw;
                        }
                        Mod.Starter.CheckServer(login.SlotData);
                        NativeStateSynchronizer.Start();
                        // Only expose a replacement after validating the room and slot. Retain
                        // the old snapshot while the new session's item history catches up.
                        _ = ReceivedItems;
                        session = current;
                        SlotData = login.SlotData;
                        try { notifications.Activate(connection.Token); }
                        catch (Exception ex)
                        {
                            notifications.Dispose();
                            NativeNotifications.Log($"connection presentation disabled: {ex.Message}");
                        }
                        NativeStateSynchronizer.Attach(current);
                        LocationChecks.Attach(current);
                        RefreshReceivedItems(current.Items.AllItemsReceived);
                        CoinRewards.Start(current);
                        LoggedIn?.Invoke(current, connection.Token);
                    }
                    SafeLog($"{(connectedBefore ? "Reconnected" : "Connected")} to Archipelago as {slot}.");
                    connectedBefore = true;
                    online = true;
                    failures = 0;
                    delaySeconds = 2;
                    firstLogin!.TrySetResult(true);

                    long? probeSentTick = null;
                    while (!closed.Task.IsCompleted && current.Socket.Connected)
                    {
                        RefreshReceivedItems(current.Items.AllItemsReceived);
                        await LocationChecks.FlushAsync(current, connection.Token);

                        long now = Environment.TickCount64;
                        long lastInbound = Volatile.Read(ref lastInboundTick);
                        long idleMs = (long)LivenessIdleInterval.TotalMilliseconds;
                        long probeTimeoutMs = (long)LivenessProbeTimeout.TotalMilliseconds;

                        if (probeSentTick is long sentAt)
                        {
                            if (lastInbound - sentAt >= 0)
                            {
                                probeSentTick = null;
                            }
                            else if (now - sentAt >= probeTimeoutMs)
                            {
                                throw new TimeoutException("The server stopped responding to liveness probes.");
                            }
                        }
                        else if (now - lastInbound >= idleMs)
                        {
                            long probeStart = Environment.TickCount64;
                            await current.Socket.SendPacketAsync(new GetPacket { Keys = Array.Empty<string>() })
                                .WaitAsync(SendTimeout, connection.Token);
                            probeSentTick = probeStart;
                        }

                        await Task.WhenAny(closed.Task, Task.Delay(1000, cancel));
                        cancel.ThrowIfCancellationRequested();
                    }
                    cancel.ThrowIfCancellationRequested();
                    SafeLog("Archipelago connection lost; reconnecting automatically.", warning: true);
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    failures++;
                    if (permanentFailure || failures == 1 || failures % 10 == 0)
                        SafeLog(permanentFailure
                            ? $"Archipelago login rejected; automatic reconnect stopped: {ex.Message}"
                            : online
                            ? $"Archipelago connection lost; retrying in {delaySeconds}s: {ex.Message}"
                            : $"Archipelago connection failed (attempt {failures}); retrying in {delaySeconds}s: {ex.Message}",
                            warning: true);
                }
                finally
                {
                    Interlocked.Exchange(ref retired, 1);
                    connection.Cancel();
                    lock (Gate)
                    {
                        if (ReferenceEquals(session, current))
                        {
                            RefreshReceivedItems(current.Items.AllItemsReceived);
                            session = null;
                        }
                    }
                    CoinRewards.Disconnect();
                    NativeStateSynchronizer.Stop();
                    LocationChecks.Detach();
                    notifications.Dispose();
                    current.MessageLog.OnMessageReceived -= OnMessageReceived;
                    current.Socket.SocketClosed -= OnClosed;
                    current.Socket.PacketsSent -= OnPacketsSent;
                    current.Socket.PacketReceived -= OnSocketPacketReceived;

                    // ConnectAsync has a four-second wrapper timeout, while its underlying
                    // handshake has no cancellation token. Wait briefly, then retire in background.
                    if (connectStarted && !transportSettled.Task.IsCompleted && !cancel.IsCancellationRequested)
                    {
                        try { await transportSettled.Task.WaitAsync(HandshakeSettleTimeout, cancel); }
                        catch (TimeoutException) { }
                        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
                    }

                    if (!connectStarted || transportSettled.Task.IsCompleted)
                    {
                        await RetireTransportAsync();
                    }
                    else
                    {
                        unsettledHandshakes.Add(transportSettled.Task);
                    }
                }

                if (permanentFailure)
                    break;
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cancel);
                delaySeconds = Math.Min(delaySeconds * 2, 30);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex)
        {
            SafeLog($"Archipelago connection worker stopped: {ex.Message}", warning: true);
        }
        finally
        {
            firstLogin!.TrySetResult(false);
        }
    }

    private static async Task<Uri> ProbeHandshakeAsync(string host, int port, CancellationToken cancel)
    {
        Exception? lastError = null;
        foreach (var candidate in BuildCandidateUris(host, port))
        {
            cancel.ThrowIfCancellationRequested();
            using var probe = new ClientWebSocket();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(HandshakeProbeTimeout);
            try
            {
                await probe.ConnectAsync(candidate, timeout.Token);
                try
                {
                    using var closeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    await probe.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, string.Empty, closeTimeout.Token);
                }
                catch { /* Disposing the probe immediately cleans up the socket if close stalls. */ }
                return candidate;
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                lastError = new TimeoutException($"Timed out probing WebSocket handshake for {candidate}.");
            }
            catch (Exception ex)
            {
                lastError = ex;
            }
        }

        throw lastError ?? new IOException("Could not establish a WebSocket handshake.");
    }

    private static Uri[] BuildCandidateUris(string host, int port)
    {
        if (host.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) ||
            host.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
        {
            return [AppendPortIfMissing(host, port)];
        }

        return
        [
            AppendPortIfMissing($"wss://{host}", port),
            AppendPortIfMissing($"ws://{host}", port)
        ];
    }

    private static Uri AppendPortIfMissing(string uriWithScheme, int port)
    {
        int afterScheme = uriWithScheme.IndexOf("://", StringComparison.Ordinal) + 3;
        string remainder = uriWithScheme[afterScheme..];
        if (!remainder.Contains(':'))
            uriWithScheme = $"{uriWithScheme}:{port}";
        else if (uriWithScheme.EndsWith(':'))
            uriWithScheme = $"{uriWithScheme}{port}";
        return new Uri(uriWithScheme);
    }

    private static async Task CloseAsync(ArchipelagoSession current, bool nudgeSendLoop)
    {
        Task? disconnectTask = null;
        try
        {
            if (current.Socket.Connected)
            {
                disconnectTask = current.Socket.DisconnectAsync();
                await disconnectTask.WaitAsync(DisconnectTimeout);
            }
        }
        catch { /* A failed or unresponsive transport may already be closed or timed out. */ }

        // 6.7.1's SendLoop blocks synchronously in sendQueue.Take() without cancellation.
        // Once Connected is false (Socket.State != Open && != CloseReceived), queueing one
        // packet wakes Take(), throws ArchipelagoSocketClosedException before writing to the
        // transport, and lets SendLoop exit cleanly.
        if (nudgeSendLoop)
        {
            if (!current.Socket.Connected)
            {
                NudgeSendLoop(current);
            }
            else if (disconnectTask != null)
            {
                _ = disconnectTask.ContinueWith(_ =>
                {
                    if (!current.Socket.Connected)
                        NudgeSendLoop(current);
                }, TaskScheduler.Default);
            }
        }
    }

    private static void NudgeSendLoop(ArchipelagoSession current)
    {
        try
        {
            _ = current.Socket.SendPacketAsync(new GetPacket { Keys = Array.Empty<string>() });
        }
        catch { /* Ignore if queue disposal or state precludes enqueueing. */ }
    }

    internal static async Task<JToken?> GetDataStorageValueAsync(ArchipelagoSession active, string key,
        TimeSpan timeout, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var reply = new TaskCompletionSource<JToken?>(TaskCreationOptions.RunContinuationsAsynchronously);

        void OnPacket(ArchipelagoPacketBase packet)
        {
            if (packet is RetrievedPacket { Data: not null } retrieved &&
                retrieved.Data.TryGetValue(key, out var value))
            {
                reply.TrySetResult(value);
            }
        }
        void OnClosed(string _) => reply.TrySetException(new IOException("Archipelago socket closed."));
        void OnError(Exception ex, string _)
        {
            if (!active.Socket.Connected)
                reply.TrySetException(new IOException("Archipelago socket faulted.", ex));
        }

        active.Socket.PacketReceived += OnPacket;
        active.Socket.SocketClosed += OnClosed;
        active.Socket.ErrorReceived += OnError;
        try
        {
            if (!active.Socket.Connected)
                throw new IOException("Archipelago socket is not connected.");
            await active.Socket.SendPacketAsync(new GetPacket { Keys = [key] })
                .WaitAsync(timeout, cancel);
            return await reply.Task.WaitAsync(timeout, cancel);
        }
        finally
        {
            active.Socket.PacketReceived -= OnPacket;
            active.Socket.SocketClosed -= OnClosed;
            active.Socket.ErrorReceived -= OnError;
        }
    }

    internal static async Task<ArchipelagoClientState> GetClientStatusAsync(ArchipelagoSession active,
        TimeSpan timeout, CancellationToken cancel)
    {
        string key = $"_read_client_status_{active.ConnectionInfo.Team}_{active.ConnectionInfo.Slot}";
        var token = await GetDataStorageValueAsync(active, key, timeout, cancel);
        return token is { Type: JTokenType.Integer }
            ? (ArchipelagoClientState)(int)token
            : ArchipelagoClientState.ClientUnknown;
    }

    internal static void Disconnect()
    {
        lock (Gate)
        {
            Shutdown.Cancel();
            NativeNotifications.Stop();
            CoinRewards.Disconnect();
            NativeStateSynchronizer.Stop();
            LocationChecks.Detach();
            if (session != null)
            {
                RefreshReceivedItems(session.Items.AllItemsReceived);
                session.MessageLog.OnMessageReceived -= OnMessageReceived;
                session = null;
            }
        }
    }

    private static void OnMessageReceived(LogMessage message)
    {
        try { LogUtility.Info(message.ToString()); }
        catch { /* Logging must not interrupt the library's packet dispatch. */ }
    }

    internal static void SafeLog(string message, bool warning = false)
    {
        try
        {
            if (warning) LogUtility.Warn(message);
            else LogUtility.Info(message);
        }
        catch { /* Connection recovery must survive logging failures. */ }
    }
}
