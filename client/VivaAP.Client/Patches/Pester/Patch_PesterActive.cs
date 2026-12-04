namespace VivaAP.Client.Patches.Pester;

internal sealed class Patch_PesterActive : PesterCleanupPatch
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

internal sealed class Patch_PesterBehaviour : PesterCleanupPatch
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
