using VivaAP.Client.Patches;
using VivaAP.Client.Patches.Pester;
using VivaAP.Client.Interop;

internal static class OfflineAndRecoveryScenarios
{
    internal static void Run(Action<bool,string> check, Action<Action,string> reject)
    {
        PesterLaunch Launch(int option, string seed = "offline", string server = "server:38281", int? slot = 1) =>
            PesterLaunch.Read(server, seed, "Offline Player", slot, $"{{\"professor_pester\":{option}}}");
        var identity = new PesterSlot("server:38281", "offline", 2, 1);
        string directory = Path.Combine(AppContext.BaseDirectory, "offline-fixtures", Guid.NewGuid().ToString("N"));
        var disk = new PesterEntitlementStore(directory);
        foreach (var option in Enum.GetValues<ProfessorPesterOption>())
        {
            using var policy = new PesterPolicy(); policy.Initialize(Launch((int)option), disk);
            check(policy.Suppress == (option == ProfessorPesterOption.Disable), "offline initial mode");
        }
        check(PesterLaunch.Read("s", "seed", "slot", null, null).Option == ProfessorPesterOption.Disable, "legacy patch default");
        foreach (string invalid in new[] { "[]", "{\"professor_pester\":true}", "{\"professor_pester\":3}", "{\"professor_pester\":\"disable\"}" })
            reject(() => PesterLaunch.Read("s", "seed", "slot", null, invalid), "invalid local option accepted");
        var extensible = PesterLaunch.Read("s", "seed", "slot", null, "{\"future_option\":\"preserved\",\"professor_pester\":1}");
        check(extensible.ConfigurationHash == PesterLaunch.Read("s", "seed", "slot", null,
            "{\"professor_pester\":1,\"future_option\":\"preserved\"}").ConfigurationHash, "configuration ordering changed cache binding");
        using (var policy = new PesterPolicy())
        {
            policy.Initialize(Launch(1), disk);
            long lease = policy.Bind(identity, ProfessorPesterOption.Shuffle, []);
            policy.Observe(lease, [600]); policy.Observe(lease, [600]);
            check(policy.Suppress, "receipt did not activate");
        }
        using (var restarted = new PesterPolicy())
        {
            restarted.Initialize(Launch(1), disk);
            check(restarted.Suppress, "offline restart lost entitlement");
            restarted.Bind(identity, null, []);
            check(restarted.Suppress, "short history revoked durable entitlement");
            restarted.Bind(identity, ProfessorPesterOption.Vanilla, [600]);
            check(restarted.Suppress, "mismatch changed immutable local option");
        }
        foreach (var other in new[] { Launch(1, seed:"other"), Launch(1, server:"other"), Launch(1, slot:2), Launch(0) })
        {
            using var isolated = new PesterPolicy(); isolated.Initialize(other, disk);
            check(!isolated.Suppress, "cache leaked to another launch binding");
        }
        using (var changedTeam = new PesterPolicy())
        {
            changedTeam.Initialize(Launch(1), disk);
            changedTeam.Bind(identity with { Team = 3 }, ProfessorPesterOption.Shuffle, []);
            check(!changedTeam.Suppress, "different validated team inherited ownership");
        }
        using (var restarted = new PesterPolicy())
        { restarted.Initialize(Launch(1), disk); check(!restarted.Suppress, "old team cache restored after new team binding"); }
        var failing = new FailingStore(disk);
        using (var policy = new PesterPolicy())
        {
            policy.Initialize(Launch(1), failing);
            long lease = policy.Bind(identity, ProfessorPesterOption.Shuffle, []);
            policy.Observe(lease, [600]);
            check(policy.Suppress, "write failure revoked in-memory ownership");
            failing.Fail = false; policy.RetryPersistence();
        }
        using (var policy = new PesterPolicy())
        { policy.Initialize(Launch(1), disk); check(policy.Suppress, "persistence retry did not survive restart"); }
        string record = Directory.GetFiles(Path.Combine(directory, "vivaap", "entitlements"), "*.json").Single();
        File.WriteAllText(record + ".interrupted.tmp", "incomplete");
        using (var policy = new PesterPolicy())
        { policy.Initialize(Launch(1), disk); check(policy.Suppress, "orphan temporary file changed ownership"); }
        File.WriteAllText(record, "{\"corrupt\":true}");
        using (var policy = new PesterPolicy())
        {
            policy.Initialize(Launch(1), disk); check(!policy.Suppress, "corrupt cache granted ownership");
            policy.Bind(identity, ProfessorPesterOption.Shuffle, [600]);
            check(policy.Suppress, "reconciliation did not recover corrupt cache");
        }
        PesterPolicy.Current.Initialize(Launch(2));
        foreach (Patch patch in PesterNative.Create())
        {
            NativePatchInterop.Reset(patch.Address); NativePatchInterop.Gpr[4] = 403;
            NativePatchInterop.FailAccess = (operation, _) => operation is 1 or 5;
            patch.Execute(new PatchContext(1));
            check(NativePatchInterop.OriginalCalls == 1 && NativePatchInterop.Writes == 0, "read-only failure did not preserve original");
        }
        var pending = new Patch_PesterPending();
        NativePatchInterop.Reset(pending.Address); NativePatchInterop.Queue([403], true);
        NativePatchInterop.Put(NativePatchInterop.Node(0), 0);
        pending.Execute(new PatchContext(1));
        check(NativePatchInterop.Writes == 0 && NativePatchInterop.Freed.Count == 0 && NativePatchInterop.OriginalCalls == 0,
            "malformed topology was mutated or traversed by original");
        NativePatchInterop.Reset(pending.Address); NativePatchInterop.Queue([403], true);
        NativePatchInterop.FailAccess = (operation, _) => operation == 11;
        pending.Execute(new PatchContext(1));
        check(NativePatchInterop.Writes == 0 && NativePatchInterop.OriginalCalls == 1, "failed writable preflight mutated queue");
        NativePatchInterop.Reset(pending.Address); NativePatchInterop.Queue([403], true);
        NativePatchInterop.Put(NativePatchInterop.Node(0) + 0x1C, 0x50000);
        pending.Execute(new PatchContext(1));
        check(NativePatchInterop.Writes == 0 && NativePatchInterop.GuestCalls.Count == 0 && NativePatchInterop.OriginalCalls == 0,
            "invalid owned buffer reached native heap cleanup");
        for (int failure = 1; failure <= 4; ++failure)
        {
            NativePatchInterop.Reset(pending.Address); NativePatchInterop.Queue([403,391], true);
            NativePatchInterop.FailWrites.Add(failure);
            pending.Execute(new PatchContext(1));
            check(NativePatchInterop.QueueTags(true).SequenceEqual(new uint[] {403,391}) && NativePatchInterop.Freed.Count == 0 &&
                NativePatchInterop.OriginalCalls == 1, "reversible unlink was not rolled back");
        }
        // Catch the production primitive's integrity exception before its outer fatal boundary.
        NativePatchInterop.Reset(pending.Address); NativePatchInterop.Queue([403,391], true);
        NativePatchInterop.FailWrites.UnionWith([2,3]);
        bool integrity = false;
        try { Patch_PesterPending.Discard(new PatchContext(1), NativePatchInterop.Node(0)); }
        catch (PesterIntegrityException) { integrity = true; }
        check(integrity && NativePatchInterop.OriginalCalls == 0 && NativePatchInterop.GuestCalls.Count == 0, "integrity failure permitted unsafe continuation");
        foreach (uint failure in new uint[] {0x8220BEA0,0x82223DC0})
        {
            NativePatchInterop.Reset(pending.Address); NativePatchInterop.Queue([403,391], true);
            NativePatchInterop.FailGuestAfter = failure;
            pending.Execute(new PatchContext(1));
            check(NativePatchInterop.QueueTags(true).SequenceEqual(new uint[] {391}) && NativePatchInterop.OriginalCalls == 1,
                "uncertain heap cleanup reattached node or stopped safe continuation");
            int calls = NativePatchInterop.GuestCalls.Count; NativePatchInterop.State = 0;
            pending.Execute(new PatchContext(1));
            check(NativePatchInterop.GuestCalls.Count == calls, "uncertain destructor/free was retried");
        }
        var active = new Patch_PesterActive();
        NativePatchInterop.Reset(active.Address); NativePatchInterop.Queue([403,403], false);
        NativePatchInterop.KeepDepartureState = true;
        active.Execute(new PatchContext(1));
        check(NativePatchInterop.GuestCalls.Count == 2 && NativePatchInterop.OriginalCalls == 1, "nonconverging departure repeated actor in one update");
        NativePatchInterop.State = 0; active.Execute(new PatchContext(1));
        check(NativePatchInterop.GuestCalls.Count == 4, "departure did not retry on next update");
        var factory = new Patch_PesterCreation();
        NativePatchInterop.Reset(factory.Address); NativePatchInterop.Gpr[4] = NativePatchInterop.Node(0);
        NativePatchInterop.Put(NativePatchInterop.Node(0) + 0x14, 403);
        bool once = false;
        NativePatchInterop.FailAccess = (operation, _) => operation == 8 && !once && (once = true);
        factory.Execute(new PatchContext(1));
        check(NativePatchInterop.Gpr[3] == NativePatchInterop.Workspace && NativePatchInterop.OriginalCalls == 1, "result-register rollback failed");
        NativePatchInterop.Reset(factory.Address); NativePatchInterop.Gpr[4] = NativePatchInterop.Node(0);
        NativePatchInterop.Put(NativePatchInterop.Node(0) + 0x14, 403);
        int registers = 0, skips = 0;
        NativePatchInterop.FailAccess = (operation, _) => operation == 2 ? ++registers == 2 : operation == 8 && ++skips == 1;
        factory.Execute(new PatchContext(1));
        check(NativePatchInterop.OriginalCalls == 0 && NativePatchInterop.Gpr[3] == 0 && (NativePatchInterop.State & 2) != 0,
            "failed result rollback did not complete the still-valid synthetic return");
        var behaviour = new Patch_PesterBehaviour();
        NativePatchInterop.Reset(behaviour.Address); NativePatchInterop.Gpr[3] = NativePatchInterop.Node(0); NativePatchInterop.Gpr[4] = 5;
        NativePatchInterop.Put(NativePatchInterop.Node(0) + 0x14, 403);
        registers = 0; int originals = 0;
        NativePatchInterop.FailAccess = (operation, _) => operation == 2 ? ++registers == 2 : operation == 7 && ++originals == 1;
        behaviour.Execute(new PatchContext(1));
        check(NativePatchInterop.OriginalCalls == 1 && NativePatchInterop.Gpr[4] == 7,
            "failed behavior rollback did not preserve valid native departure");
        foreach (int option in new[] {0,1})
        {
            PesterPolicy.Current.Initialize(Launch(option));
            foreach (Patch patch in PesterNative.Create())
            {
                NativePatchInterop.Reset(patch.Address);
                NativePatchInterop.FailAccess = (operation, _) => operation is 1 or 5;
                patch.Execute(new PatchContext(1));
                check(NativePatchInterop.Reads == 0 && NativePatchInterop.OriginalCalls == 1, "inactive policy accessed guest memory");
            }
        }
    }
    private sealed class FailingStore(IPesterEntitlementStore real) : IPesterEntitlementStore
    {
        internal bool Fail = true;
        public PesterEntitlement? Load(PesterLaunch launch) => real.Load(launch);
        public void Save(PesterLaunch launch, PesterEntitlement entitlement)
        { if (Fail) throw new IOException("injected persistence failure"); real.Save(launch, entitlement); }
    }
}
