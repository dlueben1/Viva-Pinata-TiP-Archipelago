using VivaAP.Client.Patches.Pester;
using Xunit;

// Production policies and the simulated interop keep process-wide static state, so the whole
// assembly runs one test at a time. Each test still initializes the state it depends on rather
// than relying on a particular execution order.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace VivaAP.RegressionTests;

// Shared launch/slot identities for the Pester policy and receipt tests. A launch binding is
// only accepted when the server, seed and slot agree, so the helpers keep those consistent.
internal static class PesterFixtures
{
    internal const string Server = "test-server";
    internal const long ScareAwayItem = PesterPolicy.ScareAwayItem;

    // The optional configuration text mirrors the session.json block the launcher forwards.
    internal static PesterLaunch Launch(string? configuration = null, string seed = "test",
        string slotName = "Test", int? expectedSlot = 1, string server = Server) =>
        PesterLaunch.Read(server, seed, slotName, expectedSlot, configuration);

    internal static PesterSlot Slot(string seed = "test", int slot = 1, int team = 0) =>
        new(Server, seed, team, slot);

    internal static string LocalConfiguration(ProfessorPesterOption option) =>
        $"{{\"professor_pester\":{(int)option}}}";

    // Reproduces a local startup for the gameplay patches: the shared policy that every Pester
    // patch consults is initialized from the installed patch configuration, optionally already
    // holding a validated receipt.
    internal static void ConfigureCurrentPolicy(ProfessorPesterOption option, bool ownsScareAway = false,
        string seed = "patch-test")
    {
        PesterPolicy.Current.Initialize(
            Launch(LocalConfiguration(option), seed: seed, expectedSlot: null));
        if (!ownsScareAway) return;
        long lease = PesterPolicy.Current.Bind(Slot(seed), option, [ScareAwayItem]);
        PesterPolicy.Current.Observe(lease, [ScareAwayItem]);
    }
}

// Isolated on-disk fixture root per test, under the test output directory so the store's
// relative user-data layout matches the deployed client.
internal sealed class TemporaryDirectory : IDisposable
{
    internal string Root { get; }

    internal TemporaryDirectory(string category)
    {
        Root = System.IO.Path.Combine(AppContext.BaseDirectory, category, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); }
        catch (IOException) { /* Leftover fixture files never affect another test. */ }
    }
}
