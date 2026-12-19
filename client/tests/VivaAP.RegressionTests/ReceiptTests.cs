using System.Collections.ObjectModel;
using System.Reflection;
using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.Helpers;
using Archipelago.MultiClient.Net.Models;
using Archipelago.MultiClient.Net.Packets;
using Newtonsoft.Json.Linq;
using VivaAP.Client.Interop;
using VivaAP.Client.Patches.Pester;
using VivaAP.Client.Utils;
using Xunit;

namespace VivaAP.RegressionTests;

// Reconciliation against the Archipelago receipt history. The production connection adapter and
// policy run unchanged; only packet delivery and the library's immutable item history are
// simulated, so no server connection is required.
public class ReceiptTests
{
    private const long ScareAwayItem = PesterPolicy.ScareAwayItem;

    public ReceiptTests()
    {
        // The adapter must never touch guest state from a network callback.
        NativePatchInterop.Reset(0);
    }

    private static void InitializeInstalledPolicy(ProfessorPesterOption option, string seed) =>
        PesterPolicy.Current.Initialize(
            PesterFixtures.Launch(PesterFixtures.LocalConfiguration(option), seed, expectedSlot: null));

    private static IReadOnlyDictionary<string, object> ServerOption(ProfessorPesterOption option) =>
        new Dictionary<string, object> { ["professor_pester"] = (int)option };

    [Fact]
    public void EmptyHistoryNeverBlocksTheOfflineClientAndALiveReceiptActivatesSuppression()
    {
        InitializeInstalledPolicy(ProfessorPesterOption.Shuffle, "empty");
        using var transport = new SimulatedTransport();
        using var connection = new PesterConnection(transport.Session);

        connection.Activate(PesterFixtures.Slot("empty"), ServerOption(ProfessorPesterOption.Shuffle));
        Assert.False(PesterPolicy.Current.Suppress);

        transport.DeliverReceipts(index: 0, itemIds: [ScareAwayItem]);
        Assert.True(PesterPolicy.Current.Suppress);

        // The same history replayed again must not revoke ownership.
        transport.DeliverReceipts(index: 0, itemIds: [ScareAwayItem]);
        Assert.True(PesterPolicy.Current.Suppress);

        Assert.Empty(NativePatchInterop.GuestCalls);
        Assert.Equal(0, NativePatchInterop.Reads);
    }

    [Fact]
    public void HistoricalReceiptIsRestoredAndSurvivesAReconnectReplay()
    {
        InitializeInstalledPolicy(ProfessorPesterOption.Shuffle, "historical");

        using (var transport = new SimulatedTransport())
        {
            using var connection = new PesterConnection(transport.Session);
            // Receipts published before the login continuation runs are still reconciled.
            transport.DeliverReceipts(index: 0, itemIds: [412, ScareAwayItem]);
            connection.Activate(PesterFixtures.Slot("historical"),
                new Dictionary<string, object> { ["professor_pester"] = new JValue(1L) });
            Assert.True(PesterPolicy.Current.Suppress);
        }

        using (var replay = new SimulatedTransport())
        {
            using var connection = new PesterConnection(replay.Session);
            connection.Activate(PesterFixtures.Slot("historical"), ServerOption(ProfessorPesterOption.Shuffle));
            Assert.True(PesterPolicy.Current.Suppress);
        }
    }

    [Fact]
    public void ReceiptsFromAnotherSlotDoNotChangeThisSlotsPolicy()
    {
        InitializeInstalledPolicy(ProfessorPesterOption.Vanilla, "other-slot");
        using var transport = new SimulatedTransport();
        using var connection = new PesterConnection(transport.Session);

        transport.DeliverReceipts(index: 0, itemIds: [ScareAwayItem]);
        connection.Activate(PesterFixtures.Slot("other-slot", slot: 2), ServerOption(ProfessorPesterOption.Vanilla));

        Assert.False(PesterPolicy.Current.Suppress);
    }

