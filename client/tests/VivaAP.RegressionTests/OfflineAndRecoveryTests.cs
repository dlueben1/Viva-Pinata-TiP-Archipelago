using VivaAP.Client.Patches;
using VivaAP.Client.Patches.Pester;
using VivaAP.Client.Interop;
using Xunit;

namespace VivaAP.RegressionTests;

// Offline startup behaviour plus recovery: the durable local entitlement cache, and what the
// Pester cleanup patches do when the native bridge fails halfway through an operation.
public class OfflineAndRecoveryTests
{
    private const string OfflineServer = "server:38281";
    private const string OfflinePlayer = "Offline Player";
    private const string OfflineSeed = "offline";
    private const long ScareAwayItem = PesterPolicy.ScareAwayItem;
    private const uint ListDestructCall = 0x8220BEA0, FreeCall = 0x82223DC0;

    private static ProfessorPesterOption Option(string name) => Enum.Parse<ProfessorPesterOption>(name);

    private static PesterLaunch OfflineLaunch(ProfessorPesterOption option, string seed = OfflineSeed,
        string server = OfflineServer, int? expectedSlot = 1) =>
        PesterLaunch.Read(server, seed, OfflinePlayer, expectedSlot, PesterFixtures.LocalConfiguration(option));

    private static PesterSlot ValidatedIdentity(string seed = OfflineSeed, int team = 2, int slot = 1) =>
        new(OfflineServer, seed, team, slot);

    #region Offline startup and the durable entitlement cache

    [Theory]
    [InlineData("Vanilla")]
    [InlineData("Shuffle")]
    [InlineData("Disable")]
    public void OfflineStartupAppliesTheInstalledOptionWithoutGrantingOwnership(string optionName)
    {
        using var fixture = new TemporaryDirectory("offline-fixtures");
        using var policy = new PesterPolicy();
        policy.Initialize(OfflineLaunch(Option(optionName)), new PesterEntitlementStore(fixture.Root));

        Assert.Equal(Option(optionName) == ProfessorPesterOption.Disable, policy.Suppress);
    }

    [Fact]
    public void OwnedReceiptIsPersistedAndRestoredAfterARestart()
    {
        using var fixture = new TemporaryDirectory("offline-fixtures");
        var disk = new PesterEntitlementStore(fixture.Root);
        using (var policy = new PesterPolicy())
        {
            policy.Initialize(OfflineLaunch(ProfessorPesterOption.Shuffle), disk);
            long lease = policy.Bind(ValidatedIdentity(), ProfessorPesterOption.Shuffle, []);
            policy.Observe(lease, [ScareAwayItem]);
            policy.Observe(lease, [ScareAwayItem]);
            Assert.True(policy.Suppress);
        }

        using var restarted = new PesterPolicy();
        restarted.Initialize(OfflineLaunch(ProfessorPesterOption.Shuffle), disk);
        Assert.True(restarted.Suppress);
    }

    [Fact]
    public void ReconciledHistoryCannotRevokeADurableEntitlement()
    {
        using var fixture = new TemporaryDirectory("offline-fixtures");
        var disk = new PesterEntitlementStore(fixture.Root);
        PersistOwnedReceipt(disk);

        using var restarted = new PesterPolicy();
        restarted.Initialize(OfflineLaunch(ProfessorPesterOption.Shuffle), disk);
        Assert.True(restarted.Suppress);

        // A short replay, and a slot whose server option disagrees, both keep the local option.
        restarted.Bind(ValidatedIdentity(), null, []);
        Assert.True(restarted.Suppress);
        restarted.Bind(ValidatedIdentity(), ProfessorPesterOption.Vanilla, [ScareAwayItem]);
        Assert.True(restarted.Suppress);
    }

