namespace VivaAP.Client.Patches.Pester;

// Defense for a receipt arriving while the pending worker's original is running.
// A denied node is retired by the next pending prepass, never left permanently queued.
internal sealed class Patch_PesterCreation : PesterCleanupPatch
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

internal sealed class Patch_PesterIntroduction : PesterCleanupPatch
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
