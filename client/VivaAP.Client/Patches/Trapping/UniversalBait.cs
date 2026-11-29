namespace VivaAP.Client.Patches.Trapping;

internal static class UniversalBait
{
    internal const uint BaitRequirementIndex = 24;
    internal const uint SpecificItemRequirement = 0xA;
    internal const uint GroupRequirement = 0x1D;
    internal const uint GroupHandleOffset = 0x18;
    private const uint BaitCacheOffset = BaitRequirementIndex * 4;
    private const uint CacheReferencesOffset = 0x78;
    private const uint RaisantTag = 3;
    private const uint RaisantGroupNodeOffset = 0x18;
    private const uint BaitGroupHigh = 0x6DF5E026;
    private const uint BaitGroupLow = 0x5412A814;

    private const uint HollyBerryTag = 345;
    private const uint OrangeTag = 343;
    private const uint SnowdropHeadTag = 1633;
    private const uint ChiliTag = 1653;
    private const uint YamTag = 1658;
    private const uint SunflowerSeedTag = 445;

    private static readonly GuestFunction OpenRequirements = new(0x825357B8, 1);
    internal static readonly GuestFunction[] Dependencies = [OpenRequirements];

    // Register both patches together. A future slot option can select this feature here.
    internal static Patch[] Create() => [new Patch_BaitCompatibility(), new Patch_BaitJournalText()];

    internal static bool IsValidBait(uint tag) => tag is
        HollyBerryTag or OrangeTag or SnowdropHeadTag or ChiliTag or YamTag or SunflowerSeedTag;

    internal static uint ReadBaitRequirement(PatchContext context, uint species)
    {
        uint cache = (uint)context.CallGuest(OpenRequirements, [species]);
        if (cache == 0) return 0;
        cache = PatchContext.GuestAddress(cache);
        try
        {
            return context.ReadUInt32(PatchContext.Add(cache, BaitCacheOffset));
        }
        finally
        {
            // Match 825A2C00's balanced open/release. The native cache owns the asset;
            // no resource pointer, requirement bytes or allocation ownership is changed.
            uint references = PatchContext.Add(cache, CacheReferencesOffset);
            context.WriteUInt32(references, checked(context.ReadUInt32(references) - 1));
        }
    }

    internal static bool IsNativeAnyBaitNode(PatchContext context, uint node) =>
        context.ReadUInt32(node) == GroupRequirement &&
        context.ReadUInt32(PatchContext.Add(node, GroupHandleOffset)) == BaitGroupHigh &&
        context.ReadUInt32(PatchContext.Add(node, GroupHandleOffset + 4)) == BaitGroupLow;

    internal static uint ReadAnyBaitTextNode(PatchContext context)
    {
        uint resource = ReadBaitRequirement(context, RaisantTag);
        if (resource == 0) throw new InvalidOperationException("Native Raisant bait requirement is unavailable.");
        uint node = PatchContext.Add(resource, RaisantGroupNodeOffset);
        if (!IsNativeAnyBaitNode(context, node))
            throw new InvalidOperationException("Native Raisant bait requirement layout has changed.");
        return node;
    }

    internal static void UseAnyBaitText(PatchContext context)
    {
        uint node = ReadAnyBaitTextNode(context);
        context.SetGpr(3, node);
        context.SetGpr(5, RaisantTag);
        context.SetGpr(7, 0); // Variant selector: unused for requirement index 24.
        context.SetGpr(8, 0); // Native TargetIsOfTagGroup__0 localization key.
        context.SetGpr(10, 0); // Resolve Raisant's native localized asset, not a caller override.
    }
}
