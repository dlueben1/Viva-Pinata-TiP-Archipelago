using VivaAP.Client.Utils;

namespace VivaAP.Client.Patches.Pester;

// Ruffian (Pester) suppression patches, ordered like PesterNative.Create(). The guest
// list traversal contracts, policy logging and integrity exceptions live in PesterNative.

#region Cleanup patch base

internal abstract class PesterCleanupPatch : Patch
{
    protected abstract void Apply(PatchContext context);
    public sealed override void Execute(PatchContext context)
    {
        try { Apply(context); }
        catch (PesterIntegrityException ex)
        {
            // Only thrown when completed guest mutations cannot be restored. An
            // ordinary read, failed suppression or failed departure never comes here.
            Environment.FailFast("Pester recovery could not restore native list links or original call arguments.", ex);
        }
        catch (PesterTopologyException ex)
        {
            PesterDiagnostics.Warn(Name, ex.Message);
            if (!context.HasOutcome) context.SkipOriginal(); // Known malformed traversal is unsafe even for vanilla code.
        }
        catch (Exception ex)
        {
            PesterDiagnostics.Warn(Name, $"Deferred Pester policy work; preserving native behavior: {ex.Message}");
            OnFailure(context);
        }
    }
    public override void OnFailure(PatchContext context)
    {
        if (context.HasOutcome) return; // Includes an original that began and threw.
        context.CallOriginal();
    }

    protected static void WithArgument(PatchContext context, int register, ulong value, bool replace)
    {
        ulong original = context.GetGpr(register);
        bool changed = false;
        try
        {
            context.SetGpr(register, value); changed = true;
            if (replace) context.SkipOriginal(); else context.CallOriginal();
        }
        catch
        {
            if (changed && !context.HasOutcome)
            {
                try { context.SetGpr(register, original); }
                catch (Exception restoreError)
                {
                    // A failed register write leaves its prior value intact. The
                    // verified replacement is therefore still valid: try to finish
                    // that outcome instead of terminating merely for failed rollback.
                    try
                    {
                        if (replace) context.SkipOriginal(); else context.CallOriginal();
                    }
                    catch (Exception completionError) when (!context.HasOutcome)
                    {
                        throw new PesterIntegrityException("Cannot restore the original argument or complete its verified replacement.",
                            new AggregateException(restoreError, completionError));
                    }
                    PesterDiagnostics.Warn("ArgumentRecovery", "Original argument could not be restored; completed the verified replacement safely.");
                    return;
                }
            }
            throw;
        }
    }
}

#endregion

#region Visit admission

internal sealed class PatchPesterAdmission : PesterCleanupPatch
{
    internal const uint Entry = 0x823F8748;
    private long denied;
    public override uint Address => Entry;
    internal long DeniedCount => Interlocked.Read(ref denied);

    protected override void Apply(PatchContext context)
    {
        if (!PesterPolicy.Current.Suppress || unchecked((uint)context.GetGpr(4)) != 403)
        {
            context.CallOriginal();
            return;
        }

        uint visitType = unchecked((uint)context.GetGpr(5));
        context.SkipOriginal(); // Native void contract: leave all guest registers untouched.
        long count = Interlocked.Increment(ref denied);
        try { LogUtility.Info($"[PesterAdmission] Denied tag=403 visitType={visitType} deniedTotal={count}"); }
        catch { /* A diagnostic failure must never admit or retry the denied request. */ }
    }

}

#endregion

#region Pending visit cleanup

internal sealed class PatchPesterPending : PesterCleanupPatch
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

#endregion

#region Active departure

