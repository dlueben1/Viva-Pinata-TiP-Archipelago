using System.Buffers.Binary;
using VivaAP.Client.Utils;

namespace VivaAP.Client.Patches.HardSoil;

/// <summary>
/// Experimental, Debug-only new-garden hard-soil conversion.
/// </summary>
/// <remarks>
/// When a brand-new garden's background is constructed, the native terrain
/// initializer (<c>0x822FA388</c>) writes every authored vertex field,
/// including the short-grass field and the dried-ground (hard-soil) scalar.
/// This patch runs the original initializer once, then converts only
/// grass-covered vertices (positive grass scalar, zero hard-soil scalar) to
/// hard soil: grass scalar set to 0 and hard-soil scalar set to 1. Ordinary
/// dirt and every other surface layer are left exactly as authored, so
/// starter plants, paving, and authored features are unaffected.
/// <para>
/// New gardens are distinguished from loads by
/// <see cref="HardSoilConstructionScope"/>, raised by
/// <see cref="PatchHardSoilConstructionScope"/> only while the
/// background-construction message handler (<c>0x82516BF0</c>, message
/// type <c>0x2C</c>) runs the original. The garden serializer calls the
/// initializer without the scope and immediately overwrites the fields
/// from saved state on load, so only fresh constructions are converted.
/// No Archipelago connection, hotkey, or manual activation is required.
/// </para>
/// <para>
/// The initializer's own tail already rebuilds collision buffers, uploads
/// the GPU field textures, and rebuilds the tag-count cache from the fields
/// it just wrote. After converting, the patch re-runs that same tail
/// sequence through the integer-only guest-call surface, so dependent
/// rendering, collision, and count data reflect the converted fields
/// natively. Terrain is never written after initialization in any other
/// way.
/// </para>
/// </remarks>
internal sealed class PatchHardSoilNewGarden : Patch
{
    #region Native Contract

    /// <summary>Retail native terrain initializer.</summary>
    private const uint SurfaceInitializer = 0x822FA388;

    /// <summary>Native collision-buffer rebuild, first step of the initializer tail.</summary>
    private const uint BuildFinBuffers = 0x822FD2A8;

    /// <summary>Native GPU field-texture upload, called twice by the initializer tail.</summary>
    private const uint UploadFields = 0x822FF7E0;

    /// <summary>Native per-tag count-cache rebuild, last step of the initializer tail.</summary>
    private const uint RebuildTagCountCache = 0x82300098;

    /// <summary>Short-grass field offset within a diggable-surface instance.</summary>
    private const uint GrassFieldOffset = 0x10634;

    /// <summary>Dried-ground (hard-soil) scalar field offset within a diggable-surface instance.</summary>
    private const uint HardSoilFieldOffset = 0x30E3C;

    /// <summary>Byte size of one 129 x 129 big-endian float field.</summary>
    private const int FieldByteSize = 0x10404;

    /// <summary>
    /// Maximum bytes per guest-memory access. The native bridge rejects
    /// mapped ranges larger than 65,536 bytes, so whole-grid accesses must
    /// be split into chunks of this size.
    /// </summary>
    private const int AccessChunkSize = 0x8000;

    /// <summary>Hard-soil scalar value written for converted vertices (matches the native fallback initialization).</summary>
    private const float ConvertedHardSoilValue = 1.0f;

    #endregion

    #region Registration

    /// <summary>Guest entry point of the native terrain initializer.</summary>
    public override uint Address => SurfaceInitializer;

    /// <summary>Guest functions re-run after conversion to refresh dependent native state.</summary>
    internal static GuestFunction[] Dependencies =>
    [
        new GuestFunction(BuildFinBuffers, 1),
        new GuestFunction(UploadFields, 6),
        new GuestFunction(RebuildTagCountCache, 1),
    ];

    #endregion

    #region Execution

    /// <summary>Surfaces already converted, so a re-initialization of the same instance is never converted twice.</summary>
    private readonly HashSet<uint> convertedSurfaces = [];