    [Fact]
    public void PartialHistoryGrantsNothingUntilTheIndexedBaselineArrives()
    {
        InitializeInstalledPolicy(ProfessorPesterOption.Shuffle, "resynchronized");
        using var transport = new SimulatedTransport();
        using var connection = new PesterConnection(transport.Session);

        // A replay that starts after the baseline cannot prove ownership on its own.
        transport.DeliverReceipts(index: 1, itemIds: [ScareAwayItem]);
        connection.Activate(PesterFixtures.Slot("resynchronized"), ServerOption(ProfessorPesterOption.Shuffle));
        Assert.False(PesterPolicy.Current.Suppress);

        transport.DeliverReceipts(index: 0, itemIds: [ScareAwayItem]);
        Assert.True(PesterPolicy.Current.Suppress);
    }

    [Fact]
    public void MissingServerDataKeepsTheInstalledLocalPolicy()
    {
        InitializeInstalledPolicy(ProfessorPesterOption.Disable, "legacy");
        using var transport = new SimulatedTransport();
        var connection = new PesterConnection(transport.Session);

        connection.Activate(PesterFixtures.Slot("legacy"), null);
        Assert.True(PesterPolicy.Current.Suppress);

        connection.Dispose();
        transport.DeliverReceipts(index: 0, itemIds: [ScareAwayItem]);
        Assert.Equal(0, transport.PacketSubscriptions);
    }

    [Fact]
    public void ServerOptionMismatchKeepsTheInstalledPolicyAndReportsIt()
    {
        InitializeInstalledPolicy(ProfessorPesterOption.Vanilla, "mismatch");
        using var transport = new SimulatedTransport();
        using var connection = new PesterConnection(transport.Session);

        transport.DeliverReceipts(index: 0, itemIds: [ScareAwayItem]);
        connection.Activate(PesterFixtures.Slot("mismatch"), ServerOption(ProfessorPesterOption.Disable));

        Assert.False(PesterPolicy.Current.Suppress);
        Assert.Contains(LogUtility.Messages, message => message.Contains("CONFIGURATION MISMATCH"));
    }
}

// Replaces the Archipelago socket and received-item helpers. Delivering a receipt updates the
// immutable history snapshot the library publishes before its packet handlers run.
internal sealed class SimulatedTransport : IDisposable
{
    internal ArchipelagoSession Session { get; } = ArchipelagoSessionFactory.CreateSession("localhost", 38281);
    private readonly SimulatedTransportProxy socket;
    private readonly SimulatedTransportProxy items;

    internal int PacketSubscriptions => socket.PacketHandler?.GetInvocationList().Length ?? 0;

    internal SimulatedTransport()
    {
        var socketHelper = DispatchProxy.Create<IArchipelagoSocketHelper, SimulatedTransportProxy>();
        var itemHelper = DispatchProxy.Create<IReceivedItemsHelper, SimulatedTransportProxy>();
        socket = (SimulatedTransportProxy)socketHelper;
        items = (SimulatedTransportProxy)itemHelper;
        SetBackingField("<Socket>k__BackingField", socketHelper);
        SetBackingField("<Items>k__BackingField", itemHelper);
    }

    internal void DeliverReceipts(int index, long[] itemIds)
    {
        NetworkItem[] network = itemIds.Select(id => new NetworkItem { Item = id }).ToArray();
        items.History = Array.AsReadOnly(network
            .Select(item => new ItemInfo(item, "game", "game", null!, null!))
            .ToArray());
        var packet = new ReceivedItemsPacket { Index = index, Items = network };
        foreach (Delegate handler in socket.PacketHandler?.GetInvocationList() ?? [])
            handler.DynamicInvoke(packet);
    }

    private void SetBackingField(string name, object value) =>
        typeof(ArchipelagoSession).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(Session, value);

    public void Dispose() { }
}

public class SimulatedTransportProxy : DispatchProxy
{
    internal Delegate? PacketHandler;
    internal ReadOnlyCollection<ItemInfo> History = Array.AsReadOnly(Array.Empty<ItemInfo>());

    protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name switch
    {
        "get_AllItemsReceived" => History,
        "add_PacketReceived" => Combine((Delegate)arguments![0]!),
        "remove_PacketReceived" => Subtract((Delegate)arguments![0]!),
        _ => throw new InvalidOperationException($"Unexpected transport operation: {method}")
    };

    private object? Combine(Delegate handler)
    {
        PacketHandler = Delegate.Combine(PacketHandler, handler);
        return null;
    }

    private object? Subtract(Delegate handler)
    {
        PacketHandler = Delegate.Remove(PacketHandler, handler);
        return null;
    }
}
