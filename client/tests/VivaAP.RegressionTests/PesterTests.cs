using VivaAP.Client.Interop;
using VivaAP.Client.Patches;
using VivaAP.Client.Patches.Pester;
using VivaAP.Client.Utils;
using Xunit;

namespace VivaAP.RegressionTests;

// Professor Pester removal: the installed-patch configuration, the ownership policy, and the
// gameplay patches that consume the policy through the simulated native interop.
public class PesterTests
{
    private const uint PesterTag = PesterNative.Tag;

    // Guest fields the pending-list cleanup patch reads or rewrites.
    private const uint WaitFlagField = 0x14, WaitHandleField = 0x18, ActiveActorField = 0x10;
    private const uint NodeOwnershipField = 0x10, NodeBehaviourField = 0x4C;
    private const uint AlertViewedCall = 0x825AD8E0, SetBehaviourCall = 0x823FA500;

    // ProfessorPesterOption is an internal production type, so theory data names it as text.
    private static ProfessorPesterOption Option(string name) => Enum.Parse<ProfessorPesterOption>(name);

    #region Installed patch configuration

    [Fact]
    public void PolicySuppressesPesterBeforeAnyConfigurationIsLoaded()
    {
        using var policy = new PesterPolicy();
        Assert.True(policy.Suppress);
    }

