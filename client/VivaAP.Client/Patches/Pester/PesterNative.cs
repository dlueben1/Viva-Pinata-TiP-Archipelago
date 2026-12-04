namespace VivaAP.Client.Patches.Pester;

internal static class PesterNative
{
    internal const uint Tag = 403, Leaving = 7, FightingExit = 11;
    internal static readonly GuestFunction ListDestruct = new(0x8220BEA0, 1);
    internal static readonly GuestFunction Free = new(0x82223DC0, 2);
    internal static readonly GuestFunction AlertViewed = new(0x825AD8E0, 1);
    internal static readonly GuestFunction SetBehaviour = new(0x823FA500, 2);
    internal static readonly GuestFunction[] Dependencies = [ListDestruct, Free, AlertViewed, SetBehaviour];
    internal static Patch[] Create() => [new Patch_PesterAdmission(), new Patch_PesterPending(),
        new Patch_PesterActive(), new Patch_PesterBehaviour(), new Patch_PesterCreation(), new Patch_PesterIntroduction()];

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
