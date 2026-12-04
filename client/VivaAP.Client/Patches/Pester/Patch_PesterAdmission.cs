using VivaAP.Client.Utils;

namespace VivaAP.Client.Patches.Pester;

// Startup toggle, intentionally independent of AP receipts and garden lifetime.
internal sealed class Patch_PesterAdmission(bool enabled) : Patch
{
    internal const string Toggle = "VIVAAP_EXPERIMENT_SUPPRESS_PESTER";
    internal const uint Entry = 0x823F8748;
    private long denied;
    public override uint Address => Entry;
    internal long DeniedCount => Interlocked.Read(ref denied);

    internal static bool ReadEnabled() => Environment.GetEnvironmentVariable(Toggle) switch
    {
        null or "" or "0" => false,
        "1" => true,
        _ => throw new InvalidOperationException($"{Toggle} must be 0 or 1.")
    };

    public override void Execute(PatchContext context)
    {
        if (!enabled || unchecked((uint)context.GetGpr(4)) != 403)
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

    public override void OnFailure(PatchContext context)
    {
        if (context.HasOutcome) return; // Includes exceptions after original execution began.
        if (enabled) Environment.FailFast("Pester admission experiment could not enforce its policy.");
        base.OnFailure(context);
    }
}
