using System.Text;
using VivaAP.Client.Interop;
using VivaAP.Client.Patches;
using VivaAP.Client.Patches.Pester;
using VivaAP.Client.Patches.StartingPinata;
using VivaAP.Client.Patches.Tutorial;
using Xunit;

namespace VivaAP.RegressionTests;

// Managed tutorial support: the launch policy and its starting items, the launcher profile
// binding, and the native enforcement hooks (Party Map buttons, starter Poppy suppression and
// the one-shot tutorial cursor assignment).
public class TutorialTests
{
    // Guest objects used by the map, flowerbed and cursor scenarios.
    private const uint Scene = 0x30000, Map = 0x40000, Player = 0x50000, Stats = 0x60000,
        Bank = 0x70000, Manager = 0x81000, Rows = 0x82000, Garden = 0x90000, Stack = 0xA0000,
        Marker = 0xB0000, Asset = 0xC0000, Record = 0xD0000, Runtime = Controller + 0xA0;
    private const uint Controller = NativePatchInterop.Controller;
    private const uint TutorialFlag = 0x83DBED7C, JustForFunFlag = 0x83DBED80;
    private const uint LocalPlayerPointer = 0x83DBED50, ControllerOwnerPointer = 0x83DBDBE4,
        SceneListPointer = 0x83D27BD4;
    private const uint AssignCursorCall = 0x8258AE40;

    private const string EnabledConfiguration = """{"tutorial":true,"tutorial_start_items":[103,412,430]}""";
    private const string DisabledConfiguration = """{"tutorial":false,"tutorial_start_items":[]}""";

    #region Policy fixtures

    private static PesterLaunch Launch(string configuration, out TutorialPolicy policy) =>
        PesterLaunch.Read("offline", "test", "slot", 1, configuration, out _, out policy);

    private static TutorialPolicy Policy(string configuration)
    {
        Launch(configuration, out TutorialPolicy policy);
        return policy;
    }

