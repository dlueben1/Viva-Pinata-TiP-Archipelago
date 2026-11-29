namespace VivaAP.Client.Patches.Trapping;

internal sealed class Patch_BaitCompatibility : Patch
{
    public override uint Address => 0x825A2C00;

    public override void Execute(PatchContext context)
    {
        uint species = (uint)context.GetGpr(3);
        uint bait = (uint)context.GetGpr(4);
        if (UniversalBait.ReadBaitRequirement(context, species) != 0)
        {
            // This helper only matches bait. Its live/offscene callers still enforce
            // discovery, region, trap tier, timing, capture and escape requirements.
            context.SetGpr(3, UniversalBait.IsValidBait(bait) ? 1u : 0u);
            context.SkipOriginal();
            return;
        }

        context.CallOriginal();
    }
}
