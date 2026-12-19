namespace VivaAP.Client.Patches;

/// <summary>Managed policy executed at one verified retail guest entry point.</summary>
/// <remarks>
/// A patch must select exactly one outcome: run the original function or replace
/// it. Any operation that can change guest state makes generic retry impossible.
/// </remarks>
internal abstract class Patch
{
    /// <summary>Retail guest address of the hooked entry point.</summary>
    public abstract uint Address { get; }

    /// <summary>Stable diagnostic name for the patch.</summary>
    public virtual string Name => GetType().Name;

    /// <summary>Runs managed policy synchronously on the guest callback thread.</summary>
    /// <param name="context">
    /// Stack-only access to the current invocation. The context cannot escape this
    /// method or any synchronous recovery method.
    /// </param>
    public abstract void Execute(PatchContext context);

    /// <summary>
    /// Supplies a conservative fallback when <see cref="Execute"/> fails before
    /// producing an execution outcome.
    /// </summary>
    /// <param name="context">The same active invocation passed to <see cref="Execute"/>.</param>
    /// <remarks>
    /// There is no universal rollback for guest side effects. Individual patches
    /// may override this method only with a verified denial or cleanup contract.
    /// The original function is never retried after it has started.
    /// </remarks>
    public virtual void OnFailure(PatchContext context)
    {
        if (context.OriginalStarted)
        {
            return;
        }

        if (context.HasSideEffects || context.OriginalSkipped)
        {
            Environment.FailFast($"{Name} failed after side effects without a recovery contract.");
        }

        context.CallOriginal();
    }
}

/// <summary>Verified integer-only retail guest function contract.</summary>
/// <param name="Address">32-bit retail guest function address.</param>
/// <param name="ArgumentCount">
/// Exact number of integer arguments mapped to PowerPC r3 through r10; maximum 8.
/// </param>
/// <remarks>
/// This contract does not expose floating-point, stack, continuation-PC, or
/// native-host-pointer arguments.
/// </remarks>
internal readonly record struct GuestFunction(uint Address, int ArgumentCount);