    [Theory]
    [InlineData("other-seed", OfflineServer, 1, "Shuffle")]
    [InlineData(OfflineSeed, "other-server", 1, "Shuffle")]
    [InlineData(OfflineSeed, OfflineServer, 2, "Shuffle")]
    [InlineData(OfflineSeed, OfflineServer, 1, "Vanilla")]
    public void CachedEntitlementIsNeverSharedWithADifferentLaunchBinding(
        string seed, string server, int expectedSlot, string optionName)
    {
        using var fixture = new TemporaryDirectory("offline-fixtures");
        var disk = new PesterEntitlementStore(fixture.Root);
        PersistOwnedReceipt(disk);

        using var isolated = new PesterPolicy();
        isolated.Initialize(OfflineLaunch(Option(optionName), seed, server, expectedSlot), disk);
        Assert.False(isolated.Suppress);
    }

    [Fact]
    public void CachedOwnershipIsNotInheritedByADifferentArchipelagoTeam()
    {
        using var fixture = new TemporaryDirectory("offline-fixtures");
        var disk = new PesterEntitlementStore(fixture.Root);
        PersistOwnedReceipt(disk);

        using (var changedTeam = new PesterPolicy())
        {
            changedTeam.Initialize(OfflineLaunch(ProfessorPesterOption.Shuffle), disk);
            changedTeam.Bind(ValidatedIdentity(team: 3), ProfessorPesterOption.Shuffle, []);
            Assert.False(changedTeam.Suppress);
        }

        using var restarted = new PesterPolicy();
        restarted.Initialize(OfflineLaunch(ProfessorPesterOption.Shuffle), disk);
        Assert.False(restarted.Suppress);
    }

    [Fact]
    public void FailedPersistenceKeepsOwnershipAndIsRetriedToDisk()
    {
        using var fixture = new TemporaryDirectory("offline-fixtures");
        var disk = new PesterEntitlementStore(fixture.Root);
        var failingDisk = new FailingEntitlementStore(disk);

        using (var policy = new PesterPolicy())
        {
            policy.Initialize(OfflineLaunch(ProfessorPesterOption.Shuffle), failingDisk);
            long lease = policy.Bind(ValidatedIdentity(), ProfessorPesterOption.Shuffle, []);
            policy.Observe(lease, [ScareAwayItem]);
            Assert.True(policy.Suppress);

            failingDisk.RejectWrites = false;
            policy.RetryPersistence();
        }

        using var restarted = new PesterPolicy();
        restarted.Initialize(OfflineLaunch(ProfessorPesterOption.Shuffle), disk);
        Assert.True(restarted.Suppress);
    }

    [Fact]
    public void OrphanedTemporaryRecordDoesNotChangeCachedOwnership()
    {
        using var fixture = new TemporaryDirectory("offline-fixtures");
        var disk = new PesterEntitlementStore(fixture.Root);
        PersistOwnedReceipt(disk);
        string record = Directory.GetFiles(Path.Combine(fixture.Root, "vivaap", "entitlements"), "*.json").Single();
        File.WriteAllText(record + ".interrupted.tmp", "incomplete");

        using var restarted = new PesterPolicy();
        restarted.Initialize(OfflineLaunch(ProfessorPesterOption.Shuffle), disk);
        Assert.True(restarted.Suppress);
    }

    [Fact]
    public void CorruptCacheGrantsNothingUntilReconciliationRecoversIt()
    {
        using var fixture = new TemporaryDirectory("offline-fixtures");
        var disk = new PesterEntitlementStore(fixture.Root);
        PersistOwnedReceipt(disk);
        string record = Directory.GetFiles(Path.Combine(fixture.Root, "vivaap", "entitlements"), "*.json").Single();
        File.WriteAllText(record, """{"corrupt":true}""");

        using var policy = new PesterPolicy();
        policy.Initialize(OfflineLaunch(ProfessorPesterOption.Shuffle), disk);
        Assert.False(policy.Suppress);

        policy.Bind(ValidatedIdentity(), ProfessorPesterOption.Shuffle, [ScareAwayItem]);
        Assert.True(policy.Suppress);
    }

    // Creates the on-disk state a completed AP reconciliation would leave behind.
    private static void PersistOwnedReceipt(PesterEntitlementStore disk)
    {
        using var policy = new PesterPolicy();
        policy.Initialize(OfflineLaunch(ProfessorPesterOption.Shuffle), disk);
        long lease = policy.Bind(ValidatedIdentity(), ProfessorPesterOption.Shuffle, []);
        policy.Observe(lease, [ScareAwayItem]);
    }

