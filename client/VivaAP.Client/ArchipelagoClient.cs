using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.Enums;
using Archipelago.MultiClient.Net.MessageLog.Messages;
using Archipelago.MultiClient.Net.Models;
using VivaAP.Client.Interop;
using VivaAP.Client.Utils;

namespace VivaAP.Client;

public static class ArchipelagoClient
{
    private static readonly object Gate = new();
    private static readonly CancellationTokenSource Shutdown = new();
    private static Task? connectionTask;
    private static TaskCompletionSource<bool>? firstLogin;
    private static (string Host, int Port, string Slot, string? Password)? parameters;
    private static bool nativeItemsStarted;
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
            var previous = Volatile.Read(ref receivedItems);
            var history = session?.Items.AllItemsReceived;
            if (history != null && history.Count >= previous.Count)
                Interlocked.CompareExchange(ref receivedItems, history, previous);
            return Volatile.Read(ref receivedItems);
        }
    }

    public static bool HasReceivedItem(long itemId) => ReceivedItems.Any(item => item.ItemId == itemId);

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

        try
        {
            while (!cancel.IsCancellationRequested)
            {
                // 6.7.1's ClientWebSocket is not recreated for an explicit ws/wss URI.
                // Replace the session; keep native ownership, receipt positions and pending checks.
                var current = ArchipelagoSessionFactory.CreateSession(host, port);
                using var connection = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var transportSettled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                bool connectStarted = false;
                bool online = false;
                int retired = 0;
                void OnOpened()
                {
                    transportSettled.TrySetResult();
                    // The library cannot cancel a handshake. Close a late open after shutdown.
                    if (Volatile.Read(ref retired) != 0 && cancel.IsCancellationRequested)
                    {
                        current.Socket.SocketOpened -= OnOpened;
                        _ = CloseAsync(current);
                    }
                }
                void OnClosed(string reason) => closed.TrySetResult();
                void OnError(Exception error, string message)
                {
                    // Abrupt transport failures need not raise SocketClosed in 6.7.1.
                    if (!current.Socket.Connected)
                    {
                        transportSettled.TrySetResult();
                        closed.TrySetResult();
                    }
                }
                current.MessageLog.OnMessageReceived += OnMessageReceived;
                current.Socket.SocketClosed += OnClosed;
                current.Socket.SocketOpened += OnOpened;
                current.Socket.ErrorReceived += OnError;
                current.Socket.PacketReceived += LocationChecks.OnPacketReceived;

                bool permanentFailure = false;
                try
                {
                    cancel.ThrowIfCancellationRequested();
                    connectStarted = true;
                    var room = await current.ConnectAsync().WaitAsync(TimeSpan.FromSeconds(10), cancel);
                    if (roomSeed != null && room.SeedName != roomSeed)
                    {
                        permanentFailure = true;
                        throw new InvalidOperationException("The server is hosting a different seed; reconnect stopped.");
                    }
                    roomSeed ??= room.SeedName;

                    lock (Gate)
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (!nativeItemsStarted)
                        {
                            NativeStateSynchronizer.Start();
                            nativeItemsStarted = true;
                        }
                    }

                    // LoginAsync synchronously sends its Connect packet before returning a Task.
                    // Isolate that send too: 6.7.1 can leave a failed send's task incomplete.
                    var result = await Task.Run(() => current.LoginAsync(Mod.GameName, slot,
                        ItemsHandlingFlags.AllItems, uuid: uuid, password: password, requestSlotData: true), cancel)
                        .WaitAsync(TimeSpan.FromSeconds(10), cancel);
                    if (result is LoginFailure failure)
                    {
                        // SlotAlreadyTaken may clear after the old connection times out.
                        permanentFailure = failure.ErrorCodes.Any(code => code != ConnectionRefusedError.SlotAlreadyTaken);
                        throw new InvalidOperationException(string.Join("; ", failure.Errors));
                    }
                    var login = (LoginSuccessful)result;
                    var loggedInIdentity = (login.Team, login.Slot);
                    if (identity != null && identity != loggedInIdentity)
                    {
                        permanentFailure = true;
                        throw new InvalidOperationException("The server slot identity changed; reconnect stopped.");
                    }
                    identity = loggedInIdentity;
                    cancel.ThrowIfCancellationRequested();
                    if (closed.Task.IsCompleted || !current.Socket.Connected)
                        throw new IOException("The connection closed during login.");

                    lock (Gate)
                    {
                        cancel.ThrowIfCancellationRequested();
                        // Only expose a replacement after validating the room and slot. Retain
                        // the old snapshot while the new session's item history catches up.
                        _ = ReceivedItems;
                        session = current;
                        SlotData = login.SlotData;
                        NativeStateSynchronizer.Attach(current);
                        LocationChecks.OnLogin(current);
                        CoinRewards.Start(current);
                        LoggedIn?.Invoke(current, connection.Token);
                    }
                    SafeLog($"{(connectedBefore ? "Reconnected" : "Connected")} to Archipelago as {slot}.");
                    connectedBefore = true;
                    online = true;
                    failures = 0;
                    delaySeconds = 2;
                    firstLogin!.TrySetResult(true);

                    while (!closed.Task.IsCompleted && current.Socket.Connected)
                    {
                        await LocationChecks.FlushAsync(current, connection.Token);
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
                    Volatile.Write(ref retired, 1);
                    connection.Cancel();
                    CoinRewards.Disconnect();
                    NativeStateSynchronizer.Stop();
                    current.MessageLog.OnMessageReceived -= OnMessageReceived;
                    current.Socket.SocketClosed -= OnClosed;
                    current.Socket.PacketReceived -= LocationChecks.OnPacketReceived;
                    // ConnectAsync has a four-second wrapper timeout, but its underlying
                    // handshake can still be running. Do not overlap it with another attempt.
                    if (connectStarted && !transportSettled.Task.IsCompleted && !cancel.IsCancellationRequested)
                    {
                        try { await transportSettled.Task.WaitAsync(cancel); }
                        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
                    }
                    if (!connectStarted || transportSettled.Task.IsCompleted)
                        current.Socket.SocketOpened -= OnOpened;
                    current.Socket.ErrorReceived -= OnError;
                    await CloseAsync(current);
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

    private static async Task CloseAsync(ArchipelagoSession current)
    {
        try
        {
            if (current.Socket.Connected)
                await current.Socket.DisconnectAsync().WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch { /* A failed transport may already be closed. */ }
    }

    internal static void Disconnect()
    {
        lock (Gate)
        {
            Shutdown.Cancel();
            CoinRewards.Disconnect();
            NativeStateSynchronizer.Stop();
            if (session != null)
                session.MessageLog.OnMessageReceived -= OnMessageReceived;
        }
    }

    private static void OnMessageReceived(LogMessage message)
    {
        try { LogUtility.Info(message.ToString()); }
        catch { /* Logging must not interrupt the library's packet dispatch. */ }
    }

    private static void SafeLog(string message, bool warning = false)
    {
        try
        {
            if (warning) LogUtility.Warn(message);
            else LogUtility.Info(message);
        }
        catch { /* Connection recovery must survive logging failures. */ }
    }
}
