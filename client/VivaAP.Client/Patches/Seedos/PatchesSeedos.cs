using VivaAP.Client.Utils;

namespace VivaAP.Client.Patches.Seedos;

// Seedos candidate-selection patches, ordered like the Create() list below. The guest field
// contracts live in SeedosNative, the path/scene barrier in SeedosScope and the candidate
// rules in SeedosSelectionPolicy.

#region Registration

internal static class PatchesSeedos
{
    internal static readonly GuestFunction[] Dependencies =
    [ SeedosNative.FindController, SeedosNative.WeedSubstate ];

    internal static Patch[] Create() =>
    [
        new PatchSeedosSelector(),
        new PatchSeedosCaller(0x82491C60, SeedosPath.TalkInitialization),
        new PatchSeedosCaller(0x824924E8, SeedosPath.Hit),
        new PatchSeedosCaller(0x824937E0, SeedosPath.GardenThrow),
        new PatchSeedosCaller(0x82493B58, SeedosPath.WeedInitialization),
        new PatchSeedosConversation(),
        new PatchSeedosHitGifts(),
        new PatchSeedosWeedEligibility(),
        new PatchSeedosWeedStrategy(false),
        new PatchSeedosWeedStrategy(true),
        new PatchSeedosWeedUpdate(),
        new PatchSeedosDelivery(false),
        new PatchSeedosDelivery(true),
        new PatchSeedosEnvironmentalBarrier(),
    ];
}

#endregion

#region Candidate selection

internal sealed class PatchSeedosSelector : Patch
{
    public override uint Address => 0x824E9E90;
    public override void Execute(PatchContext c)
    {
        var scope = SeedosScope.Current;
        uint weed = unchecked((uint)c.GetGpr(5));
        bool ordinary = scope.Path is SeedosPath.TalkInitialization or SeedosPath.Hit;
        bool weeds = scope.Path is SeedosPath.GardenThrow or SeedosPath.WeedInitialization;
        if ((!ordinary && !weeds) || c.GetGpr(3) != scope.Scene || weed != (weeds ? 1u : 0u))
        { c.CallOriginal(); return; }
        uint tag = SeedosSelectionPolicy.Select(c, scope.Scene, unchecked((int)c.GetGpr(4)), weed);
        c.SetGpr(3, tag);
        c.SkipOriginal();
    }
    public override void OnFailure(PatchContext c)
    {
        if (c.OriginalStarted) return;
        c.SetGpr(3, SeedosNative.Null);
        if (!c.OriginalSkipped) c.SkipOriginal();
    }
}

#endregion

#region Path callers and scope barriers

internal sealed class PatchSeedosCaller(uint address, SeedosPath path) : Patch
{
    public override uint Address => address;
    public override void Execute(PatchContext c)
    {
        uint argument = c.GetGuestAddress(3);
        uint actor = path == SeedosPath.Hit ? argument : SeedosNative.Actor(c, argument);
        if (!SeedosNative.IsSeedos(c, actor))
        {
            using var barrier = new SeedosScope(SeedosPath.None);
            c.CallOriginal(); return;
        }
        uint scene = path == SeedosPath.TalkInitialization ? SeedosNative.TalkScene(c, actor) : SeedosNative.Scene(c, actor);
        using var scope = new SeedosScope(path, scene);
        c.CallOriginal();
        if (path == SeedosPath.WeedInitialization &&
            (c.ReadUInt32(PatchContext.Add(argument, 0x149C)) == SeedosNative.Null ||
             !SeedosSelectionPolicy.Allows(c.ReadUInt32(PatchContext.Add(argument, 0x149C))) ||
             !SeedosSelectionPolicy.HasCandidates(c, scene, true)))
            SeedosNative.FinishWeeds(c, argument);
    }
    public override void OnFailure(PatchContext c) => Environment.FailFast("Seedos caller scope or cleanup failed; native state is uncertain.");
}

// The shared radial scatter is the only researched non-Seedos selector caller. It can reenter
// through a native callback; a nested barrier prevents inheriting an outer Seedos policy scope.
internal sealed class PatchSeedosEnvironmentalBarrier : Patch
{
    public override uint Address => 0x825708F8;
    public override void Execute(PatchContext c)
    {
        using var barrier = new SeedosScope(SeedosPath.Environment);
        c.CallOriginal();
    }
}

#endregion

#region Conversation gifts

internal sealed class PatchSeedosConversation : Patch
{
    public override uint Address => 0x82492058;
    public override void Execute(PatchContext c)
    {
        uint strategy = c.GetGuestAddress(3);
        if (!SeedosNative.IsSeedos(c, SeedosNative.Actor(c, strategy))) { c.CallOriginal(); return; }
        bool empty = c.ReadUInt32(PatchContext.Add(strategy, 0x149C)) == SeedosNative.Null;
        c.CallOriginal(); // Preserve chance, RNG and forced-gift bookkeeping even for Null.
        if (empty) c.SetGpr(3, 0);
    }
    public override void OnFailure(PatchContext c) => Environment.FailFast("Seedos conversation decision could not be safely completed.");
}

#endregion

#region Hit gifts

