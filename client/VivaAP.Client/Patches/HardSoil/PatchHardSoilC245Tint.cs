#if DEBUG
using System.Buffers.Binary;
using VivaAP.Client.Utils;

namespace VivaAP.Client.Patches.HardSoil;

/// <summary>Diagnoses the retained hard-soil color blend in ReTiP's terrain pass.</summary>
/// <remarks>
/// SetVertexShader's installed thunk bypasses RexFabric entry dispatch. The
/// render-state helper below has a verified dispatch wrapper and runs after
/// the game's c245 stores, before ReTiP snapshots the device constants.
/// Changes are limited to the main terrain shader pair inside the native
/// terrain draw. The original constant is restored before another pass's
/// snapshot, or when the enclosing draw returns. No shader is replaced.
/// </remarks>
internal sealed class PatchHardSoilC245Tint : Patch
{
    #region Native Contracts

    /// <summary>Terrain draw: r3=surface, r7=device, r8=optional renderer state.</summary>
    private const uint TerrainDraw = 0x822F2150;

    /// <summary>Reachable pending render-state helper: r3=device, r5=register bank.</summary>
    private const uint SetPendingRenderStates = 0x8266D938;

    /// <summary>Reachable shader-state flush: r3=device; precedes host draw capture.</summary>
    private const uint SetPendingShaders = 0x8266EA58;

    /// <summary>Unconditionally flushed bank in the native tessellated draw.</summary>
    private const uint DrawStateBank = 0x2280;

    /// <summary>Source pointer supplied for the draw-state bank in r6.</summary>
    private const uint DrawStateSourceOffset = 0x2964;

    private const uint MainTerrainVertexShaderSlot = 0x82BF25D4;
    private const uint MainTerrainPixelShaderSlot = 0x82BF3F50;

    /// <summary>Device fields written by the original shader setters.</summary>
    private const uint BoundVertexShaderOffset = 0x3198;
    private const uint BoundPixelShaderOffset = 0x3194;

    /// <summary>Pixel float-register base 0x1780 plus register245 * 16.</summary>
    private const uint C245Offset = 0x26D0;

    /// <summary>Pixel float dirty mask, independently read by ReTiP at draw capture.</summary>
    private const uint PixelConstantDirtyOffset = 8;
    private const ulong C245DirtyMask = 4UL;

    /// <summary>Exact float bits for conspicuous magenta with full blend weight.</summary>
    private static readonly ConstantValue Magenta = new(0x3F800000, 0, 0x3F800000, 0x3F800000);

    #endregion

    #region Registration and Invocation State

    [ThreadStatic]
    private static TerrainDrawState current;

    private long observed;
    private long applied;

    public override uint Address => SetPendingRenderStates;

    /// <summary>Registers the observation scope and its reachable rendering boundary together.</summary>
    internal static Patch[] Create() =>
        [new PatchHardSoilTerrainDraw(), new PatchHardSoilC245Tint(), new PatchHardSoilShaderTransition()];

    /// <summary>Identifies this diagnostic only after the complete native install succeeds.</summary>
    internal static void LogRegistration()
    {
        LogUtility.Info(
            $"[HardSoilC245] Registered revision=render-state-snapshot-v1 " +
            $"draw=0x{TerrainDraw:X8} boundary=0x{SetPendingRenderStates:X8}; " +
            $"shaderCleanup=0x{SetPendingShaders:X8}; " +
            $"MVID={typeof(PatchHardSoilC245Tint).Assembly.ManifestModule.ModuleVersionId}."
        );
    }

    /// <summary>Copied values belonging only to the current synchronous terrain draw.</summary>
    private struct TerrainDrawState
    {
        internal bool Active;
        internal uint Device;
        internal bool TintActive;
        internal ConstantValue Original;
        internal int Boundaries;
        internal int Overrides;
    }