internal sealed class PatchPesterActive : PesterCleanupPatch
{
    public override uint Address => 0x823F9218;
    protected override void Apply(PatchContext context)
    {
        if (!PesterPolicy.Current.Suppress) { context.CallOriginal(); return; }
        HashSet<uint> attemptedActors = [];
        // A corrupt/nonconverging setter cannot spin on one actor. Each iteration
        // rediscovers live nodes, and no identity survives this controller invocation.
        for (int requests = 0; requests < 8; ++requests)
        {
            uint instance = context.ReadPointer(context.GetGuestAddress(3));
            uint candidate = 0, actor = 0;
            foreach (uint node in PesterNative.Nodes(context, PesterNative.Field(instance, 0xC8), pending: false))
            {
                if (PesterNative.Read(context, node, 0x14) != PesterNative.Tag) continue;
                uint state = PesterNative.Read(context, node, 0x4C);
                if (state is PesterNative.Leaving or PesterNative.FightingExit) continue;
                uint currentActor = context.ReadPointer(node + 8);
                if (attemptedActors.Contains(currentActor)) continue;
                if (PesterNative.Read(context, currentActor, 0x84) != PesterNative.Tag)
                    throw new InvalidOperationException("Pester node/actor identity mismatch; cleanup deferred.");
                candidate = node; actor = currentActor; break;
            }
            if (candidate == 0) break;
            attemptedActors.Add(actor);
            try { context.CallGuest(PesterNative.SetBehaviour, [candidate, PesterNative.Leaving]); }
            catch (Exception ex)
            {
                // This setter owns strategies/goals, never controller list links or
                // actor allocation. Preserve native ownership and allow its tick.
                PesterDiagnostics.Warn("DepartureCall", $"Departure request failed; native gameplay continues and a later update may retry: {ex.Message}");
            }
            instance = context.ReadPointer(context.GetGuestAddress(3));
            foreach (uint node in PesterNative.Nodes(context, PesterNative.Field(instance, 0xC8), pending: false))
            {
                if (node != candidate || PesterNative.Read(context, node, 8) != actor) continue;
                uint state = PesterNative.Read(context, node, 0x4C);
                if (state is not (PesterNative.Leaving or PesterNative.FightingExit))
                    PesterDiagnostics.Warn("DepartureState", $"Pester departure returned state {state}; no repeat request this update.");
                else PesterDiagnostics.Warn("DepartureRequested", "Native Pester departure requested; native actor ownership retained.");
            }
        }
        context.CallOriginal();
    }
}

internal sealed class PatchPesterBehaviour : PesterCleanupPatch
{
    public override uint Address => 0x823FA500;
    protected override void Apply(PatchContext context)
    {
        if (!PesterPolicy.Current.Suppress) { context.CallOriginal(); return; }
        uint requested = unchecked((uint)context.GetGpr(4));
        if (requested is not (PesterNative.Leaving or PesterNative.FightingExit) &&
            PesterNative.Read(context, context.GetGuestAddress(3), 0x14) == PesterNative.Tag)
            WithArgument(context, 4, PesterNative.Leaving, replace: false);
        else context.CallOriginal();
    }
}

#endregion

#region Actor creation and introduction

// Defense for a receipt arriving while the pending worker's original is running.
// A denied node is retired by the next pending prepass, never left permanently queued.
internal sealed class PatchPesterCreation : PesterCleanupPatch
{
    public override uint Address => 0x823F89E0;
    protected override void Apply(PatchContext context)
    {
        if (PesterPolicy.Current.Suppress &&
            PesterNative.Read(context, context.GetGuestAddress(4), 0x14) == PesterNative.Tag)
        {
            WithArgument(context, 3, 0, replace: true); // Verified bool CreateActor(workspace,node).
            PesterPolicy.Log("Denied Pester actor creation; pending visit will be discarded on the next controller update.");
        }
        else context.CallOriginal();
    }
}

internal sealed class PatchPesterIntroduction : PesterCleanupPatch
{
    public override uint Address => 0x823F7638;
    protected override void Apply(PatchContext context)
    {
        if (PesterPolicy.Current.Suppress && unchecked((uint)context.GetGpr(3)) == PesterNative.Tag)
        {
            WithArgument(context, 3, uint.MaxValue, replace: true); // Native no-alert result.
            PesterPolicy.Log("Denied a new Pester introduction request; pending visit will be discarded.");
        }
        else context.CallOriginal();
    }
}

#endregion
