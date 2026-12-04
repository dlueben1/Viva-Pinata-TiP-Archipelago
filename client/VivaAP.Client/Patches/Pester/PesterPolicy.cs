using VivaAP.Client.Utils;

namespace VivaAP.Client.Patches.Pester;

internal enum ProfessorPesterOption { Vanilla, Shuffle, Disable }
internal readonly record struct PesterSlot(string Server, string Seed, int Team, int Slot);

internal sealed class PesterPolicy : IDisposable
{
    internal const long ScareAwayItem = 600;
    internal static readonly PesterPolicy Current = new();
    private sealed record State(ProfessorPesterOption Option, PesterSlot? Identity, bool Owned, long Lease)
    {
        internal bool Suppress => Option == ProfessorPesterOption.Disable || Option == ProfessorPesterOption.Shuffle && Owned;
    }
    private readonly object gate = new();
    private State state = new(ProfessorPesterOption.Disable, null, false, 0);
    private PesterLaunch? launch;
    private IPesterEntitlementStore? store;
    private Timer? retry;
    private bool dirty, disposed;
    private long nextLease;
    internal bool Suppress => Volatile.Read(ref state).Suppress;

    internal void Initialize(PesterLaunch configuration, IPesterEntitlementStore? persistence = null)
    {
        lock (gate)
        {
            retry?.Dispose(); retry = null; dirty = false; disposed = false;
            launch = configuration; store = persistence;
            PesterEntitlement? cached = null;
            try { cached = persistence?.Load(configuration); }
            catch (Exception ex) { Log($"Local ownership cache unavailable; using unowned state until AP reconciliation: {ex.Message}"); }
            if (cached != null && !configuration.Accepts(cached.Identity)) cached = null;
            Volatile.Write(ref state, new(configuration.Option, cached?.Identity, cached?.Owned ?? false, ++nextLease));
            Log($"Local option={configuration.Option.ToString().ToLowerInvariant()} suppression={state.Suppress} " +
                $"cachedOwnership={state.Owned}; offline garden entry available.");
        }
    }

    // Absence of server data is not a new local configuration. Validate fields only
    // when present, keeping the immutable patch selection on any mismatch.
    internal static ProfessorPesterOption? ReadOption(IReadOnlyDictionary<string, object>? slotData)
    {
        if (slotData == null || !slotData.TryGetValue("professor_pester", out object? raw)) return null;
        long value = raw switch
        {
            int n => n, long n => n, short n => n, byte n => n,
            _ => throw new InvalidDataException("Invalid professor_pester slot option; expected integer 0, 1 or 2.")
        };
        return value is >= 0 and <= 2 ? (ProfessorPesterOption)value :
            throw new InvalidDataException($"Unsupported professor_pester slot option: {value}.");
    }

    internal long Bind(PesterSlot slot, ProfessorPesterOption? serverOption, IEnumerable<long> history)
    {
        bool owns = history.Contains(ScareAwayItem);
        long lease;
        lock (gate)
        {
            if (launch == null || !launch.Accepts(slot)) throw new InvalidDataException("Pester receipt session does not match the launch patch.");
            var previous = state;
            if (serverOption != null && serverOption != previous.Option)
                Log($"CONFIGURATION MISMATCH: patch professor_pester={previous.Option}, server={serverOption}. " +
                    "Keeping the patch policy; install the correct patch for this slot.");
            if (previous.Identity == slot) owns |= previous.Owned;
            else if (previous.Identity != null)
                Log("Validated AP team/slot differs from the cached identity; unrelated cached ownership discarded.");
            lease = ++nextLease;
            Volatile.Write(ref state, new(previous.Option, slot, owns, lease));
            dirty |= previous.Identity != slot || previous.Owned != owns;
            Log($"AP ownership reconciled: seed={slot.Seed} team={slot.Team} slot={slot.Slot} owned={owns} suppression={state.Suppress}.");
        }
        RetryPersistence();
        return lease;
    }

    internal void Observe(long lease, IEnumerable<long> history)
    {
        if (!history.Contains(ScareAwayItem)) return;
        lock (gate)
        {
            var previous = state;
            if (disposed || previous.Lease != lease || previous.Identity == null || previous.Owned) return;
            var next = previous with { Owned = true };
            Volatile.Write(ref state, next);
            dirty = true;
            if (previous.Suppress != next.Suppress)
                Log("Scare Away Prof. Pester received/reconciled: suppression=True; cleanup will run on the gameplay thread.");
        }
        RetryPersistence();
    }

    // Never invoked by a gameplay patch. State is published before any disk I/O;
    // readers remain lock-free and failed writes retain ownership in memory.
    internal void RetryPersistence()
    {
        lock (gate)
        {
            if (disposed || !dirty || store == null || launch == null || state.Identity == null) return;
            try
            {
                store.Save(launch, new(state.Identity.Value, state.Owned));
                dirty = false; retry?.Dispose(); retry = null;
            }
            catch (Exception ex)
            {
                if (retry == null) Log($"Could not persist Pester ownership; keeping in-memory state and retrying every 5s: {ex.Message}");
                retry ??= new Timer(_ => RetryPersistence(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
            }
        }
    }

    public void Dispose()
    {
        lock (gate) { RetryPersistence(); disposed = true; retry?.Dispose(); retry = null; }
    }

    internal static void Log(string message)
    {
        try { LogUtility.Info($"[Pester] {message}"); }
        catch { /* Diagnostics must not affect policy or guest execution. */ }
    }
}