    /// <summary>Preserves native float bits, including values the diagnostic does not interpret.</summary>
    private readonly record struct ConstantValue(uint Red, uint Green, uint Blue, uint Weight)
    {
        internal static ConstantValue Read(PatchContext context, uint address)
        {
            Span<byte> bytes = stackalloc byte[16];
            context.ReadBytes(address, bytes);
            return new(
                BinaryPrimitives.ReadUInt32BigEndian(bytes),
                BinaryPrimitives.ReadUInt32BigEndian(bytes[4..]),
                BinaryPrimitives.ReadUInt32BigEndian(bytes[8..]),
                BinaryPrimitives.ReadUInt32BigEndian(bytes[12..])
            );
        }

        internal void Write(PatchContext context, uint address)
        {
            Span<byte> bytes = stackalloc byte[16];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, Red);
            BinaryPrimitives.WriteUInt32BigEndian(bytes[4..], Green);
            BinaryPrimitives.WriteUInt32BigEndian(bytes[8..], Blue);
            BinaryPrimitives.WriteUInt32BigEndian(bytes[12..], Weight);
            context.WriteBytes(address, bytes);
        }

        public override string ToString() =>
            $"({BitConverter.UInt32BitsToSingle(Red):R}, {BitConverter.UInt32BitsToSingle(Green):R}, " +
            $"{BitConverter.UInt32BitsToSingle(Blue):R}, {BitConverter.UInt32BitsToSingle(Weight):R})";
    }

    #endregion

    #region Rendering Boundary

    /// <summary>Overrides c245 immediately before the host captures a qualifying terrain draw.</summary>
    /// <param name="context">Current render-state invocation; never retained past this callback.</param>
    public override void Execute(PatchContext context)
    {
        // Most calls are outside terrain drawing or flush another state bank.
        if (!current.Active || context.GetGpr(5) != DrawStateBank)
        {
            context.CallOriginal();
            return;
        }

        // Record reachability before validating pointers or reading shader slots.
        long observation = Interlocked.Increment(ref observed);
        if (observation <= 8)
        {
            LogUtility.Info(
                $"[HardSoilC245] Boundary invoked: device=0x{context.GetGpr(3):X8} " +
                $"bank=0x{context.GetGpr(5):X8} source=0x{context.GetGpr(6):X8}."
            );
        }

        uint device = context.GetGuestAddress(3);
        if (device != current.Device || context.GetGpr(6) != device + DrawStateSourceOffset)
        {
            context.CallOriginal();
            return;
        }

        ++current.Boundaries;
        uint vertexShader = context.ReadUInt32(device + BoundVertexShaderOffset);
        uint pixelShader = context.ReadUInt32(device + BoundPixelShaderOffset);
        uint expectedVertex = context.ReadUInt32(MainTerrainVertexShaderSlot);
        uint expectedPixel = context.ReadUInt32(MainTerrainPixelShaderSlot);
        bool mainPass = expectedVertex != 0 && expectedPixel != 0 &&
            vertexShader == expectedVertex && pixelShader == expectedPixel;

        if (observation <= 8)
        {
            LogUtility.Info(
                $"[HardSoilC245] Boundary shaders: VS=0x{vertexShader:X8}/0x{expectedVertex:X8} " +
                $"PS=0x{pixelShader:X8}/0x{expectedPixel:X8} mainPass={mainPass}."
            );
        }

        // Another pass must capture its native value. If the game has already
        // overwritten c245, preserve that new value instead of restoring ours.
        if (!mainPass)
        {
            RestoreOwnedTint(context, ref current);
            context.CallOriginal();
            return;
        }

        ConstantValue original = ConstantValue.Read(context, device + C245Offset);
        if (!current.TintActive || original != Magenta)
        {
            current.Original = original;
        }

        // ReTiP copies the device float cache after the original tessellated
        // draw returns. Its snapshot reads the dirty mask independently of the
        // Xbox ALU packet flush, which has already run at this boundary.
        WriteConstant(context, device, Magenta);
        current.TintActive = true;
        ++current.Overrides;

        if (Interlocked.Increment(ref applied) <= 3)
        {
            LogUtility.Info(
                $"[HardSoilC245] Main terrain snapshot: device=0x{device:X8} " +
                $"VS=0x{vertexShader:X8} PS=0x{pixelShader:X8} " +
                $"original={original} replacement={Magenta}."
            );
        }

        context.CallOriginal();
    }

    /// <summary>Writes one constant and marks only its verified pixel float bank dirty.</summary>
    private static void WriteConstant(PatchContext context, uint device, ConstantValue value)
    {
        // Preflight both writes before either can change guest state.
        Span<byte> dirtyBytes = stackalloc byte[sizeof(ulong)];
        context.ReadBytes(device + PixelConstantDirtyOffset, dirtyBytes);
        ulong dirty = BinaryPrimitives.ReadUInt64BigEndian(dirtyBytes);
        context.ValidateWritableRange(device + C245Offset, 16);
        context.ValidateWritableRange(device + PixelConstantDirtyOffset, sizeof(ulong));

        value.Write(context, device + C245Offset);
        BinaryPrimitives.WriteUInt64BigEndian(dirtyBytes, dirty | C245DirtyMask);
        context.WriteBytes(device + PixelConstantDirtyOffset, dirtyBytes);
    }

    /// <summary>Restores our temporary value without undoing later native constant writes.</summary>
    private static void RestoreOwnedTint(PatchContext context, ref TerrainDrawState state)
    {
        if (!state.TintActive)
        {
            return;
        }

        if (ConstantValue.Read(context, state.Device + C245Offset) == Magenta)
        {
            WriteConstant(context, state.Device, state.Original);
        }

        state.TintActive = false;
    }

    #endregion

    #region Terrain Draw Observation Scope

    /// <summary>Restores before a changed-shader draw that may skip the tessellated state bank.</summary>
    private sealed class PatchHardSoilShaderTransition : Patch
    {
        public override uint Address => SetPendingShaders;

        /// <summary>Relinquishes the previous tint before flushing a draw's changed shaders.</summary>
        /// <param name="context">Synchronous shader-state flush on the active rendering thread.</param>
        public override void Execute(PatchContext context)
        {
            // All shader changes flush here before host capture. The main
            // tessellated boundary can reapply the tint afterward if needed.
            if (current.Active && current.TintActive && context.GetGpr(3) == current.Device)
            {
                RestoreOwnedTint(context, ref current);
            }

            context.CallOriginal();
        }
    }

    /// <summary>Bounds diagnostic writes to a synchronous terrain draw.</summary>
    private sealed class PatchHardSoilTerrainDraw : Patch
    {
        private long observed;

        public override uint Address => TerrainDraw;

        /// <summary>Observes entry, runs the original once, and restores diagnostic state on exit.</summary>
        /// <param name="context">Terrain draw invocation on its native rendering thread.</param>
        public override void Execute(PatchContext context)
        {
            long observation = Interlocked.Increment(ref observed);
            if (observation <= 3)
            {
                LogUtility.Info("[HardSoilC245] Terrain draw invoked (0x822F2150).");
            }

            // A nested draw must not inherit a previous draw's temporary color.
            TerrainDrawState previous = current;
            RestoreOwnedTint(context, ref previous);
            current = new TerrainDrawState
            {
                Active = true,
                Device = context.GetGuestAddress(7),
            };

            try
            {
                context.CallOriginal();
            }
            finally
            {
                try
                {
                    RestoreOwnedTint(context, ref current);
                    if (observation <= 3)
                    {
                        LogUtility.Info(
                            $"[HardSoilC245] Terrain draw completed: device=0x{current.Device:X8} " +
                            $"boundaries={current.Boundaries} overrides={current.Overrides}."
                        );
                    }
                }
                finally
                {
                    current = previous;
                }
            }
        }
    }

    #endregion
}
#endif
