using System.Reflection;
using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.Helpers;
using Archipelago.MultiClient.Net.Models;
using Archipelago.MultiClient.Net.Packets;
using Newtonsoft.Json.Linq;
using VivaAP.Client.Patches.Pester;
using VivaAP.Client.Interop;

// Simulate packet delivery and the library's immutable history property. The policy
// and entire production transport adapter are compiled unchanged in this project.
internal static class ReceiptScenarios
{
    internal static void Run(Action<bool,string> check, Action<Action,string> reject)
    {
        PesterSlot Scope(string seed, int slot = 1) => new("test-server", seed, 0, slot);
        Dictionary<string,object> Option(int option) => new() { ["professor_pester"] = option };
        void Local(string seed, int option = 1) => PesterPolicy.Current.Initialize(
            PesterLaunch.Read("test-server", seed, "Test", null, "{\"professor_pester\":" + option + "}"));
        NativePatchInterop.Reset(0);
        Local("empty");
        using (var transport = new Transport())
        using (var adapter = new PesterConnection(transport.Session))
        {
            adapter.Activate(Scope("empty"), Option(1)); // Empty/late history never blocks gameplay or login.
            check(!PesterPolicy.Current.Suppress, "empty shuffle history denied offline play");
            Task.Run(() => transport.Emit(0, [600])).GetAwaiter().GetResult();
            check(PesterPolicy.Current.Suppress, "live receipt not applied");
            transport.Emit(0, [600]);
            check(PesterPolicy.Current.Suppress, "duplicate history revoked ownership");
        }
        check(NativePatchInterop.GuestCalls.Count == 0 && NativePatchInterop.Reads == 0, "AP callback accessed guest state");
        Local("historical");
        using (var transport = new Transport())
        using (var adapter = new PesterConnection(transport.Session))
        {
            transport.Emit(0, [1,600]); // Arrival before login continuation/Activate.
            adapter.Activate(Scope("historical"), new Dictionary<string, object> { ["professor_pester"] = new JValue(1L) });
            check(PesterPolicy.Current.Suppress, "historical item not restored");
        }
        using (var transport = new Transport())
        using (var adapter = new PesterConnection(transport.Session))
        {
            adapter.Activate(Scope("historical"), Option(1));
            check(PesterPolicy.Current.Suppress, "reconnect replay reset policy");
        }
        Local("other-slot", 0);
        using (var transport = new Transport())
        using (var adapter = new PesterConnection(transport.Session))
        {
            transport.Emit(0, [600]);
            adapter.Activate(Scope("other-slot", 2), Option(0));
            check(!PesterPolicy.Current.Suppress, "different slot vanilla policy leaked");
        }
        Local("resynchronized");
        using (var transport = new Transport())
        using (var adapter = new PesterConnection(transport.Session))
        {
            transport.Emit(1, [600]); // No index-zero baseline: must not grant ownership yet.
            adapter.Activate(Scope("resynchronized"), Option(1));
            check(!PesterPolicy.Current.Suppress, "partial history granted ownership");
            transport.Emit(0, [600]);
            check(PesterPolicy.Current.Suppress, "full history did not recover partial replay");
        }
        Local("legacy", 2);
        using (var transport = new Transport())
        using (var adapter = new PesterConnection(transport.Session))
        {
            adapter.Activate(Scope("legacy"), null);
            check(PesterPolicy.Current.Suppress, "missing server data changed legacy local policy");
            adapter.Dispose(); transport.Emit(0, [600]);
            check(transport.Subscriptions == 0, "retired adapter retained subscription");
        }
        Local("mismatch", 0);
        using (var transport = new Transport())
        using (var adapter = new PesterConnection(transport.Session))
        {
            transport.Emit(0, [600]);
            adapter.Activate(Scope("mismatch"), Option(2));
            check(!PesterPolicy.Current.Suppress, "server mismatch silently changed patch policy");
            check(VivaAP.Client.Utils.LogUtility.Messages.Any(m => m.Contains("CONFIGURATION MISMATCH")), "mismatch diagnostic missing");
        }
    }

    private sealed class Transport : IDisposable
    {
        internal readonly ArchipelagoSession Session = ArchipelagoSessionFactory.CreateSession("localhost",38281);
        private readonly TransportProxy socket;
        private readonly TransportProxy items;
        internal int Subscriptions => socket.Packet?.GetInvocationList().Length ?? 0;
        internal Transport()
        {
            var socketInterface = DispatchProxy.Create<IArchipelagoSocketHelper, TransportProxy>();
            var itemInterface = DispatchProxy.Create<IReceivedItemsHelper, TransportProxy>();
            socket = (TransportProxy)socketInterface; items = (TransportProxy)itemInterface;
            typeof(ArchipelagoSession).GetField("<Socket>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Session, socketInterface);
            typeof(ArchipelagoSession).GetField("<Items>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Session, itemInterface);
        }
        internal void Emit(int index, long[] ids)
        {
            var network = ids.Select(id => new NetworkItem { Item = id }).ToArray();
            items.History = Array.AsReadOnly(network.Select(item => new ItemInfo(item, "game", "game", null!, null!)).ToArray());
            var packet = new ReceivedItemsPacket { Index = index, Items = network };
            foreach (var callback in socket.Packet?.GetInvocationList() ?? []) callback.DynamicInvoke(packet);
        }
        public void Dispose() { }
    }
}

public class TransportProxy : DispatchProxy
{
    internal Delegate? Packet;
    internal System.Collections.ObjectModel.ReadOnlyCollection<ItemInfo> History = Array.AsReadOnly(Array.Empty<ItemInfo>());
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        "get_AllItemsReceived" => History,
        "add_PacketReceived" => Add((Delegate)args![0]!),
        "remove_PacketReceived" => Remove((Delegate)args![0]!),
        _ => throw new InvalidOperationException($"Unexpected transport operation: {method}")
    };
    private object? Add(Delegate callback) { Packet = Delegate.Combine(Packet,callback); return null; }
    private object? Remove(Delegate callback) { Packet = Delegate.Remove(Packet,callback); return null; }
}
