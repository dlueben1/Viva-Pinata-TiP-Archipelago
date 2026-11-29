namespace VivaAP.Client.Patches.Trapping;

internal sealed class Patch_BaitJournalText : Patch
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
