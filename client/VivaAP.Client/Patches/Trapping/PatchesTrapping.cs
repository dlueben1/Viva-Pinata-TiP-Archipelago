namespace VivaAP.Client.Patches.Trapping;

// Universal bait trapping patches. The bait requirement cache contract and the
// requirement node helpers live in UniversalBait.

#region Bait compatibility

internal sealed class PatchBaitCompatibility : Patch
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

#endregion

#region Bait journal text

internal sealed class PatchBaitJournalText : Patch
{
    public override uint Address => 0x825C08F8;

    public override void Execute(PatchContext context)
    {
        if ((uint)context.GetGpr(6) == UniversalBait.BaitRequirementIndex)
        {
            uint node = context.GetGuestAddress(3);
            uint type = context.ReadUInt32(node);
            if (type == UniversalBait.SpecificItemRequirement ||
                (type == UniversalBait.GroupRequirement && !UniversalBait.IsNativeAnyBaitNode(context, node)))
            {
                // The caller already selected/disclosed the native row and its status.
                // Substitute only the text resolver's inputs, including Syrupent's group.
                UniversalBait.UseAnyBaitText(context);
            }
        }

        context.CallOriginal();
    }
}

#endregion
