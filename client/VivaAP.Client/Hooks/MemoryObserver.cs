using VivaAP.Client.Interop;
using VivaAP.Client.Utils;

namespace VivaAP.Client.Hooks;

internal abstract class MemoryObserver
{
    protected abstract string Name { get; }
    protected abstract uint Address { get; }

    internal void Register(GameHooks hooks)
    {
        int status = RegisterHook(hooks);

        if (status == (int)HookRegistrationStatus.Success)
        {
            LogUtility.Info($"{Name} observer registered at 0x{Address:X8}.");
        }
        else
        {
            LogUtility.Warn(
                $"{Name} observer registration failed at 0x{Address:X8}: {Describe(status)} (status {status})."
            );
        }
    }

    protected abstract int RegisterHook(GameHooks hooks);
    protected abstract void Observe(HookEvent item);

    private static string Describe(int status)
    {
        return (HookRegistrationStatus)status switch
        {
            HookRegistrationStatus.InvalidConfiguration => "invalid capture configuration",
            HookRegistrationStatus.ApiUnavailable => "hook API unavailable or shutting down",
            HookRegistrationStatus.AddressNotHookable => "address is not hookable",
            HookRegistrationStatus.CapacityExhausted => "hook capacity exhausted",
            HookRegistrationStatus.HostRejected => "RexFabric rejected the hook",
            _ => "unknown error",
        };
    }
}