internal sealed class PatchSeedosHitGifts : Patch
{
    public override uint Address => 0x823FEA00;
    public override void Execute(PatchContext c)
    {
        if (SeedosScope.Current.Path != SeedosPath.Hit || c.GetGpr(3) != SeedosScope.Current.Scene)
        { c.CallOriginal(); return; }
        uint scene = c.GetGuestAddress(3);
        bool empty = !SeedosSelectionPolicy.HasCandidates(c, scene, false);
        c.CallOriginal(); // Hit/anger/model/debt effects are mandatory.
        if (empty) c.SetGpr(3, 0);
    }
    public override void OnFailure(PatchContext c) => Environment.FailFast("Seedos hit bookkeeping could not be safely completed.");
}

#endregion

#region Weed eligibility

internal sealed class PatchSeedosWeedEligibility : Patch
{
    public override uint Address => 0x82493718;
    public override void Execute(PatchContext c)
    {
        uint actor = SeedosNative.Actor(c, c.GetGuestAddress(3));
        if (!SeedosNative.IsSeedos(c, actor)) { c.CallOriginal(); return; }
        bool empty = !SeedosSelectionPolicy.HasCandidates(c, SeedosNative.Scene(c, actor), true);
        c.CallOriginal();
        if (empty) c.SetFpr(1, 0);
    }
    public override void OnFailure(PatchContext c)
    {
        if (!c.OriginalStarted && !c.OriginalSkipped) c.SkipOriginal();
        c.SetFpr(1, 0); // Verified floating-point CanDo failure contract.
    }
}

#endregion

#region Weed strategy

// Both request admission and the actual synchronous strategy transition are guarded. The latter
// closes the selection-to-initialization gap without editing debt or substituting an Init body.
internal sealed class PatchSeedosWeedStrategy(bool transition) : Patch
{
    public override uint Address => transition ? 0x821BEEC0u : 0x824C0288u;
    public override void Execute(PatchContext c)
    {
        uint requested = unchecked((uint)c.GetGpr(4));
        if (requested is 0x4B6 or 0x4B7)
        {
            uint actor = SeedosNative.Actor(c, c.GetGuestAddress(3));
            if (SeedosNative.IsSeedos(c, actor) &&
                !SeedosSelectionPolicy.HasCandidates(c, SeedosNative.Scene(c, actor), true))
                c.SetGpr(4, 0x4B8);
        }
        c.CallOriginal();
    }
    public override void OnFailure(PatchContext c) => Environment.FailFast("Seedos strategy transition could not be safely completed.");
}

#endregion

#region Weed update

internal sealed class PatchSeedosWeedUpdate : Patch
{
    public override uint Address => 0x82493CB8;
    public override void Execute(PatchContext c)
    {
        uint strategy = c.GetGuestAddress(3), actor = SeedosNative.Actor(c, strategy);
        if (!SeedosNative.IsSeedos(c, actor)) { c.CallOriginal(); return; }
        uint scene = SeedosNative.Scene(c, actor);
        using var scope = new SeedosScope(SeedosPath.WeedDelivery, scene);
        uint selected = c.ReadUInt32(PatchContext.Add(strategy, 0x149C));
        if (selected == SeedosNative.Null || !SeedosSelectionPolicy.Allows(selected) ||
            !SeedosSelectionPolicy.HasCandidates(c, scene, true))
        {
            // Native 0x2B exit is checked before the asset-ready branch on the ensuing tick.
            // Init has initialized its load unit; normal Release retains resource ownership.
            // Neither the local attempt count nor either controller debt word is edited.
            SeedosNative.FinishWeeds(c, strategy);
        }
        c.CallOriginal();
    }
    public override void OnFailure(PatchContext c) => Environment.FailFast("Seedos weed cleanup failed; cannot safely enter the asset wait.");
}

#endregion

#region Physical delivery

internal sealed class PatchSeedosDelivery(bool gardenThrow) : Patch
{
    private long lastWarning;
    public override uint Address => gardenThrow ? 0x82567F50u : 0x82567D88u;
    public override void Execute(PatchContext c)
    {
        ulong actorValue = c.GetGpr(4);
        if (actorValue > uint.MaxValue) { c.CallOriginal(); return; }
        uint actor = (uint)actorValue;
        if (!SeedosNative.IsSeedos(c, actor)) { c.CallOriginal(); return; }
        uint seed = unchecked((uint)c.GetGpr(3));
        // Legacy slots depend on this helper exception. V3 has explicit ownership.
        if ((!gardenThrow && seed == 441 && Mod.Tutorial.Enabled == null) || SeedosSelectionPolicy.Allows(seed))
        {
            c.CallOriginal();
            return;
        }

        long now = Environment.TickCount64, previous = Volatile.Read(ref lastWarning);
        if (previous == 0 || now - previous >= 5000)
            if (Interlocked.CompareExchange(ref lastWarning, now, previous) == previous)
                try { LogUtility.Warn($"Rejected unauthorized Seedos seed {seed} at {(gardenThrow ? "garden throw" : "helper delivery")}, path={SeedosScope.Current.Path}."); }
                catch { /* Logging cannot undo authorization denial. */ }
        if (!gardenThrow) c.SetGpr(3, 0); // Verified native admission-failure result.
        c.SkipOriginal();
    }
    public override void OnFailure(PatchContext c) => Environment.FailFast("Seedos physical delivery authorization could not be established.");
}

#endregion
