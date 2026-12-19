using System.Runtime.InteropServices;
using VivaAP.Client.Utils;

namespace VivaAP.Client.Interop;

/// <summary>One immutable observation copied from the native hook event queue.</summary>
/// <remarks>
/// The C ABI layout is 128 bytes with natural alignment. Guest values are captured
/// on the guest callback thread; this managed copy is later delivered on the
/// background dispatcher thread. All addresses in this structure are retail guest
/// addresses, and all numeric payloads are represented in host byte order by the
/// native marshaller.
/// </remarks>
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
internal struct HookEvent
{
    /// <summary>Module-local identifier returned by native registration.</summary>
    internal ulong HookId;

    /// <summary>Guest general-purpose register r3 at hook entry.</summary>
    internal ulong R3;

    /// <summary>Guest general-purpose register r4 at hook entry.</summary>
    internal ulong R4;

    /// <summary>Optional 64-bit value read at hook entry; zero when uncaptured.</summary>
    internal ulong KeyBefore;

    /// <summary>Reserved field; always zero because the key is entry-only.</summary>
    internal ulong KeyAfter;

    /// <summary>Retail guest address of the registered hook.</summary>
    internal uint Address;

    /// <summary>Optional watched 32-bit value captured before the original call.</summary>
    internal uint Before;

    /// <summary>Optional watched 32-bit value captured after the original call.</summary>
    internal uint After;

    /// <summary>Combination of values documented by <see cref="HookEventFlags"/>.</summary>
    internal uint Flags;

    /// <summary>
    /// Bounded entry-time C string. The native callback reads at most 68 source
    /// bytes into the 72-byte field and NUL-terminates the copy. The guest byte
    /// encoding is not established; the runtime's ANSI by-value-string
    /// marshalling is the managed contract.
    /// </summary>
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 72)]
    internal string Text;
}

/// <summary>
/// Which optional captures landed in a HookEvent (HookEvent.Flags bits).
/// </summary>
internal static class HookEventFlags
{
    /// <summary>The u32 Before/After pair at baseRegister + offset was sampled around the call.</summary>
    internal const uint Field = 1;

    /// <summary>
    /// KeyBefore holds the u64 read at keyBaseRegister + keyOffset on hook entry. KeyAfter is reserved
    /// and always 0: the captured record may be transient once the original call returns.
    /// </summary>
    internal const uint Key = 2;

    /// <summary>Text was read as a NUL-terminated C string at hook entry.</summary>
    internal const uint Text = 4;
}

/// <summary>Status values returned by native observation-hook registration.</summary>
internal enum HookRegistrationStatus
{
    Success = 0,
    InvalidConfiguration = 1,
    ApiUnavailable = 2,
    AddressNotHookable = 3,
    CapacityExhausted = 4,
    HostRejected = 5,
}

/// <summary>
/// Registers bounded native observations and dispatches their copied events to
/// managed observers.
/// </summary>
/// <remarks>
/// Native entry captures occur synchronously on the guest thread. Managed handlers
/// run later on a background task. The process permits at most 32 registrations,
/// while the native event queue provides 256 entries and may drop events rather
/// than blocking guest execution.
/// </remarks>
internal sealed class GameHooks : IDisposable
{
    #region Native Imports

    /// <summary>Registers one retail guest entry observation.</summary>
    /// <returns>
    /// 0 on success; 1 for invalid input, 2 for unavailable native/host state, 3
    /// for an unhookable address, 4 for capacity exhaustion, and 5 when RexFabric
    /// hook creation fails.
    /// </returns>
    [DllImport(
        InteropConstants.NativeDLL,
        CallingConvention = CallingConvention.Cdecl,
        EntryPoint = "VivaApHookRegister"
    )]
    private static extern int RegisterNative(
        uint address,
        uint fieldEnabled,
        uint fieldBaseRegister,
        uint fieldOffset,
        uint keyEnabled,
        uint keyBaseRegister,
        uint keyOffset,
        uint textEnabled,
        uint textBaseRegister,
        uint textOffset,
        out ulong id
    );

    /// <summary>Marks one registered native slot inactive and asks RexFabric to unhook it.</summary>
    /// <returns>Nonzero on host unhook success; zero for an absent/inactive slot or failure.</returns>
    [DllImport(
        InteropConstants.NativeDLL,
        CallingConvention = CallingConvention.Cdecl,
        EntryPoint = "VivaApHookUnregister"
    )]
    private static extern int UnregisterNative(ulong id);

    /// <summary>Removes and copies the oldest queued event.</summary>
    /// <returns>1 when an event was copied; otherwise 0.</returns>
    [DllImport(
        InteropConstants.NativeDLL,
        CallingConvention = CallingConvention.Cdecl,
        EntryPoint = "VivaApHookPoll"
    )]
    private static extern int PollNative(out HookEvent item);

    /// <summary>Returns and clears the native dropped-event counter.</summary>
    [DllImport(
        InteropConstants.NativeDLL,
        CallingConvention = CallingConvention.Cdecl,
        EntryPoint = "VivaApHookTakeDropped"
    )]
    private static extern ulong TakeDroppedNative();