    private sealed class FailingEntitlementStore(PesterEntitlementStore real) : IPesterEntitlementStore
    {
        internal bool RejectWrites = true;

        public PesterEntitlement? Load(PesterLaunch launch) => real.Load(launch);

        public void Save(PesterLaunch launch, PesterEntitlement entitlement)
        {
            if (RejectWrites) throw new IOException("injected persistence failure");
            real.Save(launch, entitlement);
        }
    }

    #endregion

    #region Native cleanup recovery

    private static Patch_PesterPending ArmPendingCleanup(uint[] queuedTags)
    {
        PesterFixtures.ConfigureCurrentPolicy(ProfessorPesterOption.Disable);
        var cleanup = new Patch_PesterPending();
        NativePatchInterop.Reset(cleanup.Address);
        NativePatchInterop.Queue(queuedTags, pending: true);
        return cleanup;
    }

    [Fact]
    public void ReadOnlyBridgeFailureStillRunsTheOriginal()
    {
        PesterFixtures.ConfigureCurrentPolicy(ProfessorPesterOption.Disable);

        foreach (Patch patch in PesterNative.Create())
        {
            NativePatchInterop.Reset(patch.Address);
            NativePatchInterop.Gpr[4] = PesterNative.Tag;
            NativePatchInterop.FailAccess = (operation, _) => operation is 1 or 5;

            patch.Execute(new PatchContext(1));

            Assert.Equal(1, NativePatchInterop.OriginalCalls);
            Assert.Equal(0, NativePatchInterop.Writes);
        }
    }

    [Fact]
    public void MalformedPendingTopologyIsNeitherMutatedNorTraversedByTheOriginal()
    {
        Patch_PesterPending cleanup = ArmPendingCleanup([PesterNative.Tag]);
        NativePatchInterop.Put(NativePatchInterop.Node(0), 0);

        cleanup.Execute(new PatchContext(1));

        Assert.Equal(0, NativePatchInterop.Writes);
        Assert.Empty(NativePatchInterop.Freed);
        Assert.Equal(0, NativePatchInterop.OriginalCalls);
    }

    [Fact]
    public void FailedWritablePreflightLeavesThePendingQueueUntouched()
    {
        Patch_PesterPending cleanup = ArmPendingCleanup([PesterNative.Tag]);
        NativePatchInterop.FailAccess = (operation, _) => operation == 11;

        cleanup.Execute(new PatchContext(1));

        Assert.Equal(0, NativePatchInterop.Writes);
        Assert.Equal(1, NativePatchInterop.OriginalCalls);
    }

