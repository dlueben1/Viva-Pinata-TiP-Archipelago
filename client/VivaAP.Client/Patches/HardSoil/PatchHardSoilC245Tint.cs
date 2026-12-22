using System.Buffers.Binary;
using VivaAP.Client.Utils;

namespace VivaAP.Client.Patches.HardSoil;

/// <summary>
/// Experimental, Debug-only override of the hard-soil color constant c245.
/// </summary>
/// <remarks>
/// The retail main terrain pixel shader (<c>0x820FE000</c>, object slot
/// <c>0x82BF3F50</c>) blends the diffuse toward <c>c245.rgb</c> with weight
/// <c>r3.w * c245.w</c>, where <c>r3.w</c> is the uploaded hard-soil field
/// weight. In a normal garden <c>0x822F2150</c> writes c245 by direct
/// stores into the D3D device object's cached constant array at
/// <c>device + 0x26D0</c> (register 245 at base <c>0x1780</c>), normally
/// <c>(0.5, 0.5, 0.5, 0.5)</c> — a weak gray blend that is why converted
/// hard soil looks like ordinary dirt. The writes happen after the pixel
/// shader bind and before the main pass draws with vertex shader object
/// <c>DAT_82BF25D4</c>, so this patch hooks
/// <c>0x8265E668</c> (<c>SetVertexShader</c>, r3=device, r4=shader object)
/// and, only when the bound shader is the main terrain vertex shader,
/// rewrites c245 to a conspicuous magenta <c>(1, 0, 1, 1)</c> and
/// re-marks the constant dirty exactly as the game does
/// (<c>device + 8 |= 4</c> and <c>device + 0x18 |= (1 &lt;&lt; 48) | (1 &lt;&lt; 49)</c>),
/// then runs the original. Every other vertex
/// shader bind — water, grass, perimeter, UI — runs untouched, and the
/// shader itself is not modified.
/// </remarks>
internal sealed class PatchHardSoilC245Tint : Patch
{
    #region Native Contract

    /// <summary>Retail D3D SetVertexShader entry (r3=device, r4=shader object).</summary>
    private const uint SetVertexShader = 0x8265E668;

    /// <summary>Global holding the main terrain vertex shader object (bound with pixel shader 0x82BF3F50).</summary>
    private const uint MainTerrainVertexShaderSlot = 0x82BF25D4;

    /// <summary>Byte offset of c245 in the device object's cached constant array: (245 + 0x178) * 16.</summary>
    private const uint C245Offset = 0x26D0;

    /// <summary>First device constant dirty word, marked with 4 by the game after writing c245.</summary>
    private const uint ConstantDirtyOffset = 8;

    /// <summary>Dirty mask the game sets in the first dirty word for c245.</summary>
    private const ulong C245DirtyMask = 4UL;

    /// <summary>Second device constant dirty word, marked by the game after writing c245.</summary>
    private const uint ConstantDirtyBankOffset = 0x18;

    /// <summary>Dirty masks the game sets in the second dirty word for c245 (bits 48 and 49).</summary>
    private const ulong C245DirtyBankMask = (1UL << 48) | (1UL << 49);

    /// <summary>Unmistakable experiment color: bright magenta with full blend weight.</summary>
    private static readonly float[] Tint = [1.0f, 0.0f, 1.0f, 1.0f];

    #endregion

    #region Registration

    /// <summary>Guest entry point of SetVertexShader.</summary>
    public override uint Address => SetVertexShader;

    #endregion

    #region Execution

    /// <summary>Number of overrides applied; used only to throttle diagnostics.</summary>
    private long applied;

    /// <summary>Number of SetVertexShader calls observed; used only to throttle diagnostics.</summary>
    private long observed;

    /// <summary>
    /// Rewrites c245 to magenta when the main terrain vertex shader is
    /// bound, then runs the original SetVertexShader exactly once.
    /// </summary>
    /// <param name="context">Active stack-only invocation for the SetVertexShader entry.</param>
    public override void Execute(PatchContext context)
    {
        uint device = context.GetGuestAddress(3);
        uint shader = context.GetGuestAddress(4);
        uint expected = context.ReadUInt32(MainTerrainVertexShaderSlot);

        if (Interlocked.Increment(ref observed) <= 8)
        {
            LogUtility.Info(
                $"[HardSoilC245] SetVertexShader device=0x{device:X8} shader=0x{shader:X8} mainTerrainSlot=0x{expected:X8} match={shader == expected}."
            );
        }

        if (shader != expected)
        {
            context.CallOriginal();
            return;
        }

        // Read both dirty words first so a failed read leaves nothing written.
        Span<byte> dirtyBytes = stackalloc byte[sizeof(ulong)];
        Span<byte> dirtyBankBytes = stackalloc byte[sizeof(ulong)];
        context.ReadBytes(device + ConstantDirtyOffset, dirtyBytes);
        context.ReadBytes(device + ConstantDirtyBankOffset, dirtyBankBytes);
        ulong dirtyWord = BinaryPrimitives.ReadUInt64BigEndian(dirtyBytes);
        ulong dirtyBankWord = BinaryPrimitives.ReadUInt64BigEndian(dirtyBankBytes);

        // Rewrite c245, then mark it dirty exactly as the game does: both
        // the +8 word (bit 2) and the +0x18 bank word (bits 48 and 49).
        Span<byte> tintBytes = stackalloc byte[sizeof(float) * 4];
        for (int i = 0; i < Tint.Length; ++i)
        {
            BinaryPrimitives.WriteSingleBigEndian(tintBytes.Slice(i * sizeof(float)), Tint[i]);
        }

        context.WriteBytes(device + C245Offset, tintBytes);
        BinaryPrimitives.WriteUInt64BigEndian(dirtyBytes, dirtyWord | C245DirtyMask);
        context.WriteBytes(device + ConstantDirtyOffset, dirtyBytes);
        BinaryPrimitives.WriteUInt64BigEndian(dirtyBankBytes, dirtyBankWord | C245DirtyBankMask);
        context.WriteBytes(device + ConstantDirtyBankOffset, dirtyBankBytes);

        if (Interlocked.Increment(ref applied) <= 3)
        {
            LogUtility.Info(
                $"[HardSoilC245] Overriding c245 to magenta (1, 0, 1, 1) for the main terrain pass (device=0x{device:X8}, shader=0x{shader:X8})."
            );
        }

        context.CallOriginal();
    }

    #endregion
}
