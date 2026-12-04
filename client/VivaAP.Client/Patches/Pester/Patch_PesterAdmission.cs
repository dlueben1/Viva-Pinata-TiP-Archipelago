using VivaAP.Client.Utils;

namespace VivaAP.Client.Patches.Pester;

internal sealed class Patch_PesterAdmission : PesterCleanupPatch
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