    [Fact]
    public void InvalidOwnedBufferLayoutDefersHeapCleanup()
    {
        Patch_PesterPending cleanup = ArmPendingCleanup([PesterNative.Tag]);
        NativePatchInterop.Put(NativePatchInterop.Node(0) + 0x1C, 0x50000);

        cleanup.Execute(new PatchContext(1));

        Assert.Equal(0, NativePatchInterop.Writes);
        Assert.Empty(NativePatchInterop.GuestCalls);
        Assert.Equal(0, NativePatchInterop.OriginalCalls);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void FailedUnlinkIsRolledBackBeforeTheOriginalRuns(int rejectedWrite)
    {
        Patch_PesterPending cleanup = ArmPendingCleanup([PesterNative.Tag, 391]);
        NativePatchInterop.FailWrites.Add(rejectedWrite);

        cleanup.Execute(new PatchContext(1));

        Assert.Equal(new uint[] { PesterNative.Tag, 391 }, NativePatchInterop.QueueTags(pending: true));
        Assert.Empty(NativePatchInterop.Freed);
        Assert.Equal(1, NativePatchInterop.OriginalCalls);
    }

    [Fact]
    public void UnrestorableUnlinkReportsAnIntegrityFailureInsteadOfContinuing()
    {
        Patch_PesterPending cleanup = ArmPendingCleanup([PesterNative.Tag, 391]);
        NativePatchInterop.FailWrites.UnionWith([2, 3]);

        // The production wrapper turns this exception into a fail-fast; inspect the primitive.
        Assert.Throws<PesterIntegrityException>(() =>
            Patch_PesterPending.Discard(new PatchContext(1), NativePatchInterop.Node(0)));
        Assert.Equal(0, NativePatchInterop.OriginalCalls);
        Assert.Empty(NativePatchInterop.GuestCalls);
    }

    [Theory]
    [InlineData(ListDestructCall)]
    [InlineData(FreeCall)]
    public void UncertainHeapCleanupIsNeitherReattachedNorRetried(uint failingGuestCall)
    {
        Patch_PesterPending cleanup = ArmPendingCleanup([PesterNative.Tag, 391]);
        NativePatchInterop.FailGuestAfter = failingGuestCall;

        cleanup.Execute(new PatchContext(1));

        // The detached node stays detached: reattaching it could corrupt a heap operation
        // whose completion is unknown. The original controller update still runs.
        Assert.Equal([391u], NativePatchInterop.QueueTags(pending: true));
        Assert.Equal(1, NativePatchInterop.OriginalCalls);

        int guestCalls = NativePatchInterop.GuestCalls.Count;
        NativePatchInterop.State = 0;
        cleanup.Execute(new PatchContext(1));
        Assert.Equal(guestCalls, NativePatchInterop.GuestCalls.Count);
    }

    [Fact]
    public void FactoryRollbackRestoresTheOriginalArgumentAndRunsTheOriginal()
    {
        PesterFixtures.ConfigureCurrentPolicy(ProfessorPesterOption.Disable);
        var factory = new Patch_PesterCreation();
        NativePatchInterop.Reset(factory.Address);
        NativePatchInterop.Gpr[4] = NativePatchInterop.Node(0);
        NativePatchInterop.Put(NativePatchInterop.Node(0) + 0x14, PesterNative.Tag);
        bool skipAlreadyFailed = false;
        NativePatchInterop.FailAccess = (operation, _) => operation == 8 && !skipAlreadyFailed && (skipAlreadyFailed = true);

        factory.Execute(new PatchContext(1));

        Assert.Equal(NativePatchInterop.Workspace, NativePatchInterop.Gpr[3]);
        Assert.Equal(1, NativePatchInterop.OriginalCalls);
    }

    [Fact]
    public void FailedArgumentRollbackCompletesTheVerifiedDenialInstead()
    {
        PesterFixtures.ConfigureCurrentPolicy(ProfessorPesterOption.Disable);
        var factory = new Patch_PesterCreation();
        NativePatchInterop.Reset(factory.Address);
        NativePatchInterop.Gpr[4] = NativePatchInterop.Node(0);
        NativePatchInterop.Put(NativePatchInterop.Node(0) + 0x14, PesterNative.Tag);
        int registerWrites = 0, skippedOutcomes = 0;
        NativePatchInterop.FailAccess = (operation, _) => operation == 2
            ? ++registerWrites == 2
            : operation == 8 && ++skippedOutcomes == 1;

        factory.Execute(new PatchContext(1));

        Assert.Equal(0, NativePatchInterop.OriginalCalls);
        Assert.Equal(0ul, NativePatchInterop.Gpr[3]);
        Assert.True((NativePatchInterop.State & 2) != 0);
    }

    [Fact]
    public void FailedBehaviourRollbackStillPreservesTheNativeDeparture()
    {
        PesterFixtures.ConfigureCurrentPolicy(ProfessorPesterOption.Disable);
        var behaviour = new Patch_PesterBehaviour();
        NativePatchInterop.Reset(behaviour.Address);
        NativePatchInterop.Gpr[3] = NativePatchInterop.Node(0);
        NativePatchInterop.Gpr[4] = 5;
        NativePatchInterop.Put(NativePatchInterop.Node(0) + 0x14, PesterNative.Tag);
        int registerWrites = 0, originalCalls = 0;
        NativePatchInterop.FailAccess = (operation, _) => operation == 2
            ? ++registerWrites == 2
            : operation == 7 && ++originalCalls == 1;

        behaviour.Execute(new PatchContext(1));

        Assert.Equal(1, NativePatchInterop.OriginalCalls);
        Assert.Equal(PesterNative.Leaving, NativePatchInterop.Gpr[4]);
    }

    #endregion
}
