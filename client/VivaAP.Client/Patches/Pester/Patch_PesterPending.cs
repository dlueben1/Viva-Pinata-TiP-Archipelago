namespace VivaAP.Client.Patches.Pester;

internal sealed class Patch_PesterPending : PesterCleanupPatch
{
    public override uint Address => 0x823F9928;
    protected override void Apply(PatchContext context)
    {
        if (!PesterPolicy.Current.Suppress) { context.CallOriginal(); return; }
        uint workspace = context.GetGuestAddress(3);
        uint instance = context.ReadPointer(workspace);
        var nodes = PesterNative.Nodes(context, PesterNative.Field(instance, 0xD0), pending: true);
        List<uint> pester = [];
        bool ordinaryIntroduction = false;
        foreach (uint node in nodes)
        {
            if (PesterNative.Read(context, node, 0x14) == PesterNative.Tag) pester.Add(node);
            else if (PesterNative.Read(context, node, 0x10) == 3) ordinaryIntroduction = true;
        }
        if (pester.Count == 0) { context.CallOriginal(); return; }
        uint waiting = PesterNative.Read(context, workspace, 0x14);
        uint handle = PesterNative.Read(context, workspace, 0x18);
        if (waiting != 0 && handle is not (0 or uint.MaxValue) &&
            (uint)context.CallGuest(PesterNative.AlertViewed, [handle]) == 0)
        { context.CallOriginal(); return; }

        // Read and map every required field before any mutation. Heap cleanup uses
        // verified native helpers; no speculative native list-removal entry is used.
        foreach (uint node in pester) Preflight(context, node);
        if (waiting != 0 && !ordinaryIntroduction)
        {
            context.ValidateWritableRange(PesterNative.Field(workspace, 0x14), 4);
            // Native random-Pester success also clears only the completed wait flag.
            // Keeping its viewed/invalid handle avoids a second fallible write.
            context.WriteUInt32(PesterNative.Field(workspace, 0x14), 0);
        }
        int removed = 0;
        foreach (uint node in pester)
        {
            if (!Discard(context, node)) break;
            removed++;
        }
        if (removed > 0) PesterPolicy.Log($"Discarded {removed} pending Pester visit(s); ordinaryIntroductionWaitPreserved={waiting != 0 && ordinaryIntroduction}.");
        context.CallOriginal();
    }

    private static void Preflight(PatchContext context, uint node)
    {
        Span<byte> contents = stackalloc byte[0x74];
        context.ReadBytes(node, contents);
        uint previous = context.ReadPointer(node), next = PesterNative.Read(context, node, 4);
        uint buffer = PesterNative.Read(context, node, 0x1C);
        if (buffer is not (0 or uint.MaxValue))
        {
            uint end = PesterNative.Read(context, node, 0x20), capacity = PesterNative.Read(context, node, 0x24);
            if (end < buffer || capacity < end)
                throw new PesterTopologyException("Invalid owned pending-list buffer layout; creation worker deferred.");
            context.ValidateWritableRange(PatchContext.GuestAddress(buffer), 1);
        }
        context.ValidateWritableRange(node, 0x30); // links + native dsList2 header.
        context.ValidateWritableRange(PesterNative.Field(previous, 4), 4);
        if (next != 0) context.ValidateWritableRange(PatchContext.GuestAddress(next), 4);
    }

    // Exposed internally so fault-injection tests can inspect the precise integrity
    // exception without executing the production FailFast boundary.
    internal static bool Discard(PatchContext context, uint node)
    {
        uint previous = context.ReadPointer(node), next = PesterNative.Read(context, node, 4);
        if (PesterNative.Read(context, previous, 4) != node ||
            (next != 0 && context.ReadUInt32(PatchContext.GuestAddress(next)) != node))
            throw new PesterTopologyException("Pending neighbours changed before unlink; cleanup deferred.");
        List<(uint Address, uint Before, uint After)> writes = [(previous + 4, node, next)];
        if (next != 0) writes.Add((next, node, previous));
        writes.Add((node, previous, 0)); writes.Add((node + 4, next, 0));
        int completed = 0;
        try
        {
            foreach (var write in writes) { context.WriteUInt32(write.Address, write.After); completed++; }
        }
        catch
        {
            // Access operation6 validates the whole range BEFORE memcpy; nonzero
            // means that write never happened. Roll back completed writes only.
            try
            {
                for (int i = completed - 1; i >= 0; --i)
                    context.WriteUInt32(writes[i].Address, writes[i].Before);
            }
            catch (Exception ex) { throw new PesterIntegrityException("Partially unlinked pending list could not be restored.", ex); }
            throw;
        }

        // From here the actorless node is unreachable from the controller. Never
        // restore its links after a destructor/free may have begun. If interop fails,
        // abandon this detached allocation; leaking it is safer than double-free or
        // reattaching possibly freed memory. Native helpers do not change neighbours.
        bool destructorCompleted = false;
        try
        {
            context.CallGuest(PesterNative.ListDestruct, [node + 0x1C]);
            destructorCompleted = true;
            context.CallGuest(PesterNative.Free, [node, 0]);
            return true;
        }
        catch (Exception ex)
        {
            PesterDiagnostics.Warn("PendingHeapCleanup", $"Detached Pester node {node:X8}: {(destructorCompleted ? "free" : "destructor")} completion uncertain; allocation quarantined without retry or reattachment: {ex.Message}");
            return false;
        }
    }
}
