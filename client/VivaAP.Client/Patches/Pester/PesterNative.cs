namespace VivaAP.Client.Patches.Pester;

internal static class PesterNative
{
    internal const uint Tag = 403, Leaving = 7, FightingExit = 11;
    internal static readonly GuestFunction ListDestruct = new(0x8220BEA0, 1);
    internal static readonly GuestFunction Free = new(0x82223DC0, 2);
    internal static readonly GuestFunction AlertViewed = new(0x825AD8E0, 1);
    internal static readonly GuestFunction SetBehaviour = new(0x823FA500, 2);
    internal static readonly GuestFunction[] Dependencies = [ListDestruct, Free, AlertViewed, SetBehaviour];
    internal static Patch[] Create() => [new PatchPesterAdmission(), new PatchPesterPending(),
        new PatchPesterActive(), new PatchPesterBehaviour(), new PatchPesterCreation(), new PatchPesterIntroduction()];

    internal static uint Field(uint address, uint offset) => PatchContext.Add(address, offset);
    internal static uint Read(PatchContext context, uint address, uint offset) => context.ReadUInt32(Field(address, offset));

    // The native lists have an inline sentinel at I+C8 / I+D0 and head at sentinel+4.
    // Validate the entire chain before changing anything, including the actorless
    // ownership invariant for pending nodes. Nothing is cached between native
    // controller invocations; pending destruction uses heap-only native helpers.
    internal static List<uint> Nodes(PatchContext context, uint sentinel, bool pending)
    {
        List<uint> nodes = [];
        uint previous = sentinel, node = Read(context, sentinel, 4);
        while (node != 0)
        {
            PatchContext.GuestAddress(node);
            if ((node & 3) != 0 || nodes.Count >= 256 || nodes.Contains(node) || Read(context, node, 0) != previous)
                throw new PesterTopologyException("Invalid native Ruffian list; deferring this controller update.");
            if (pending && Read(context, node, 8) != 0)
                throw new PesterTopologyException("Pending Ruffian node already owns an actor; deferring the creation worker.");
            nodes.Add(node);
            previous = node;
            node = Read(context, node, 4);
        }
        return nodes;
    }
}

internal sealed class PesterTopologyException(string message) : Exception(message);
internal sealed class PesterIntegrityException(string message, Exception inner) : Exception(message, inner);

internal static class PesterDiagnostics
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> last = new();
    internal static void Warn(string category, string message)
    {
        long now = Environment.TickCount64;
        if (last.TryGetValue(category, out long previous))
        {
            if (now - previous < 10000 || !last.TryUpdate(category, now, previous)) return;
        }
        else if (!last.TryAdd(category, now)) return;
        PesterPolicy.Log($"{category}: {message}");
    }
}