    /// <summary>
    /// Runs the original initializer, then converts grass to hard soil only
    /// when the call came from background construction on a fresh surface.
    /// </summary>
    /// <param name="context">Active stack-only invocation for the initializer entry.</param>
    public override void Execute(PatchContext context)
    {
        uint surface = context.GetGuestAddress(3);

        context.CallOriginal();

        // The scope is raised only while a background-construction handler
        // runs the original; serializer-driven initializations (loads) are
        // never converted, and their fields are overwritten from saved
        // state immediately afterwards regardless.
        if (!HardSoilConstructionScope.Active)
        {
            LogUtility.Info(
                $"[HardSoilNewGarden] Initializer ran outside background construction (surface=0x{surface:X8}); leaving terrain untouched."
            );
            return;
        }

        lock (convertedSurfaces)
        {
            if (!convertedSurfaces.Add(surface))
            {
                LogUtility.Info($"[HardSoilNewGarden] Surface 0x{surface:X8} already converted; leaving it untouched.");
                return;
            }
        }

        ConvertGrassToHardSoil(context, surface);
    }

    #endregion

    #region Conversion

    /// <summary>
    /// Converts every grass-covered vertex of <paramref name="surface"/> to
    /// hard soil, then re-runs the initializer's native finalization tail.
    /// </summary>
    private static void ConvertGrassToHardSoil(PatchContext context, uint surface)
    {
        var grassGrid = new byte[FieldByteSize];
        var hardSoilGrid = new byte[FieldByteSize];

        // Read both grids chunk by chunk (see AccessChunkSize). No writes
        // happen until every chunk has been read and converted, so a read
        // failure leaves the terrain untouched.
        for (int offset = 0; offset < FieldByteSize; offset += AccessChunkSize)
        {
            int length = Math.Min(AccessChunkSize, FieldByteSize - offset);
            context.ValidateWritableRange(surface + GrassFieldOffset + (uint)offset, (uint)length);
            context.ValidateWritableRange(surface + HardSoilFieldOffset + (uint)offset, (uint)length);
            context.ReadBytes(surface + GrassFieldOffset + (uint)offset, grassGrid.AsSpan(offset, length));
            context.ReadBytes(surface + HardSoilFieldOffset + (uint)offset, hardSoilGrid.AsSpan(offset, length));
        }

        int converted = 0;

        for (int vertex = 0; vertex < FieldByteSize / sizeof(float); ++vertex)
        {
            int offset = vertex * sizeof(float);
            float grass = BinaryPrimitives.ReadSingleBigEndian(grassGrid.AsSpan(offset));
            float hardSoil = BinaryPrimitives.ReadSingleBigEndian(hardSoilGrid.AsSpan(offset));

            // Only clean grass becomes hard soil. Dirt (grass == 0) and
            // vertices that already carry hard soil are preserved.
            if (grass > 0 && hardSoil == 0)
            {
                BinaryPrimitives.WriteSingleBigEndian(grassGrid.AsSpan(offset), 0.0f);
                BinaryPrimitives.WriteSingleBigEndian(hardSoilGrid.AsSpan(offset), ConvertedHardSoilValue);
                ++converted;
            }
        }

        if (converted > 0)
        {
            for (int offset = 0; offset < FieldByteSize; offset += AccessChunkSize)
            {
                int length = Math.Min(AccessChunkSize, FieldByteSize - offset);
                context.WriteBytes(surface + GrassFieldOffset + (uint)offset, grassGrid.AsSpan(offset, length));
                context.WriteBytes(surface + HardSoilFieldOffset + (uint)offset, hardSoilGrid.AsSpan(offset, length));
            }
        }

        // Re-run the initializer's own tail so fin buffers, GPU field
        // uploads, and tag counts are rebuilt from the converted fields.
        context.CallGuest(new GuestFunction(BuildFinBuffers, 1), [surface]);
        context.CallGuest(new GuestFunction(UploadFields, 6), [surface, 1, 1, 1, 1, 0]);
        context.CallGuest(new GuestFunction(UploadFields, 6), [surface, 0, 0, 1, 1, 1]);
        context.CallGuest(new GuestFunction(RebuildTagCountCache, 1), [surface]);

        LogUtility.Info(
            $"[HardSoilNewGarden] New garden processed: surface=0x{surface:X8}, converted {converted} grass vertices to hard soil. " +
            "Dirt and other authored surfaces preserved; dependent native state rebuilt."
        );
    }

    #endregion
}