    [Fact]
    public void SlotDataWithoutThePesterFieldIsNotANewConfiguration()
    {
        Assert.Null(PesterPolicy.ReadOption(null));
        Assert.Null(PesterPolicy.ReadOption(new Dictionary<string, object>()));
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(3L)]
    [InlineData("disable")]
    [InlineData("1")]
    [InlineData(1.0)]
    [InlineData(true)]
    [InlineData(null)]
    public void SlotDataWithANonIntegerOptionIsRejected(object? rawValue)
    {
        Assert.Throws<InvalidDataException>(() =>
            PesterPolicy.ReadOption(new Dictionary<string, object> { ["professor_pester"] = rawValue! }));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""{"professor_pester":true}""")]
    [InlineData("""{"professor_pester":3}""")]
    [InlineData("""{"professor_pester":"disable"}""")]
    public void LaunchConfigurationWithAnInvalidOptionIsRejected(string configuration)
    {
        Assert.Throws<InvalidDataException>(() => PesterFixtures.Launch(configuration));
    }

    [Fact]
    public void LaunchConfigurationWithoutThePesterFieldDisablesPester()
    {
        Assert.Equal(ProfessorPesterOption.Disable, PesterFixtures.Launch(null).Option);
    }

    [Fact]
    public void UnrelatedFutureOptionsDoNotChangeTheCachedEntitlementBinding()
    {
        string first = """{"future_option":"preserved","professor_pester":1}""";
        string second = """{"professor_pester":1,"future_option":"preserved"}""";
        Assert.Equal(PesterFixtures.Launch(first).ConfigurationHash, PesterFixtures.Launch(second).ConfigurationHash);
    }

    #endregion

    #region Ownership policy

    [Theory]
    [InlineData("Vanilla", false, false, false)]
    [InlineData("Vanilla", true, false, false)]
    [InlineData("Shuffle", false, false, true)]
    [InlineData("Shuffle", true, true, true)]
    [InlineData("Disable", false, true, true)]
    [InlineData("Disable", true, true, true)]
    public void ReceiptOwnershipDecidesSuppressionForEveryOption(string optionName, bool ownsAtBind,
        bool suppressesAtBind, bool suppressesAfterReceipt)
    {
        ProfessorPesterOption option = Option(optionName);
        using var policy = new PesterPolicy();
        PesterSlot slot = PesterFixtures.Slot($"{optionName}-{ownsAtBind}");
        policy.Initialize(PesterFixtures.Launch(PesterFixtures.LocalConfiguration(option), slot.Seed));

        long lease = policy.Bind(slot, option, ownsAtBind ? [PesterFixtures.ScareAwayItem] : []);
        Assert.Equal(suppressesAtBind, policy.Suppress);

        // A live receipt arriving after the initial reconciliation turns suppression on.
        policy.Observe(lease, [PesterFixtures.ScareAwayItem, PesterFixtures.ScareAwayItem]);
        Assert.Equal(suppressesAfterReceipt, policy.Suppress);

        // Reconnecting replays an empty history first: established ownership must survive it.
        policy.Observe(lease, []);
        policy.Bind(slot, option, []);
        Assert.Equal(suppressesAfterReceipt, policy.Suppress);
    }

    [Fact]
    public void ReceiptFromARetiredSessionCannotGrantOwnershipToANewSession()
    {
        using var policy = new PesterPolicy();
        policy.Initialize(PesterFixtures.Launch(PesterFixtures.LocalConfiguration(ProfessorPesterOption.Shuffle),
            "retired-session"));
        long retiredLease = policy.Bind(PesterFixtures.Slot("retired-session"), ProfessorPesterOption.Shuffle, []);
        policy.Observe(retiredLease, [PesterFixtures.ScareAwayItem]);
        Assert.True(policy.Suppress);

        // The replacement launch binding starts unowned and ignores the retired lease.
        policy.Initialize(PesterFixtures.Launch(PesterFixtures.LocalConfiguration(ProfessorPesterOption.Shuffle),
            "replacement-session"));
        policy.Bind(PesterFixtures.Slot("replacement-session"), ProfessorPesterOption.Shuffle, []);
        policy.Observe(retiredLease, [PesterFixtures.ScareAwayItem]);
        Assert.False(policy.Suppress);
    }

    [Fact]
    public void DuplicateLiveReceiptsActivateOwnershipOnlyOnce()
    {
        using var policy = new PesterPolicy();
        policy.Initialize(PesterFixtures.Launch(PesterFixtures.LocalConfiguration(ProfessorPesterOption.Shuffle),
            "concurrent"));
        long lease = policy.Bind(PesterFixtures.Slot("concurrent"), ProfessorPesterOption.Shuffle, []);

        Parallel.For(0, 1024, _ => policy.Observe(lease, [PesterFixtures.ScareAwayItem]));

        Assert.True(policy.Suppress);
    }

    #endregion

    #region Admission

    private static (int OriginalCalls, bool OriginalSkipped, ulong Tag, ulong VisitType) AttemptAdmission(
        uint tag, uint visitType)
    {
        var admission = new Patch_PesterAdmission();
        NativePatchInterop.Reset(admission.Address);
        NativePatchInterop.Gpr[4] = tag;
        NativePatchInterop.Gpr[5] = visitType;

        admission.Execute(new PatchContext(1));

        return (NativePatchInterop.OriginalCalls, (NativePatchInterop.State & 2) != 0,
            NativePatchInterop.Gpr[4], NativePatchInterop.Gpr[5]);
    }

    [Theory]
    [InlineData(PesterTag, true)]
    [InlineData(402u, false)]
    [InlineData(404u, false)]
    [InlineData(391u, false)]
    [InlineData(57u, false)]
    [InlineData(0u, false)]
    [InlineData(uint.MaxValue, false)]
    public void AdmissionDeniesOnlyThePesterVisit(uint tag, bool expectsDenial)
    {
        PesterFixtures.ConfigureCurrentPolicy(ProfessorPesterOption.Disable);

        (int originalCalls, bool skippedOriginal, ulong visitTag, ulong visitType) = AttemptAdmission(tag, 1);

        Assert.Equal(expectsDenial ? 0 : 1, originalCalls);
        Assert.Equal(expectsDenial, skippedOriginal);
        // The native entry returns void, so a denial has to leave the guest registers alone.
        Assert.Equal(tag, visitTag);
        Assert.Equal(1ul, visitType);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    [InlineData(uint.MaxValue)]
    public void AdmissionDeniesEveryPesterVisitTypeTheSameWay(uint visitType)
    {
        PesterFixtures.ConfigureCurrentPolicy(ProfessorPesterOption.Disable);

        (int originalCalls, bool skippedOriginal, ulong visitTag, ulong reportedVisitType) =
            AttemptAdmission(PesterTag, visitType);

        Assert.Equal(0, originalCalls);
        Assert.True(skippedOriginal);
        Assert.Equal(PesterTag, visitTag);
        Assert.Equal(visitType, reportedVisitType);
    }

    [Theory]
    [InlineData("Vanilla", false, false)]
    [InlineData("Vanilla", true, false)]
    [InlineData("Shuffle", false, false)]
    [InlineData("Shuffle", true, true)]
    [InlineData("Disable", false, true)]
    [InlineData("Disable", true, true)]
    public void AdmissionFollowsTheInstalledOptionAndReceiptState(string optionName, bool ownsScareAway,
        bool expectsDenial)
    {
        PesterFixtures.ConfigureCurrentPolicy(Option(optionName), ownsScareAway);

        Assert.Equal(expectsDenial ? 0 : 1, AttemptAdmission(PesterTag, 1).OriginalCalls);
    }

    [Fact]
    public void AdmissionStaysNativeUntilTheReceiptIsReconciled()
    {
        PesterFixtures.ConfigureCurrentPolicy(ProfessorPesterOption.Shuffle, seed: "transition");
        Assert.Equal(1, AttemptAdmission(PesterTag, 1).OriginalCalls);

        long lease = PesterPolicy.Current.Bind(PesterFixtures.Slot("transition"), ProfessorPesterOption.Shuffle, []);
        PesterPolicy.Current.Observe(lease, [PesterFixtures.ScareAwayItem]);

        Assert.Equal(0, AttemptAdmission(PesterTag, 1).OriginalCalls);
    }

    [Fact]
    public void FailedLoggingStillDeniesThePesterVisit()
    {
        PesterFixtures.ConfigureCurrentPolicy(ProfessorPesterOption.Disable);
        var admission = new Patch_PesterAdmission();
        NativePatchInterop.Reset(admission.Address);
        NativePatchInterop.Gpr[4] = PesterTag;
        LogUtility.Throw = true;

        admission.Execute(new PatchContext(1));

        Assert.Equal(0, NativePatchInterop.OriginalCalls);
        Assert.True((NativePatchInterop.State & 2) != 0);
    }

    [Theory]
    [InlineData(PesterTag, 0)]
    [InlineData(391u, 1)]
    public void AdmissionNeverRetriesAnAlreadyDecidedVisit(uint tag, int expectedOriginalCalls)
    {
        PesterFixtures.ConfigureCurrentPolicy(ProfessorPesterOption.Disable);
        var admission = new Patch_PesterAdmission();
        NativePatchInterop.Reset(admission.Address);
        NativePatchInterop.Gpr[4] = tag;

        admission.Execute(new PatchContext(1));
        admission.OnFailure(new PatchContext(1));

        Assert.Equal(expectedOriginalCalls, NativePatchInterop.OriginalCalls);
    }

    #endregion

    #region Pending visit list

    private static void RunPendingCleanup(uint[] queuedTags, uint waitFlag = 0, uint waitHandle = 0,
        bool alertViewed = false, bool ordinaryIntroduction = false)
    {
        var cleanup = new Patch_PesterPending();
        NativePatchInterop.Reset(cleanup.Address);
        NativePatchInterop.Queue(queuedTags, pending: true);
        // An unrelated active actor may legitimately own this word; cleanup must leave it alone.
        NativePatchInterop.Put(NativePatchInterop.Workspace + ActiveActorField, 1);
        NativePatchInterop.Put(NativePatchInterop.Workspace + WaitFlagField, waitFlag);
        NativePatchInterop.Put(NativePatchInterop.Workspace + WaitHandleField, waitHandle);
        NativePatchInterop.Viewed = alertViewed;
        if (ordinaryIntroduction) NativePatchInterop.Put(NativePatchInterop.Node(1) + NodeOwnershipField, 3);

        cleanup.Execute(new PatchContext(1));
    }

    [Theory]
    [InlineData(new uint[] { })]
    [InlineData(new uint[] { PesterTag })]
    [InlineData(new uint[] { 391, PesterTag })]
    [InlineData(new uint[] { 391, PesterTag, 392 })]
    [InlineData(new uint[] { PesterTag, 391, PesterTag, 402 })]
    public void PendingCleanupDiscardsPesterVisitsAndKeepsEveryOtherVisit(uint[] queuedTags)
    {
        PesterFixtures.ConfigureCurrentPolicy(ProfessorPesterOption.Disable);

        RunPendingCleanup(queuedTags);

        uint[] expectedQueue = queuedTags.Where(tag => tag != PesterTag).ToArray();
        int pesterVisits = queuedTags.Length - expectedQueue.Length;
        Assert.Equal(expectedQueue, NativePatchInterop.QueueTags(pending: true));
        Assert.Equal(pesterVisits, NativePatchInterop.Freed.Count);
        Assert.Equal(NativePatchInterop.Freed.Count, NativePatchInterop.Destructed.Count);
        Assert.Equal(1, NativePatchInterop.OriginalCalls);
        Assert.Equal(1u, NativePatchInterop.Get(NativePatchInterop.Workspace + ActiveActorField));

        // The next controller update finds nothing left and must not touch the heap again.
        int guestCalls = NativePatchInterop.GuestCalls.Count;
        NativePatchInterop.State = 0;
        new Patch_PesterPending().Execute(new PatchContext(1));
        Assert.Equal(guestCalls, NativePatchInterop.GuestCalls.Count);
    }

    [Fact]
    public void PendingCleanupWaitsWhileAnOrdinaryIntroductionIsStillDisplayed()
    {
        PesterFixtures.ConfigureCurrentPolicy(ProfessorPesterOption.Disable);

        RunPendingCleanup([PesterTag, 391], waitFlag: 1, waitHandle: 123, ordinaryIntroduction: true);

        Assert.Equal([PesterTag, 391], NativePatchInterop.QueueTags(pending: true));
        Assert.Empty(NativePatchInterop.Freed);
        Assert.Equal(1, NativePatchInterop.OriginalCalls);
        Assert.Contains(NativePatchInterop.GuestCalls,
            call => call.Address == AlertViewedCall && call.Args.SequenceEqual([123ul]));
        Assert.Equal(1u, NativePatchInterop.Get(NativePatchInterop.Workspace + WaitFlagField));
        Assert.Equal(123u, NativePatchInterop.Get(NativePatchInterop.Workspace + WaitHandleField));
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(uint.MaxValue)]
    [InlineData(123u)]
    public void PendingCleanupPreservesAnUnfinishedOrdinaryIntroductionWait(uint waitHandle)
    {
        PesterFixtures.ConfigureCurrentPolicy(ProfessorPesterOption.Disable);

        RunPendingCleanup([PesterTag, 391], waitFlag: 1, waitHandle: waitHandle, alertViewed: true,
            ordinaryIntroduction: true);

        Assert.Equal([391u], NativePatchInterop.QueueTags(pending: true));
        Assert.Single(NativePatchInterop.Freed);
        Assert.Equal(1, NativePatchInterop.OriginalCalls);
        Assert.Equal(1u, NativePatchInterop.Get(NativePatchInterop.Workspace + WaitFlagField));
        Assert.Equal(waitHandle, NativePatchInterop.Get(NativePatchInterop.Workspace + WaitHandleField));
    }

    [Fact]
    public void PendingCleanupClearsAWaitOwnedByTheDiscardedPester()
    {
        PesterFixtures.ConfigureCurrentPolicy(ProfessorPesterOption.Disable);

        RunPendingCleanup([PesterTag], waitFlag: 1, waitHandle: 0);

        Assert.Empty(NativePatchInterop.QueueTags(pending: true));
        Assert.Single(NativePatchInterop.Freed);
        Assert.Equal(1, NativePatchInterop.OriginalCalls);
        Assert.Equal(0u, NativePatchInterop.Get(NativePatchInterop.Workspace + WaitFlagField));
    }

    [Fact]
    public void PendingCleanupDefersWhenAPendingNodeAlreadyOwnsAnActor()
    {
        PesterFixtures.ConfigureCurrentPolicy(ProfessorPesterOption.Disable);
        var cleanup = new Patch_PesterPending();
        NativePatchInterop.Reset(cleanup.Address);
        NativePatchInterop.Queue([PesterTag], pending: true);
        NativePatchInterop.Put(NativePatchInterop.Node(0) + 8, NativePatchInterop.Actor);

        cleanup.Execute(new PatchContext(1));

        Assert.Equal(0, NativePatchInterop.OriginalCalls);
        Assert.Empty(NativePatchInterop.Freed);
    }

    #endregion

    #region Active visit list

    [Theory]
    [InlineData(0u, true)]
    [InlineData(6u, true)]
    [InlineData(PesterNative.Leaving, false)]
    [InlineData(PesterNative.FightingExit, false)]
    [InlineData(14u, true)]
    public void ActiveCleanupRequestsOneDepartureForAnUnsettledPester(uint behaviourState, bool expectsDeparture)
    {
        PesterFixtures.ConfigureCurrentPolicy(ProfessorPesterOption.Disable);
        var cleanup = new Patch_PesterActive();
        NativePatchInterop.Reset(cleanup.Address);
        NativePatchInterop.Queue([391, PesterTag, 392], pending: false);
        NativePatchInterop.Put(NativePatchInterop.Node(1) + NodeBehaviourField, behaviourState);

        cleanup.Execute(new PatchContext(1));

        // Cleanup requests a native departure; it never unlinks the controller's active list.
        Assert.Equal(new uint[] { 391, PesterTag, 392 }, NativePatchInterop.QueueTags(pending: false));
        Assert.Empty(NativePatchInterop.Freed);
        Assert.Equal(expectsDeparture ? 1 : 0,
            NativePatchInterop.GuestCalls.Count(call => call.Address == SetBehaviourCall));
        Assert.Equal(expectsDeparture ? PesterNative.Leaving : behaviourState,
            NativePatchInterop.Get(NativePatchInterop.Node(1) + NodeBehaviourField));
        Assert.Equal(1, NativePatchInterop.OriginalCalls);

        int guestCalls = NativePatchInterop.GuestCalls.Count;
        NativePatchInterop.State = 0;
        cleanup.Execute(new PatchContext(1));
        Assert.Equal(guestCalls, NativePatchInterop.GuestCalls.Count);
    }

    [Fact]
    public void ActiveCleanupRequestsDepartureOncePerActorInOneControllerUpdate()
    {
        PesterFixtures.ConfigureCurrentPolicy(ProfessorPesterOption.Disable);
        var cleanup = new Patch_PesterActive();
        NativePatchInterop.Reset(cleanup.Address);
        NativePatchInterop.Queue([PesterTag, PesterTag], pending: false);
        // A departure that never converges must not spin on the same actor within one update.
        NativePatchInterop.KeepDepartureState = true;

        cleanup.Execute(new PatchContext(1));
        Assert.Equal(2, NativePatchInterop.GuestCalls.Count);
        Assert.Equal(1, NativePatchInterop.OriginalCalls);

        NativePatchInterop.State = 0;
        cleanup.Execute(new PatchContext(1));
        Assert.Equal(4, NativePatchInterop.GuestCalls.Count);
    }

    #endregion

    #region Behaviour, creation and introduction

    [Theory]
    [InlineData(true, PesterTag, 0u, PesterNative.Leaving)]
    [InlineData(true, PesterTag, 6u, PesterNative.Leaving)]
    [InlineData(true, PesterTag, PesterNative.Leaving, PesterNative.Leaving)]
    [InlineData(true, PesterTag, PesterNative.FightingExit, PesterNative.FightingExit)]
    [InlineData(true, 391u, 0u, 0u)]
    [InlineData(false, PesterTag, 0u, 0u)]
    public void BehaviourHookOnlyRedirectsASuppressedPester(
        bool suppressed, uint tag, uint requestedBehaviour, uint resultingBehaviour)
    {
        PesterFixtures.ConfigureCurrentPolicy(suppressed ? ProfessorPesterOption.Disable : ProfessorPesterOption.Vanilla);
        var behaviour = new Patch_PesterBehaviour();
        NativePatchInterop.Reset(behaviour.Address);
        NativePatchInterop.Gpr[3] = NativePatchInterop.Node(0);
        NativePatchInterop.Gpr[4] = requestedBehaviour;
        NativePatchInterop.Put(NativePatchInterop.Node(0) + 0x14, tag);

        behaviour.Execute(new PatchContext(1));

        Assert.Equal(resultingBehaviour, NativePatchInterop.Gpr[4]);
        Assert.Equal(1, NativePatchInterop.OriginalCalls);
    }

    [Theory]
    [InlineData(true, PesterTag, 0)]
    [InlineData(true, 391u, 1)]
    [InlineData(false, PesterTag, 1)]
    public void CreationHookDeniesOnlyASuppressedPesterActor(bool suppressed, uint tag, int expectedOriginalCalls)
    {
        PesterFixtures.ConfigureCurrentPolicy(suppressed ? ProfessorPesterOption.Disable : ProfessorPesterOption.Vanilla);
        var creation = new Patch_PesterCreation();
        NativePatchInterop.Reset(creation.Address);
        NativePatchInterop.Gpr[4] = NativePatchInterop.Node(0);
        NativePatchInterop.Put(NativePatchInterop.Node(0) + 0x14, tag);

        creation.Execute(new PatchContext(1));

        Assert.Equal(expectedOriginalCalls, NativePatchInterop.OriginalCalls);
        if (expectedOriginalCalls == 0) Assert.Equal(0ul, NativePatchInterop.Gpr[3]);
    }

    [Theory]
    [InlineData(true, PesterTag, 0)]
    [InlineData(true, 391u, 1)]
    [InlineData(false, PesterTag, 1)]
    public void IntroductionHookDeniesOnlyASuppressedPesterAlert(bool suppressed, uint tag, int expectedOriginalCalls)
    {
        PesterFixtures.ConfigureCurrentPolicy(suppressed ? ProfessorPesterOption.Disable : ProfessorPesterOption.Vanilla);
        var introduction = new Patch_PesterIntroduction();
        NativePatchInterop.Reset(introduction.Address);
        NativePatchInterop.Gpr[3] = tag;

        introduction.Execute(new PatchContext(1));

        Assert.Equal(expectedOriginalCalls, NativePatchInterop.OriginalCalls);
        if (expectedOriginalCalls == 0) Assert.Equal(uint.MaxValue, NativePatchInterop.Gpr[3]);
    }

    [Theory]
    [InlineData("Vanilla")]
    [InlineData("Shuffle")]
    public void InactivePesterPolicyNeverTouchesGuestMemory(string optionName)
    {
        PesterFixtures.ConfigureCurrentPolicy(Option(optionName));

        foreach (Patch patch in PesterNative.Create())
        {
            NativePatchInterop.Reset(patch.Address);
            patch.Execute(new PatchContext(1));
            Assert.Equal(0, NativePatchInterop.Reads);
            Assert.Equal(1, NativePatchInterop.OriginalCalls);
        }
    }

    [Theory]
    [InlineData("Admission")]
    [InlineData("Pending")]
    [InlineData("Active")]
    public void CleanupPatchNeverRetriesAnOriginalThatThrew(string patchName)
    {
        PesterFixtures.ConfigureCurrentPolicy(ProfessorPesterOption.Disable);
        Patch patch = patchName switch
        {
            "Admission" => new Patch_PesterAdmission(),
            "Pending" => new Patch_PesterPending(),
            _ => new Patch_PesterActive(),
        };
        NativePatchInterop.Reset(patch.Address);
        NativePatchInterop.Gpr[4] = 391;
        NativePatchInterop.ThrowOriginal = true;

        try { patch.Execute(new PatchContext(1)); }
        catch (InvalidOperationException) { patch.OnFailure(new PatchContext(1)); }

        Assert.Equal(1, NativePatchInterop.OriginalCalls);
    }

    #endregion
}