    // The launcher writes this identity file once, in an otherwise empty per-player root.
    private static string NewProfileRoot(string configuration)
    {
        string root = Path.Combine(AppContext.BaseDirectory, "tutorial-fixtures", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, ".vivaap-tutorial.json"),
            """{"version":1,"seed":"test","slot":"slot","player":1,""" + configuration[1..]);
        return root;
    }

    private static TutorialProfile OpenProfile(string root, string configuration) =>
        TutorialProfile.Open(root, Launch(configuration, out TutorialPolicy policy), policy, true)!;

    #endregion

    #region Policy and starting items

    [Fact]
    public void LegacyAndDisabledPoliciesPublishNoStartingItemOwnership()
    {
        List<uint> published = [];
        Policy("{}").PublishStarts((tag, owned) => published.Add(tag));
        Policy(DisabledConfiguration).PublishStarts((tag, owned) => published.Add(tag));
        Assert.Empty(published);
    }

    [Fact]
    public void EnabledPolicyPublishesTheThreeStartingItemNativeTags()
    {
        List<uint> published = [];
        Policy(EnabledConfiguration).PublishStarts((tag, owned) => published.Add(tag));
        Assert.Equal([1514u, 441u, 444u], published);
    }

    [Fact]
    public void ExplicitlyRequestedStartingItemStillOwnsItsSeed()
    {
        TutorialPolicy explicitStart = Policy("""{"tutorial":false,"tutorial_start_items":[430]}""");
        Assert.True(explicitStart.OwnsSeed(444));
        Assert.False(explicitStart.OwnsSeed(441));
    }

    [Fact]
    public void PolicyStatesMatchTheInstalledConfiguration()
    {
        TutorialPolicy legacy = Policy("{}");
        TutorialPolicy disabled = Policy(DisabledConfiguration);
        TutorialPolicy enabled = Policy(EnabledConfiguration);

        Assert.Null(legacy.Enabled);
        Assert.False(disabled.Enabled);
        Assert.True(enabled.Enabled);
        Assert.True(enabled.Owns(103) && enabled.OwnsSeed(441) && enabled.OwnsSeed(444));
        Assert.False(enabled.Owns(321));
        Assert.False(disabled.Owns(103));
        Assert.False(legacy.OwnsSeed(444));
    }

    [Fact]
    public void ServerTutorialDataThatMatchesThePatchIsAccepted()
    {
        var server = new Dictionary<string, object>
        {
            ["tutorial"] = true,
            ["tutorial_start_items"] = Newtonsoft.Json.Linq.JArray.Parse("[103,412,430]")
        };
        Policy(EnabledConfiguration).CheckServer(server);
        Policy("{}").CheckServer(null);
    }

    [Fact]
    public void SlotDataWithoutTutorialFieldsIsNotTreatedAsDisabled()
    {
        Assert.Throws<InvalidDataException>(() => Policy(DisabledConfiguration).CheckServer(null));
    }

    [Fact]
    public void AChangedTutorialPolicyIsRejectedForTheRunningSession()
    {
        Assert.Throws<InvalidDataException>(() => Policy(EnabledConfiguration).CheckMatch(Policy(DisabledConfiguration)));
    }

    [Theory]
    [InlineData("""{"tutorial":true,"tutorial_start_items":[103,412]}""")]
    [InlineData("""{"tutorial":false,"tutorial_start_items":[412,412]}""")]
    [InlineData("""{"tutorial":null}""")]
    public void InconsistentTutorialLaunchConfigurationIsRejected(string configuration)
    {
        Assert.Throws<InvalidDataException>(() => Policy(configuration));
    }

    #endregion

    #region Launcher profile binding

    [Fact]
    public void AProfileCannotSwitchToADifferentTutorialPolicy()
    {
        string root = NewProfileRoot(DisabledConfiguration);
        Assert.Throws<InvalidDataException>(() => OpenProfile(root, EnabledConfiguration));
        Assert.Throws<InvalidDataException>(() =>
            TutorialProfile.Open(root, Launch("{}", out TutorialPolicy legacy), legacy, false));
    }

    [Fact]
    public void WithoutAProfileBindingNoTutorialHooksAreInstalled()
    {
        Assert.Empty(TutorialPatch.Create(null));
    }

    [Fact]
    public void TheStartupAcknowledgmentNeedsTheLauncherIdentityAndIsVisibleWhileOpen()
    {
        string root = NewProfileRoot(DisabledConfiguration);
        using var profile = OpenProfile(root, DisabledConfiguration);
        Assert.Throws<InvalidDataException>(() => profile.SignalReady("../escape"));

        string launchId = Guid.NewGuid().ToString("N");
        profile.SignalReady(launchId);
        Assert.True(File.Exists(Path.Combine(root, ".vivaap-ready-" + launchId)));
    }

    [Fact]
    public void StarterAndTutorialHooksNeverClaimTheSameEntryPoint()
    {
        using var guided = OpenProfile(NewProfileRoot(EnabledConfiguration), EnabledConfiguration);
        using var plain = OpenProfile(NewProfileRoot(DisabledConfiguration), DisabledConfiguration);
        var sessions = new[] { new TutorialSession(guided, true), new TutorialSession(plain, false) };

        foreach (TutorialSession session in sessions)
        foreach (StarterConfiguration starter in new[] { StarterConfiguration.Native, StarterConfiguration.None })
        {
            Patch[] hooks = [.. StarterPatch.Create(starter, session), .. TutorialPatch.Create(session)];
            Assert.Equal(hooks.Length, hooks.Select(patch => patch.Address).Distinct().Count());
            Assert.DoesNotContain(hooks, patch => patch.Address is 0x82622DD0 or 0x823AC470);
            if (session.Enabled) Assert.DoesNotContain(hooks, patch => patch.Address == 0x823AD890);
        }
    }

    #endregion

    #region Simulated garden fixture

    private static void WriteUInt64(uint address, ulong value)
    {
        NativePatchInterop.Put(address, (uint)(value >> 32));
        NativePatchInterop.Put(address + 4, (uint)value);
    }

    // A normal, host-owned garden with the retail Party Map callbacks and tutorial table.
    private static void ArmOrdinaryGarden()
    {
        NativePatchInterop.Reset(0);
        NativePatchInterop.Put(LocalPlayerPointer, Player);
        NativePatchInterop.Put(ControllerOwnerPointer, Controller);
        NativePatchInterop.Put(SceneListPointer, 0x12000);
        NativePatchInterop.Put(0x12004, Scene);
        NativePatchInterop.Put(Runtime, Controller);
        NativePatchInterop.Put(Controller + 0x6C, Scene);
        NativePatchInterop.Put(Controller + 0xCC, 1);      // network host
        NativePatchInterop.Put(Controller + 0xB8, 1);
        NativePatchInterop.Put(Controller + 0x2E0, uint.MaxValue);  // no tutorial offer in flight

        NativePatchInterop.Put(Scene + 0x4A00, 0x13000);
        NativePatchInterop.Put(0x138E4, Garden);
        NativePatchInterop.Put(Garden + 0x4BC8, Runtime);

        NativePatchInterop.Put(Player + 0x1E70, 0x14000);
        NativePatchInterop.Put(0x142D8, Manager);
        NativePatchInterop.Put(0x14018, Stats);
        for (uint i = 0; i < 3; i++)
        {
            NativePatchInterop.Put(Stats + i * 4, 0x15000 + i * 0x100);
            NativePatchInterop.Put(0x15008 + i * 0x100, Bank + i * 0x2000);
        }
        NativePatchInterop.Put(Bank + 0x1840, 0x40);
        NativePatchInterop.Put(Bank + 0x184C, 0x123412A0);

        NativePatchInterop.Put(Manager + 0x758, Rows);
        NativePatchInterop.Put(Manager + 0x764, 0x480000);
        NativePatchInterop.Put(Manager + 0x768, 0x30000);
        NativePatchInterop.Put(Manager + 0x76C, uint.MaxValue);
        ulong[] requirements = [0x54EDC1420FB31532, 0x55E490F80FB31532, 0x54E3A06E0FB31532];
        ulong[] accepted = [0x7D3507BC132FAE44, 0x7C3C5606132FAE44, 0x7D3B6690132FAE44];
        for (uint i = 0; i < 3; i++)
        {
            uint row = Rows + i * 0x48;
            WriteUInt64(row, requirements[i]);
            WriteUInt64(row + 0x18, 0x7D33E537A1C10C34);
            WriteUInt64(row + 0x28, accepted[i]);
        }

        NativePatchInterop.Put(Map + 0x1E0, Runtime);
        NativePatchInterop.Put(Map + 0x1E4, 0x823ACCF8);
        NativePatchInterop.Put(Map + 0x1E8, 0x823ACFC8);   // Skip callback
        NativePatchInterop.Put(Map + 0x1F0, 0x823ACE08);   // availability callback
        NativePatchInterop.Put(Map + 0x200, 3);            // party map kind
        NativePatchInterop.Put(Map + 0x27C, Manager);
    }

    // Runs one guest entry point with its own invocation state, so re-entrant entries stay
    // independent, and reports how many times the original ran.
    private static int InvokePatch(Patch patch, uint[] arguments, Action? nativeWork = null)
    {
        var saved = (NativePatchInterop.State, NativePatchInterop.OriginalCalls, NativePatchInterop.Original,
            Registers: NativePatchInterop.Gpr.ToArray());
        NativePatchInterop.State = 0;
        NativePatchInterop.OriginalCalls = 0;
        NativePatchInterop.Gpr[1] = Stack;
        for (int i = 0; i < arguments.Length; ++i) NativePatchInterop.Gpr[3 + i] = arguments[i];

        Exception? nativeFailure = null;
        NativePatchInterop.Original = () =>
        {
            try { nativeWork?.Invoke(); }
            catch (Exception ex) { nativeFailure = ex; }
        };

        try
        {
            patch.Execute(new PatchContext(1));
            if (nativeFailure != null) throw nativeFailure;
            if (NativePatchInterop.OriginalCalls > 1 ||
                (NativePatchInterop.State & 3) != (NativePatchInterop.OriginalCalls == 1 ? 1 : 2))
                throw new Exception("No unique native outcome");
            return NativePatchInterop.OriginalCalls;
        }
        finally
        {
            (NativePatchInterop.State, NativePatchInterop.OriginalCalls, NativePatchInterop.Original, _) = saved;
            saved.Registers.CopyTo(NativePatchInterop.Gpr, 0);
        }
    }

    #endregion

    #region Party Map availability and skip guards

    [Theory]
    [InlineData(3u, 2u, true)]
    [InlineData(3u, 4u, true)]
    [InlineData(3u, 5u, true)]
    [InlineData(3u, 1u, false)]
    [InlineData(3u, 6u, false)]
    [InlineData(2u, 4u, false)]
    public void TutorialMapOfferBlocksTheNativeSkipAndClearsButtonAvailability(
        uint mapKind, uint tutorialMode, bool expectsTutorial)
    {
        using var guided = OpenProfile(NewProfileRoot(EnabledConfiguration), EnabledConfiguration);
        var session = new TutorialSession(guided, true);
        Patch[] hooks = TutorialPatch.Create(session);
        uint[] arguments = [Runtime, Map + 0x200, Stack, Stack + 4, Stack + 8, Stack + 12, Stack + 16, Stack + 20];

        ArmOrdinaryGarden();
        uint row = tutorialMode % 3;
        NativePatchInterop.Put(Controller + 0x2D8, tutorialMode);
        NativePatchInterop.Put(Map + 0x200, mapKind);
        NativePatchInterop.Put(Controller + 0x2E0, row);
        NativePatchInterop.Put(Manager + 0x76C, row);
        NativePatchInterop.Put(Rows + row * 0x48 + 8, Record);
        // The packed bank word whose derived tutorial cursor equals the offered row.
        NativePatchInterop.Put(Bank + 0x184C, (row & 1) << 15 | row >> 1);
        NativePatchInterop.Put(Runtime + 0x230, 27);

        int calls = InvokePatch(hooks[0], arguments, () =>
        {
            for (uint i = 0; i < 6; i++) NativePatchInterop.Put(Stack + i * 4, i + 1);
            NativePatchInterop.Put(Stack + 16, NativePatchInterop.Get(Runtime + 0x230));
            NativePatchInterop.Put(Runtime + 0x230, 0);
            NativePatchInterop.Gpr[6] = 0;
        });

        Assert.Equal(1, calls);
        Assert.Equal(0u, NativePatchInterop.Get(Runtime + 0x230));
        Assert.Equal(27u, NativePatchInterop.Get(Stack + 16));
        Assert.Equal(1u, NativePatchInterop.Get(Stack));
        Assert.Equal(expectsTutorial ? 0u : 2u, NativePatchInterop.Get(Stack + 4));
        Assert.Equal(3u, NativePatchInterop.Get(Stack + 8));
        Assert.Equal(4u, NativePatchInterop.Get(Stack + 12));
        Assert.Equal(6u, NativePatchInterop.Get(Stack + 20));
        Assert.Equal(expectsTutorial ? 1 : 0, NativePatchInterop.Writes);

        // A confirmation can outlive the offer row: the skip guard still refuses the tutorial.
        NativePatchInterop.Put(Manager + 0x76C, uint.MaxValue);
        for (uint reason = 0; reason < 3; reason++)
        {
            bool blocks = expectsTutorial && (reason == 0 || (tutorialMode >= 4 && reason == 1));
            Assert.Equal(blocks ? 0 : 1, InvokePatch(hooks[1], [Runtime, Map + 0x200, reason]));
        }
    }

    [Fact]
    public void UnwritableButtonOutputLeavesTheNativeAvailabilityWriteAlone()
    {
        using var guided = OpenProfile(NewProfileRoot(EnabledConfiguration), EnabledConfiguration);
        Patch[] hooks = TutorialPatch.Create(new TutorialSession(guided, true));
        uint[] arguments = [Runtime, Map + 0x200, Stack, Stack + 4, Stack + 8, Stack + 12, Stack + 16, Stack + 20];
        ArmOrdinaryGarden();
        NativePatchInterop.Put(Controller + 0x2D8, 4);
        NativePatchInterop.Put(Controller + 0x2E0, 0);
        NativePatchInterop.Put(Manager + 0x76C, 0);
        NativePatchInterop.Put(Rows + 8, Record);
        NativePatchInterop.Put(Stack + 4, 1);
        NativePatchInterop.FailAccess = (operation, _) => operation == 11;

        Assert.Equal(1, InvokePatch(hooks[0], arguments));
        Assert.Equal(0, NativePatchInterop.Writes);
    }

    [Fact]
    public void AFailedAvailabilityWriteIsRetriedWithoutLosingNativeOutput()
    {
        using var guided = OpenProfile(NewProfileRoot(EnabledConfiguration), EnabledConfiguration);
        Patch[] hooks = TutorialPatch.Create(new TutorialSession(guided, true));
        uint[] arguments = [Runtime, Map + 0x200, Stack, Stack + 4, Stack + 8, Stack + 12, Stack + 16, Stack + 20];
        ArmOrdinaryGarden();
        NativePatchInterop.Put(Controller + 0x2D8, 4);
        NativePatchInterop.Put(Controller + 0x2E0, 0);
        NativePatchInterop.Put(Manager + 0x76C, 0);
        NativePatchInterop.Put(Rows + 8, Record);
        NativePatchInterop.Put(Stack + 4, 1);
        NativePatchInterop.FailWrites.Add(1);

        Assert.Equal(1, InvokePatch(hooks[0], arguments));
        Assert.Equal(1u, NativePatchInterop.Get(Stack + 4));
    }

    [Fact]
    public void AMapOwnedBySomethingElseIsLeftAlone()
    {
        using var guided = OpenProfile(NewProfileRoot(EnabledConfiguration), EnabledConfiguration);
        Patch[] hooks = TutorialPatch.Create(new TutorialSession(guided, true));
        ArmOrdinaryGarden();
        NativePatchInterop.Put(Map + 0x1E8, 0);

        Assert.Equal(1, InvokePatch(hooks[1], [Runtime, Map + 0x200, 0]));
    }

    #endregion

    #region Starter Poppy suppression in flowerbeds

    private static void ArmFlowerbed(string assetSuffix, uint x, uint z, uint yaw)
    {
        ArmOrdinaryGarden();
        uint at = Asset;
        foreach (byte value in Encoding.ASCII.GetBytes("aid_gardenfeature_pinata_flowerbed_" + assetSuffix + "\0"))
            NativePatchInterop.Put(at++, (uint)value << 24);
        NativePatchInterop.Put(Record, 36);
        NativePatchInterop.Put(Record + 4, 2);
        NativePatchInterop.Put(Record + 8, 1073);
        NativePatchInterop.Put(Record + 12, x);
        NativePatchInterop.Put(Record + 20, z);
        NativePatchInterop.Put(Record + 28, yaw);
    }

    private static uint[] FlowerbedParserArguments() =>
        [Controller, Scene, Asset, Marker, 0x23, 1];

    private static uint[] PoppyRecordArguments() =>
        [Controller, 1073, Scene, Stack + 0x60, Stack + 0x70, Record + 12, Record + 24];

    [Theory]
    [InlineData("clump", 0xC148E0A3u, 0xC1045D31u, 0u, 0x002300D2u)]
    [InlineData("ornamental", 0xC0D4AEFBu, 0xC10796B2u, 0u, 0x002300D2u)]
    [InlineData("poppies", 0x3F008334u, 0xBEDA01CDu, 0xBDCC59FBu, 0x002300D3u)]
    [InlineData("rectangle", 0xC1A96414u, 0x41C48C66u, 0u, 0x002300D2u)]
    [InlineData("target", 0x4115BF77u, 0xC1B8A5C7u, 0xBFC1AE60u, 0x002300D2u)]
    public void AuthoredStarterPoppyIsSuppressedInEveryFlowerbedLayout(
        string assetSuffix, uint x, uint z, uint yaw, uint marker)
    {
        using var plain = OpenProfile(NewProfileRoot(DisabledConfiguration), DisabledConfiguration);
        var session = new TutorialSession(plain, false);
        Patch[] hooks = StarterPatch.Create(StarterConfiguration.Native, session);
        uint[] poppy = PoppyRecordArguments();
        ArmFlowerbed(assetSuffix, x, z, yaw);
        NativePatchInterop.Put(Marker, marker);

        // Nothing is suppressed until the flowerbed parser has verified its Poppy record.
        Assert.Equal(1, InvokePatch(hooks[2], poppy));

        Assert.Equal(1, InvokePatch(hooks[0], FlowerbedParserArguments(), () =>
        {
            // A tag group inside the flowerbed is only a barrier: the parser's scope authorizes
            // no group children, so everything below it stays native.
            InvokePatch(hooks[1], [], () => Assert.Equal(1, InvokePatch(hooks[2], poppy)));

            // Every record argument must match the authored layout exactly.
            for (int index = 0; index < poppy.Length; ++index)
            {
                poppy[index]++;
                Assert.Equal(1, InvokePatch(hooks[2], poppy));
                poppy[index]--;
            }

            // The one authored Poppy placement is skipped; a repeat of it is left to the parser.
            Assert.Equal(0, InvokePatch(hooks[2], poppy));
            Assert.Equal(1, InvokePatch(hooks[2], poppy));
        }));

        // The parser's scope is gone, so later Poppy placements are native again.
        Assert.Equal(1, InvokePatch(hooks[2], poppy));
    }

    [Theory]
    [InlineData("recordCount")]
    [InlineData("position")]
    [InlineData("unrelatedMarker")]
    [InlineData("tutorialMode")]
    [InlineData("justForFun")]
    [InlineData("missingSnapFlag")]
    [InlineData("unrecognizedAsset")]
    public void PoppySuppressionRequiresTheExactAuthoredContext(string mismatch)
    {
        using var plain = OpenProfile(NewProfileRoot(DisabledConfiguration), DisabledConfiguration);
        var session = new TutorialSession(plain, false);
        Patch[] hooks = StarterPatch.Create(StarterConfiguration.Native, session);
        uint[] parser = FlowerbedParserArguments();
        uint[] poppy = PoppyRecordArguments();
        ArmFlowerbed("poppies", 0x3F008334, 0xBEDA01CD, 0xBDCC59FB);
        NativePatchInterop.Put(Marker, 0x002300D2);

        switch (mismatch)
        {
            case "recordCount": NativePatchInterop.Put(Record + 4, 3); break;
            case "position": NativePatchInterop.Put(Record + 20, 0xBEDA01CD ^ 1); break;
            case "unrelatedMarker": NativePatchInterop.Put(Marker, 0x002300D4); break;
            case "tutorialMode": NativePatchInterop.Put(TutorialFlag, 1); break;
            case "justForFun": NativePatchInterop.Put(JustForFunFlag, 1); break;
            case "missingSnapFlag": parser[5] = 0; break;
            case "unrecognizedAsset": NativePatchInterop.Put(Asset, 0); break;
        }

        Assert.Equal(1, InvokePatch(hooks[0], parser, () =>
        {
            InvokePatch(hooks[1], [], () => Assert.Equal(1, InvokePatch(hooks[2], poppy)));
            Assert.Equal(1, InvokePatch(hooks[2], poppy));
        }));
    }

    [Fact]
    public void PoppySuppressionSurvivesAFailedParserOriginalAndKeepsNativePlacement()
    {
        using var plain = OpenProfile(NewProfileRoot(DisabledConfiguration), DisabledConfiguration);
        var session = new TutorialSession(plain, false);
        Patch[] hooks = StarterPatch.Create(StarterConfiguration.Native, session);
        ArmFlowerbed("clump", 0xC148E0A3, 0xC1045D31, 0);
        NativePatchInterop.Put(Marker, 0x002300D2);

        NativePatchInterop.ThrowOriginal = true;
        try { Assert.Equal(1, InvokePatch(hooks[0], FlowerbedParserArguments())); }
        finally { NativePatchInterop.ThrowOriginal = false; }

        Assert.Equal(1, InvokePatch(hooks[2], PoppyRecordArguments()));
    }

    #endregion

    #region Tutorial cursor initialization

    [Theory]
    // Each row forces one gate in the fresh-garden qualification. "assignment attempted" is
    // whether the numeric tutorial cursor write (0x23DC, 3) was reached.
    [InlineData("fresh", true)]
    [InlineData("restored", false)]          // no suppressed Poppy pair for this garden
    [InlineData("history", false)]           // tutorial flag already set in the bank
    [InlineData("cursor", false)]            // cursor already partway through the tutorial
    [InlineData("table", false)]             // tutorial requirement table changed
    [InlineData("scene", false)]             // scene is no longer the current scene
    [InlineData("skip", false)]              // Skip tutorial flag already set
    [InlineData("objective", false)]         // a tutorial objective was already earned
    [InlineData("earned", false)]            // the Skip tutorial award is already held
    [InlineData("open", false)]              // an offer row is already open
    [InlineData("nonhost", false)]           // not the network host
    [InlineData("wrongOrigin", false)]       // transition without a matching factory origin
    [InlineData("failed", true)]             // assignment attempted, guest call failed
    [InlineData("badReadback", true)]        // assignment attempted, cursor readback disagreed
    public void TutorialCursorIsAssignedOnlyInAFreshPopulatedGarden(string scenario, bool attemptsAssignment)
    {
        ArmOrdinaryGarden();
        string root = NewProfileRoot(DisabledConfiguration);
        using (var profile = OpenProfile(root, DisabledConfiguration))
        {
            var session = new TutorialSession(profile, false);
            Patch[] hooks = TutorialPatch.Create(session);

            void MarkPoppiesSuppressed()
            {
                session.Suppressed(Scene, NativePatchInterop.Actor, 0x002300D2);
                session.Suppressed(Scene, NativePatchInterop.Actor, 0x002300D3);
            }
            if (scenario != "restored") MarkPoppiesSuppressed();

            switch (scenario)
            {
                case "history": NativePatchInterop.Put(Bank + 0x1890, 0x02000000); break;
                case "cursor": NativePatchInterop.Put(Bank + 0x184C, 1); break;
                case "table": NativePatchInterop.Put(Rows + 0x48, 0); break;
                case "scene": NativePatchInterop.Put(0x12004, Scene + 4); break;
                case "skip": NativePatchInterop.Put(Bank + 0x19CC, 0x00040000); break;
                case "objective": NativePatchInterop.Put(Bank + 0x1850, 0x40000); break;
                case "earned":
                    NativePatchInterop.Put(Player + 0x1E48, Asset);
                    NativePatchInterop.Put(Player + 0x1E4C, Asset + 0x78);
                    WriteUInt64(Asset + 0x70, 0x556FC8F4362B809F);
                    break;
                case "open": NativePatchInterop.Put(Manager + 0x76C, 0); break;
                case "nonhost": NativePatchInterop.Put(Controller + 0xCC, 0); break;
                case "failed": NativePatchInterop.FailGuestAfter = AssignCursorCall; break;
            }

            // The guest cursor assignment reports success by rewriting its own arguments, so the
            // simulated native side does the same unless the readback is meant to fail.
            NativePatchInterop.AssignCursor = () =>
            {
                NativePatchInterop.Gpr[3] = 0;
                NativePatchInterop.Gpr[4] = 0;
                if (scenario != "badReadback") NativePatchInterop.Put(Bank + 0x184C, 0x123492A1);
            };

            void EnterTransition() => Assert.Equal(1, InvokePatch(hooks[1], [Controller, 1], () =>
            {
                Assert.Equal(Controller, NativePatchInterop.Gpr[3]);
                Assert.Equal(1ul, NativePatchInterop.Gpr[4]);
            }));

            void RunFactory()
            {
                NativePatchInterop.Put(Controller + 0x2B8, 0);
                Assert.Equal(1, InvokePatch(hooks[0], [Controller, 2], () =>
                {
                    NativePatchInterop.Put(Controller + 0x2B8, 2);
                    EnterTransition();
                }));
            }

            if (scenario == "wrongOrigin")
            {
                NativePatchInterop.Put(Controller + 0x2B8, 2);
                EnterTransition();
            }
            else RunFactory();

            Assert.Equal(attemptsAssignment ? 1 : 0,
                NativePatchInterop.GuestCalls.Count(call => call.Address == AssignCursorCall));
            if (scenario != "wrongOrigin")
            {
                if (attemptsAssignment)
                {
                    Assert.Equal([0x23DCul, 3ul], NativePatchInterop.GuestCalls.Last().Args);
                    Assert.Equal(0, NativePatchInterop.Writes);
                }

                // Nothing is re-attempted for the same garden on a later transition.
                NativePatchInterop.Put(Bank + 0x184C, 0x123412A0);
                MarkPoppiesSuppressed();
                RunFactory();
                Assert.Equal(attemptsAssignment ? 1 : 0,
                    NativePatchInterop.GuestCalls.Count(call => call.Address == AssignCursorCall));
            }
        }

        // An ambiguous attempt stays reserved after a restart; an origin that never attempted
        // initialization leaves the profile usable.
        using var reopened = OpenProfile(root, DisabledConfiguration);
        Assert.Equal(scenario == "wrongOrigin", reopened.CanInitialize);
    }

    #endregion
}
