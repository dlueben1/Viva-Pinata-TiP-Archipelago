using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Collections.Frozen;
using VivaAP.Client.Interop;
using VivaAP.Client.Utils;

namespace VivaAP.Client.Patches;

/// <summary>
/// Registers managed guest-entry patches and dispatches native callbacks into them.
/// </summary>
/// <remarks>
/// Registration is process-wide and one-shot until shutdown. Native callback
/// admission is closed synchronously by <see cref="Stop"/> before the managed
/// dispatcher or patch registry is released.
/// </remarks>
internal static unsafe class PatchManager
{
    #region Registration

    private static FrozenDictionary<uint, Patch> patches = FrozenDictionary<uint, Patch>.Empty;
    private static long lastWarning;
    private static bool installed;

    /// <summary>Validates dependencies and installs the complete managed patch set.</summary>
    /// <param name="registrations">Patch entries, identified and selected by guest address.</param>
    /// <param name="dependencies">Verified guest calls required by the registered policies.</param>
    /// <remarks>
    /// The specification array is pinned only for the native install call. The
    /// bridge copies each value before returning; it retains the static unmanaged
    /// dispatcher function pointer for the active registration lifetime.
    /// </remarks>
    internal static void Start(Patch[] registrations, ReadOnlySpan<GuestFunction> dependencies)
    {
        if (installed)
        {
            throw new InvalidOperationException("Patches already registered.");
        }

        foreach (var function in dependencies)
        {
            if (NativePatchInterop.IsHookable(function.Address) == 0)
            {
                throw new InvalidOperationException($"Required guest function {function.Address:X8} is unavailable; no patches activated.");
            }
        }

        // Guest entry address is the stable identifier used by the native callback.
        patches = registrations.ToFrozenDictionary(patch => patch.Address);
        var specifications = new NativePatchInterop.Specification[registrations.Length];

        for (int i = 0; i < registrations.Length; ++i)
        {
            specifications[i] = new(registrations[i].Address, registrations[i].Address);
        }

        fixed (NativePatchInterop.Specification* data = specifications)
        {
            int result = NativePatchInterop.Install(&Dispatch, data, (uint)specifications.Length);

            if (result != 0)
            {
                throw new InvalidOperationException(
                    $"Complete managed patch set could not be installed ({result}); no patches activated."
                );
            }
        }

        installed = true;
        LogUtility.Info($"Activated {patches.Count} managed entry patches.");
    }

    /// <summary>Closes and drains native patch admission before releasing managed state.</summary>
    internal static void Stop()
    {
        // No native callback can enter the dispatcher after this synchronous return.
        NativePatchInterop.Stop();
        installed = false;
        patches = FrozenDictionary<uint, Patch>.Empty;
    }

    #endregion

    #region Managed Callback

    /// <summary>
    /// Unmanaged entry point invoked synchronously from a RexFabric guest hook.
    /// </summary>
    /// <param name="id">Specification identifier selected at native registration.</param>
    /// <param name="invocation">
    /// Opaque token valid only on this native thread and nesting level.
    /// </param>
    /// <remarks>
    /// Exceptions must not escape into the C callback. If managed policy or its
    /// verified recovery cannot produce a safe outcome, the process fails fast
    /// rather than allowing the native bridge to continue with uncertain guest state.
    /// </remarks>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Dispatch(uint id, ulong invocation)
    {
        try
        {
            var context = new PatchContext(invocation);

            if (!patches.TryGetValue(id, out var patch))
            {
                Environment.FailFast("Unknown native patch identifier.");
            }

            try
            {
                patch.Execute(context);

                if (!context.HasOutcome)
                {
                    throw new InvalidOperationException("Patch returned without an execution outcome.");
                }
            }
            catch (Exception ex)
            {
                Warn(patch.Name, ex);
                patch.OnFailure(context);

                if (!context.HasOutcome)
                {
                    Environment.FailFast($"{patch.Name} recovery supplied no outcome.");
                }
            }
        }
        catch (Exception ex)
        {
            Environment.FailFast(
                "Managed patch recovery failed; guest state cannot be safely resumed.",
                ex
            );
        }
    }

    #endregion

    #region Error Handling

    private static void Warn(string name, Exception error)
    {
        long now = Environment.TickCount64;
        long previous = Volatile.Read(ref lastWarning);

        if (
            now - previous < 5000
            || Interlocked.CompareExchange(ref lastWarning, now, previous) != previous
        )
        {
            return;
        }

        try
        {
            LogUtility.Warn($"Managed patch {name}: {error.Message}");
        }
        catch
        {
            // Logging cannot alter the patch's required recovery decision.
        }
    }

    #endregion
}
