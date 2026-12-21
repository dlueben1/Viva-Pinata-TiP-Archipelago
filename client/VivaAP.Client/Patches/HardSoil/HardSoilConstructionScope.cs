namespace VivaAP.Client.Patches.HardSoil;

/// <summary>
/// Thread-local marker for background-construction calls to the terrain
/// initializer.
/// </summary>
/// <remarks>
/// The terrain initializer (<c>0x822FA388</c>) is called from two places:
/// the background-construction message handler (fresh garden) and the
/// garden serializer (load path, where fields are immediately overwritten
/// from saved state). RexFabric's register access exposes only general
/// purpose registers, not the link register, so the caller cannot be
/// identified from the initializer hook alone. This scope follows the
/// existing <c>SeedosScope</c> precedent: the construction handler patch
/// raises it synchronously around the original handler call, and the
/// initializer patch reads it on the same guest thread.
/// </remarks>
internal static class HardSoilConstructionScope
{
    [ThreadStatic]
    private static int depth;

    /// <summary>Whether the current guest thread is inside a background-construction handler call.</summary>
    internal static bool Active => depth > 0;

    internal static void Enter() => ++depth;

    internal static void Exit() => --depth;
}

/// <summary>
/// Marks background-construction handling while the original handler runs.
/// </summary>
/// <remarks>
/// The background message handler dispatches on the message type at
/// <c>r4+0</c>; only type <c>0x2C</c> allocates a surface and calls the
/// terrain initializer. Other message types run the original untouched.
/// </remarks>
internal sealed class PatchHardSoilConstructionScope : Patch
{
    #region Native Contract

    /// <summary>Retail background message handler.</summary>
    private const uint BackgroundMessageHandler = 0x82516BF0;

    /// <summary>Message type handled by the background-construction branch.</summary>
    private const uint ConstructionMessageType = 0x2C;

    #endregion

    /// <summary>Guest entry point of the background message handler.</summary>
    public override uint Address => BackgroundMessageHandler;

    /// <summary>
    /// Raises the construction scope around the original handler when the
    /// message is a background construction, then lowers it.
    /// </summary>
    /// <param name="context">Active stack-only invocation for the handler entry.</param>
    public override void Execute(PatchContext context)
    {
        uint message = context.GetGuestAddress(4);

        if (context.ReadUInt32(message) != ConstructionMessageType)
        {
            context.CallOriginal();
            return;
        }

        HardSoilConstructionScope.Enter();

        try
        {
            context.CallOriginal();
        }
        finally
        {
            HardSoilConstructionScope.Exit();
        }
    }
}
