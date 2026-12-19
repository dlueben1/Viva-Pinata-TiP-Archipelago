using System.Buffers.Binary;
using VivaAP.Client.Interop;

namespace VivaAP.Client.Patches;

/// <summary>
/// Stack-only facade for one native guest-entry callback.
/// </summary>
/// <remarks>
/// The invocation token is valid only for the innermost callback on the native
/// thread that invoked managed code. This type cannot be boxed, retained by a
/// <c>Patch</c>, captured by a closure, or used after an async boundary.
/// Guest addresses are 32-bit Xbox 360 virtual addresses; native-host pointers
/// must never be passed through this surface.
/// </remarks>
internal readonly unsafe ref struct PatchContext(ulong invocation)
{
    #region Native Constants

    private enum PatchOperation : uint
    {
        ReadGeneralPurposeRegister = 1,
        WriteGeneralPurposeRegister = 2,
        ReadFloatingPointRegister = 3,
        WriteFloatingPointRegister = 4,
        ReadGuestMemory = 5,
        WriteGuestMemory = 6,
        RunOriginalFunction = 7,
        SelectReplacement = 8,
        CallGuestFunction = 9,
        ReadInvocationState = 10,
        CheckWritableGuestRange = 11,
    }

    [Flags]
    private enum InvocationState : uint
    {
        OriginalStarted = 1 << 0,
        ReplacementSelected = 1 << 1,
        GuestSideEffectsStarted = 1 << 2,
        OriginalCompleted = 1 << 3,
    }

    private enum AccessStatus
    {
        Success = 0,
        InvalidInvocation = 1,
        DuplicateOutcome = 2,
        InvalidOperationOrPayload = 3,
        InaccessibleGuestRange = 4,
    }

    #endregion

    #region Invocation State

    private static uint Register(int register)
    {
        return register is >= 0 and < 32
            ? (uint)register
            : throw new ArgumentOutOfRangeException(nameof(register));
    }

    private void Access(
        PatchOperation operation,
        uint argument = 0,
        void* data = null,
        uint size = 0
    )
    {
        int result = NativePatchInterop.Access(
            invocation,
            (uint)operation,
            argument,
            data,
            size
        );

        if (result != (int)AccessStatus.Success)
        {
            throw new InvalidOperationException(
                $"Native patch operation {operation} failed ({result})."
            );
        }
    }

    private InvocationState State
    {
        get
        {
            uint value = 0;
            Access(
                PatchOperation.ReadInvocationState,
                data: &value,
                size: (uint)sizeof(uint)
            );
            return (InvocationState)value;
        }
    }

    /// <summary>Whether this callback has entered the original guest function.</summary>
    public bool OriginalStarted => (State & InvocationState.OriginalStarted) != 0;

    /// <summary>Whether this callback selected the replacement/no-original outcome.</summary>
    public bool OriginalSkipped => (State & InvocationState.ReplacementSelected) != 0;

    /// <summary>
    /// Whether an operation capable of guest-side effects has started. A failed
    /// operation may still set this flag.
    /// </summary>
    public bool HasSideEffects => (State & InvocationState.GuestSideEffectsStarted) != 0;

    /// <summary>Whether original or replacement execution has been selected.</summary>
    public bool HasOutcome =>
        (State & (InvocationState.OriginalStarted | InvocationState.ReplacementSelected)) != 0;

    #endregion

    #region Guest Register Access

    /// <summary>Reads one PowerPC 64-bit general-purpose register value.</summary>
    public ulong GetGpr(int register)
    {
        ulong value = 0;
        Access(
            PatchOperation.ReadGeneralPurposeRegister,
            Register(register),
            &value,
            (uint)sizeof(ulong)
        );
        return value;
    }

    /// <summary>Writes one PowerPC general-purpose register on the current hook.</summary>
    /// <remarks>This operation can change guest-observable state and is never retryable.</remarks>
    public void SetGpr(int register, ulong value)
    {
        Access(
            PatchOperation.WriteGeneralPurposeRegister,
            Register(register),
            &value,
            (uint)sizeof(ulong)
        );
    }

    /// <summary>Reads one PowerPC 64-bit floating-point register value.</summary>
    public double GetFpr(int register)
    {
        double value = 0;
        Access(
            PatchOperation.ReadFloatingPointRegister,
            Register(register),
            &value,
            (uint)sizeof(double)
        );
        return value;
    }

    /// <summary>Writes one PowerPC floating-point register on the current hook.</summary>
    /// <remarks>This operation can change guest-observable state and is never retryable.</remarks>
    public void SetFpr(int register, double value)
    {
        Access(
            PatchOperation.WriteFloatingPointRegister,
            Register(register),
            &value,
            (uint)sizeof(double)
        );
    }

    /// <summary>Converts a guest-register value to a validated 32-bit guest address.</summary>
    public uint GetGuestAddress(int register) => GuestAddress(GetGpr(register));

    /// <summary>Converts a 64-bit register value to a non-null, 32-bit guest address.</summary>
    public static uint GuestAddress(ulong value)
    {
        return value is >= 0x10000 and <= uint.MaxValue
            ? (uint)value
            : throw new InvalidOperationException("Invalid 32-bit guest address.");
    }

    /// <summary>Adds a guest offset while rejecting 32-bit address wraparound.</summary>
    public static uint Add(uint address, uint offset) => checked(address + offset);

    #endregion

    #region Guest Memory Access

    /// <summary>Copies raw guest bytes to <paramref name="destination"/>.</summary>
    /// <remarks>
    /// No endian conversion is performed. Integer helpers in this type interpret
    /// multi-byte values using the retail guest's big-endian byte order. One
    /// operation accepts at most 65,536 bytes and requires a contiguous mapped
    /// range at or above guest address 0x10000.
    /// </remarks>
    public void ReadBytes(uint guestAddress, Span<byte> destination)
    {
        if (destination.IsEmpty)
        {
            return;
        }

        fixed (byte* data = destination)
        {
            Access(
                PatchOperation.ReadGuestMemory,
                guestAddress,
                data,
                checked((uint)destination.Length)
            );
        }
    }

    /// <summary>
    /// Attempts a raw guest read without treating an inaccessible range as an exception.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> on success, or <see langword="false"/> when the native
    /// side cannot validate or map the complete guest range.
    /// </returns>
    public bool TryReadBytes(uint guestAddress, Span<byte> destination)
    {
        if (destination.IsEmpty)
        {
            return true;
        }

        int result;
        fixed (byte* data = destination)
        {
            result = NativePatchInterop.Access(
                invocation,
                (uint)PatchOperation.ReadGuestMemory,
                guestAddress,
                data,
                checked((uint)destination.Length)
            );
        }

        if (
            result != (int)AccessStatus.Success
            && result != (int)AccessStatus.InaccessibleGuestRange
        )
        {
            throw new InvalidOperationException($"Native patch read failed ({result}).");
        }

        return result == (int)AccessStatus.Success;
    }

    /// <summary>Copies raw host bytes into writable guest memory.</summary>
    /// <remarks>
    /// Executable guest ranges are rejected. This operation marks side effects as
    /// started before the copy and must never be retried after an uncertain result.
    /// </remarks>
    public void WriteBytes(uint guestAddress, ReadOnlySpan<byte> source)
    {
        if (source.IsEmpty)
        {
            return;
        }

        fixed (byte* data = source)
        {
            Access(
                PatchOperation.WriteGuestMemory,
                guestAddress,
                data,
                checked((uint)source.Length)
            );
        }
    }

    /// <summary>Reads one big-endian 32-bit guest value.</summary>
    public uint ReadUInt32(uint guestAddress)
    {
        Span<byte> bytes = stackalloc byte[sizeof(uint)];
        ReadBytes(guestAddress, bytes);
        return BinaryPrimitives.ReadUInt32BigEndian(bytes);
    }

    /// <summary>Attempts to read one big-endian 32-bit guest value.</summary>
    public bool TryReadUInt32(uint guestAddress, out uint value)
    {
        byte* bytes = stackalloc byte[sizeof(uint)];
        int result = NativePatchInterop.Access(
            invocation,
            (uint)PatchOperation.ReadGuestMemory,
            guestAddress,
            bytes,
            (uint)sizeof(uint)
        );

        value = result == (int)AccessStatus.Success
            ? BinaryPrimitives.ReadUInt32BigEndian(
                new ReadOnlySpan<byte>(bytes, sizeof(uint))
            )
            : 0;

        if (
            result != (int)AccessStatus.Success
            && result != (int)AccessStatus.InaccessibleGuestRange
        )
        {
            throw new InvalidOperationException($"Native patch read failed ({result}).");
        }

        return result == (int)AccessStatus.Success;
    }

    /// <summary>Writes one value in big-endian guest byte order.</summary>
    public void WriteUInt32(uint guestAddress, uint value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        WriteBytes(guestAddress, bytes);
    }

    /// <summary>
    /// Validates that one complete guest range is currently readable and writable.
    /// </summary>
    /// <remarks>
    /// This is an advisory preflight, not a durable reservation. It rejects
    /// executable-only memory and never writes guest state.
    /// </remarks>
    public void ValidateWritableRange(uint guestAddress, uint size)
    {
        Access(
            PatchOperation.CheckWritableGuestRange,
            guestAddress,
            size: size
        );
    }

    /// <summary>Reads one big-endian 32-bit guest pointer.</summary>
    public uint ReadPointer(uint guestAddress) => GuestAddress(ReadUInt32(guestAddress));

    #endregion

    #region Guest Function Invocation

    /// <summary>Runs the original guest function exactly once.</summary>
    /// <remarks>
    /// If the call does not return normally, recovery must not retry it because
    /// guest effects may already have occurred.
    /// </remarks>
    public void CallOriginal()
    {
        Access(PatchOperation.RunOriginalFunction);
    }

    /// <summary>Selects replacement execution and suppresses the original function.</summary>
    public void SkipOriginal()
    {
        Access(PatchOperation.SelectReplacement);
    }

    /// <summary>Calls a verified integer-only guest function through RexFabric.</summary>
    /// <param name="function">Verified retail address and argument count.</param>
    /// <param name="arguments">
    /// At most eight host 64-bit values, mapped to PowerPC integer registers r3-r10.
    /// </param>
    /// <returns>The guest function's r3 value.</returns>
    /// <remarks>
    /// A guest call is treated as side-effecting before RexFabric enters guest
    /// code. If native interop reports failure or the call throws after entry, it
    /// must not be retried unless the function's verified contract supplies a
    /// separate recovery mechanism.
    /// </remarks>
    public ulong CallGuest(GuestFunction function, ReadOnlySpan<ulong> arguments)
    {
        if (arguments.Length != function.ArgumentCount || arguments.Length > 8)
        {
            throw new ArgumentException("Arguments must match the verified guest integer contract.");
        }

        NativePatchInterop.GuestCall call = default;
        call.Address = function.Address;
        call.Count = (uint)arguments.Length;

        for (int i = 0; i < arguments.Length; ++i)
        {
            call.Arguments[i] = arguments[i];
        }

        Access(
            PatchOperation.CallGuestFunction,
            data: &call,
            size: (uint)sizeof(NativePatchInterop.GuestCall)
        );
        return call.Result;
    }

    #endregion
}
