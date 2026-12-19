using System.Runtime.InteropServices;

namespace VivaAP.Client.Interop;

/// <summary>
/// C ABI boundary used by managed guest-entry patches to invoke operations on the
/// current RexFabric hook callback.
/// </summary>
/// <remarks>
/// These imports are valid only while the VivaAP native bridge is initialized.
/// Invocation-specific operations additionally require the token and native
/// callback thread supplied to <c>PatchManager.Dispatch</c>.
/// </remarks>
internal static unsafe class NativePatchInterop
{
    #region Native Structures

    /// <summary>
    /// One managed patch registration copied by the native bridge during installation.
    /// </summary>
    /// <remarks>
    /// The native layout is two little-endian 32-bit host integers: identifier at
    /// offset 0 and retail guest address at offset 4, for a total size of 8 bytes.
    /// Pointers to this managed array are borrowed only for <see cref="Install"/>.
    /// </remarks>
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct Specification(uint id, uint address)
    {
        /// <summary>Stable identifier passed back to the managed dispatcher.</summary>
        internal readonly uint Id = id;

        /// <summary>Retail Xbox 360 guest virtual address to hook.</summary>
        internal readonly uint Address = address;
    }

    /// <summary>
    /// Request and result buffer for a verified integer-only guest function call.
    /// </summary>
    /// <remarks>
    /// Native layout is 80 bytes: address at 0, argument count at 4, eight host
    /// 64-bit argument slots at 8, and result at 72. Integer arguments are mapped
    /// by RexFabric to PowerPC r3 through r10; the result is guest r3. Guest
    /// addresses remain 32-bit even though register values are represented as
    /// <see cref="ulong"/>.
    /// </remarks>
    [StructLayout(LayoutKind.Sequential)]
    internal struct GuestCall
    {
        /// <summary>Retail guest function address.</summary>
        internal uint Address;

        /// <summary>Number of valid entries in <see cref="Arguments"/>; maximum 8.</summary>
        internal uint Count;

        /// <summary>Eight integer argument slots in PowerPC calling-convention order.</summary>
        internal fixed ulong Arguments[8];

        /// <summary>Result returned from guest r3 after the call.</summary>
        internal ulong Result;
    }

    #endregion

    #region Native Imports

    /// <summary>
    /// Installs one complete managed patch set as RexFabric guest entry hooks.
    /// </summary>
    /// <param name="dispatcher">
    /// Stable unmanaged callback receiving the specification identifier and a
    /// per-entry invocation token.
    /// </param>
    /// <param name="specifications">Borrowed array of unique identifiers and guest addresses.</param>
    /// <param name="count">Number of entries in <paramref name="specifications"/>.</param>
    /// <returns>
    /// Zero on complete success. A nonzero value means no patch set was activated;
    /// the native bridge either lacks a required host capability, rejected an
    /// identifier/address, or failed while rolling back hook registration.
    /// </returns>
    /// <remarks>
    /// The native side copies each specification and must retain no pointer to the
    /// array or dispatcher after shutdown. The static dispatcher function pointer
    /// remains valid for the loaded managed module's lifetime.
    /// </remarks>
    [DllImport(
        InteropConstants.NativeDLL,
        CallingConvention = CallingConvention.Cdecl,
        EntryPoint = "VivaApPatchInstall"
    )]
    internal static extern int Install(
        delegate* unmanaged[Cdecl]<uint, ulong, void> dispatcher,
        Specification* specifications,
        uint count
    );

    /// <summary>Performs one protocol operation for the current guest callback.</summary>
    /// <param name="invocation">
    /// Process-unique token supplied to the managed dispatcher. Tokens are not
    /// pointers and cannot be used from another callback thread or nesting level.
    /// </param>
    /// <param name="operation">Operation wire value defined by the patch protocol.</param>
    /// <param name="argument">Register number, guest address, or operation-specific value.</param>
    /// <param name="data">Borrowed input/output buffer for the duration of this call.</param>
    /// <param name="size">Exact required or bounded buffer size in bytes.</param>
    /// <returns>
    /// Zero on success; 1 for a stale/foreign token, 2 for an invalid duplicate
    /// outcome, 3 for an invalid operation/payload, and 4 for an inaccessible guest
    /// range.
    /// </returns>
    [DllImport(
        InteropConstants.NativeDLL,
        CallingConvention = CallingConvention.Cdecl,
        EntryPoint = "VivaApPatchAccess"
    )]
    internal static extern int Access(
        ulong invocation,
        uint operation,
        uint argument,
        void* data,
        uint size
    );

    /// <summary>
    /// Closes patch callback admission, unhooks the registered set, and waits for
    /// admitted callbacks to finish.
    /// </summary>
    [DllImport(
        InteropConstants.NativeDLL,
        CallingConvention = CallingConvention.Cdecl,
        EntryPoint = "VivaApPatchStop"
    )]
    internal static extern void Stop();

    /// <summary>Queries whether RexFabric currently permits a retail guest entry hook.</summary>
    /// <param name="guestAddress">Retail Xbox 360 guest virtual address.</param>
    /// <returns>Nonzero when the address is hookable; otherwise zero.</returns>
    [DllImport(
        InteropConstants.NativeDLL,
        CallingConvention = CallingConvention.Cdecl,
        EntryPoint = "VivaApPatchIsHookable"
    )]
    internal static extern int IsHookable(uint guestAddress);

    #endregion
}