    #endregion

    #region Managed State

    private readonly Dictionary<ulong, Action<HookEvent>> subscriptions = new();
    private readonly object gate = new();
    private readonly CancellationTokenSource cancellation = new();
    private readonly Task worker;

    #endregion

    #region Initialization and Shutdown

    /// <summary>Validates the mirrored ABI and starts the event dispatcher.</summary>
    internal GameHooks()
    {
        if (
            Marshal.SizeOf<HookEvent>() != 128
            || Marshal.OffsetOf<HookEvent>(nameof(HookEvent.R3)).ToInt32() != 8
            || Marshal.OffsetOf<HookEvent>(nameof(HookEvent.R4)).ToInt32() != 16
            || Marshal.OffsetOf<HookEvent>(nameof(HookEvent.KeyBefore)).ToInt32() != 24
            || Marshal.OffsetOf<HookEvent>(nameof(HookEvent.KeyAfter)).ToInt32() != 32
            || Marshal.OffsetOf<HookEvent>(nameof(HookEvent.Address)).ToInt32() != 40
            || Marshal.OffsetOf<HookEvent>(nameof(HookEvent.Before)).ToInt32() != 44
            || Marshal.OffsetOf<HookEvent>(nameof(HookEvent.After)).ToInt32() != 48
            || Marshal.OffsetOf<HookEvent>(nameof(HookEvent.Flags)).ToInt32() != 52
            || Marshal.OffsetOf<HookEvent>(nameof(HookEvent.Text)).ToInt32() != 56
        )
        {
            throw new InvalidOperationException("Hook event ABI mismatch.");
        }

        worker = Task.Run(DispatchAsync);
    }

    /// <summary>
    /// Cancels dispatch, waits for the worker, and unregisters all native hooks.
    /// </summary>
    public void Dispose()
    {
        cancellation.Cancel();
        worker.GetAwaiter().GetResult();

        lock (gate)
        {
            foreach (ulong id in subscriptions.Keys)
            {
                if (UnregisterNative(id) == 0)
                {
                    LogUtility.Warn($"Could not unregister hook {id}.");
                }
            }

            subscriptions.Clear();
        }

        cancellation.Dispose();
    }

    #endregion

    #region Hook Registration

    /// <summary>
    /// Hooks a guest function and watches the u32 at baseRegister + offset across the call.
    /// </summary>
    internal int Register(
        uint address,
        uint baseRegister,
        uint offset,
        Action<HookEvent> handler
    ) => Register(address, 1, baseRegister, offset, 0, 0, 0, 0, 0, 0, handler);

    /// <summary>
    /// Hooks a guest function with up to three synchronous captures, performed on the guest thread
    /// while arguments are live: a u32 watched before/after the call (<paramref name="fieldEnabled"/>,
    /// <paramref name="fieldBaseRegister"/> + <paramref name="fieldOffset"/>), a u64 sampled only at
    /// entry (<paramref name="keyEnabled"/>, <paramref name="keyBaseRegister"/> +
    /// <paramref name="keyOffset"/>), and a bounded NUL-terminated C string read at entry
    /// (<paramref name="textEnabled"/>, <paramref name="textBaseRegister"/> +
    /// <paramref name="textOffset"/>). See <see cref="HookEventFlags"/>.
    /// </summary>
    internal int Register(
        uint address,
        uint fieldEnabled,
        uint fieldBaseRegister,
        uint fieldOffset,
        uint keyEnabled,
        uint keyBaseRegister,
        uint keyOffset,
        uint textEnabled,
        uint textBaseRegister,
        uint textOffset,
        Action<HookEvent> handler
    )
    {
        lock (gate)
        {
            int status = RegisterNative(
                address,
                fieldEnabled,
                fieldBaseRegister,
                fieldOffset,
                keyEnabled,
                keyBaseRegister,
                keyOffset,
                textEnabled,
                textBaseRegister,
                textOffset,
                out ulong id
            );

            if (status == (int)HookRegistrationStatus.Success)
            {
                subscriptions.Add(id, handler);
            }

            return status;
        }
    }

    #endregion

    #region Managed Callbacks

    private async Task DispatchAsync()
    {
        try
        {
            while (true)
            {
                await Task.Delay(100, cancellation.Token).ConfigureAwait(false);

                while (!cancellation.IsCancellationRequested && PollNative(out HookEvent item) != 0)
                {
                    lock (gate)
                    {
                        if (subscriptions.TryGetValue(item.HookId, out var handler))
                        {
                            try
                            {
                                handler(item);
                            }
                            catch (Exception ex)
                            {
                                LogUtility.Error($"Hook observer failed: {ex.Message}");
                            }
                        }
                    }
                }

                ulong dropped = TakeDroppedNative();

                if (dropped != 0)
                {
                    LogUtility.Warn($"Dropped {dropped} hook observation(s).");
                }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            LogUtility.Error($"Hook dispatcher stopped: {ex.Message}");
        }
    }

    #endregion
}
