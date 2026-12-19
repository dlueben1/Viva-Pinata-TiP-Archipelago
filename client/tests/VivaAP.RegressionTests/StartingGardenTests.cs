using System.Text;
using Newtonsoft.Json.Linq;
using VivaAP.Client.Interop;
using VivaAP.Client.Patches;
using VivaAP.Client.Patches.Pester;
using VivaAP.Client.Patches.StartingPinata;
using VivaAP.Client.Utils;
using Xunit;

namespace VivaAP.RegressionTests;

// The configured starting pinata. The starter hooks only act inside a verified start-animal pen:
// a garden-feature placement, its start-animals tag group, and one candidate tag record.
public class StartingGardenTests
{
    private const uint Scene = 0x30000,
        Asset = 0x40000,
        Record = 0x50000,
        Marker = 0x60000;
    private const uint TutorialFlag = 0x83DBED7C,
        JustForFunFlag = 0x83DBED80;
    private const string GroupName = "aid_taggroup_pinata_gardenfeature_startanimals";
    private const string BoringPen = "aid_gardenfeature_pinata_pen_boring";
    private const string RaisantStarter = """{"species":"raisant","tag":3}""";

    // Writes an ASCII asset or tag-group name into simulated guest memory.
    private static void NameAt(uint address, string text)
    {
        foreach (byte value in Encoding.ASCII.GetBytes(text + "\0"))
        {
            NativePatchInterop.Put(address, (uint)value << 24);
            address++;
        }
    }

    private static StarterConfiguration LocalStarter(string? startingPinataField)
    {
        PesterLaunch.Read(
            "offline",
            "seed",
            "slot",
            1,
            startingPinataField == null
                ? "{}"
                : $$"""{"starting_pinata":{{startingPinataField}}}""",
            out StarterConfiguration starter
        );
        return starter;
    }

    private static void ArmStartAnimalPen(string penAsset = BoringPen)
    {
        NativePatchInterop.Reset(0);
        NativePatchInterop.Put(NativePatchInterop.Controller + 0x6C, Scene);
        NativePatchInterop.Put(Marker, 0x00220000);
        NativePatchInterop.Put(Record, 0xA4);
        NativePatchInterop.Put(Record + 4, 3);
        NativePatchInterop.Put(Record + 0xA0, 1);
        NameAt(Record + 8, GroupName);
        NameAt(Asset, penAsset);
    }

    private static uint[] PenArguments(uint snap = 0x22) =>
        [NativePatchInterop.Controller, Scene, Asset, Marker, snap, 1];

    private static uint[] GroupArguments() =>
        [NativePatchInterop.Controller, Record, Scene, 0x70000, 0x71000];

    private static uint[] TagArguments(uint[] group, uint candidateTag) =>
        [
            NativePatchInterop.Controller,
            candidateTag,
            Scene,
            group[3],
            group[4],
            Record + 0x88,
            Record + 0x94,
        ];

    // Runs one guest entry point, then restores the register file so a nested call cannot leak
    // state into its caller. Failures inside the simulated native continuation are surfaced
    // outside the patch's own recovery path.
    private static uint InvokePatch(
        Patch patch,
        uint[] arguments,
        Action? nativeWork = null,
        bool skipsOriginal = false
    )
    {
        var saved = (
            NativePatchInterop.State,
            NativePatchInterop.Original,
            NativePatchInterop.OriginalCalls,
            NativePatchInterop.OwnerThread,
            Registers: NativePatchInterop.Gpr.ToArray()
        );
        NativePatchInterop.State = 0;
        NativePatchInterop.OriginalCalls = 0;
        NativePatchInterop.OwnerThread = Environment.CurrentManagedThreadId;
        for (int i = 0; i < NativePatchInterop.Gpr.Length; ++i)
            NativePatchInterop.Gpr[i] = (ulong)(0x1000 + i);
        for (int i = 0; i < arguments.Length; ++i)
            NativePatchInterop.Gpr[3 + i] = arguments[i];
        ulong[] before = NativePatchInterop.Gpr.ToArray();

        Exception? nativeFailure = null;
        NativePatchInterop.Original = () =>
        {
            try
            {
                nativeWork?.Invoke();
            }
            catch (Exception ex)
            {
                nativeFailure = ex;
            }
        };

        try
        {
            patch.Execute(new PatchContext(1));
            if (nativeFailure != null)
                throw new Exception("Nested simulated native work failed", nativeFailure);
            if (
                NativePatchInterop.OriginalCalls != (skipsOriginal ? 0 : 1)
                || (NativePatchInterop.State & 3) != (skipsOriginal ? 2 : 1)
            )
                throw new Exception($"Unexpected native outcome at {patch.Address:X8}");
            // Only the tag entry point may rewrite the candidate placement argument.
            if (!skipsOriginal)
                before[4] = NativePatchInterop.Gpr[4];
            if (
                !before.SequenceEqual(NativePatchInterop.Gpr)
                || NativePatchInterop.GuestCalls.Count != 0
                || NativePatchInterop.Writes != 0
            )
                throw new Exception("Unexpected argument, guest call or memory mutation");
            return (uint)NativePatchInterop.Gpr[4];
        }
        finally
        {
            (
                NativePatchInterop.State,
                NativePatchInterop.Original,
                NativePatchInterop.OriginalCalls,
                NativePatchInterop.OwnerThread,
                _
            ) = saved;
            saved.Registers.CopyTo(NativePatchInterop.Gpr, 0);
        }
    }

    // Enters the pen hook, whose original enters the start-animals group hook, whose original is
    // the supplied tag-entry work. The group arguments are handed to the callback so it can build
    // a matching tag call.
    private static void WithinStartAnimalPen(Patch[] hooks, Action<uint[]> tagEntry)
    {
        uint[] group = GroupArguments();
        InvokePatch(
            hooks[0],
            PenArguments(),
            () => InvokePatch(hooks[1], group, () => tagEntry(group))
        );
    }

    #region Local and server configuration

    [Fact]
    public void NativeStarterConfigurationInstallsNoHooks()
    {
        Assert.Empty(PatchStarter.Create(StarterConfiguration.Native));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("3")]
    [InlineData("""{"species":"none","tag":1}""")]
    [InlineData("""{"species":"raisant","tag":58}""")]
    [InlineData("""{"species":"random","tag":3}""")]
    [InlineData("""{"species":"raisant","tag":3.0}""")]
    [InlineData("""{"species":"none","tag":null,"tag":null}""")]
    public void InvalidLocalStarterFallsBackToNativeStarters(string startingPinata)
    {
        Assert.Equal(StarterConfiguration.Native, LocalStarter(startingPinata));
    }

    [Theory]
    [InlineData("raisant", 3u)]
    [InlineData("pretztail", 43u)]
    [InlineData("lickatoad", 44u)]
    [InlineData("syrupent", 54u)]
    [InlineData("fudgehog", 58u)]
    [InlineData("bunnycomb", 96u)]
    public void ResolvedStarterUsesTheRetailTagForItsSpecies(string species, uint tag)
    {
        StarterConfiguration config = LocalStarter($$"""{"species":"{{species}}","tag":{{tag}}}""");
        Assert.Equal(tag, config.Tag);
        Assert.Equal(3, PatchStarter.Create(config).Length);
    }

    [Fact]
    public void ServerStarterComparisonOnlyReportsRealDifferences()
    {
        StarterConfiguration none = LocalStarter("""{"species":"none","tag":null}""");
        var server = new Dictionary<string, object>
        {
            ["starting_pinata"] = JObject.Parse("""{"species":"none","tag":null}"""),
        };

        LogUtility.Warnings.Clear();
        none.CheckServer(server);
        StarterConfiguration.Native.CheckServer(null);
        Assert.Empty(LogUtility.Warnings);

        // A local choice is never replaced by the server value, but every difference is reported.
        StarterConfiguration.Native.CheckServer(server);
        none.CheckServer(null);
        server["starting_pinata"] = JObject.Parse("""{"species":"raisant","tag":3}""");
        none.CheckServer(server);
        server["starting_pinata"] = new { species = "bunnycomb", tag = 3 };
        none.CheckServer(server);
        Assert.Equal(4, LogUtility.Warnings.Count);
        Assert.Equal(StarterConfiguration.None, none);
    }

    #endregion

    #region Placement inside a start-animal pen

    [Theory]
    [InlineData("raisant", 3u, BoringPen, 43u)]
    [InlineData("pretztail", 43u, "aid_gardenfeature_pinata_pen_double", 3u)]
    [InlineData("lickatoad", 44u, "aid_gardenfeature_pinata_pen_notched", 58u)]
    [InlineData("bunnycomb", 96u, "aid_gardenfeature_pinata_pen_squaresmall", 44u)]
    public void ConfiguredStarterReplacesTheNativePlacementOnce(
        string species,
        uint tag,
        string penAsset,
        uint nativeTag
    )
    {
        ArmStartAnimalPen(penAsset);
        Patch[] hooks = PatchStarter.Create(
            LocalStarter($$"""{"species":"{{species}}","tag":{{tag}}}""")
        );
        Assert.Equal(
            new uint[] { 0x823D7C38, 0x823D7E90, 0x823D8050 },
            hooks.Select(patch => patch.Address)
        );

        WithinStartAnimalPen(
            hooks,
            group =>
            {
                Assert.Equal(tag, InvokePatch(hooks[2], TagArguments(group, nativeTag)));
                // The selector authorizes exactly one placement, then returns to native selection.
                Assert.Equal(nativeTag, InvokePatch(hooks[2], TagArguments(group, nativeTag)));
            }
        );
    }

    [Fact]
    public void ExplicitEmptyPenSuppressesThePlacementEntirely()
    {
        ArmStartAnimalPen();
        Patch[] hooks = PatchStarter.Create(StarterConfiguration.None);

        WithinStartAnimalPen(
            hooks,
            group =>
            {
                Assert.Equal(
                    3u,
                    InvokePatch(hooks[2], TagArguments(group, 3), skipsOriginal: true)
                );
                Assert.Equal(3u, InvokePatch(hooks[2], TagArguments(group, 3)));
            }
        );
    }

    [Theory]
    [InlineData(973u)]
    [InlineData(1073u)]
    [InlineData(135u)]
    public void StarterHooksLeaveDecorationPlacementsNative(uint candidateTag)
    {
        ArmStartAnimalPen();
        Patch[] hooks = PatchStarter.Create(LocalStarter(RaisantStarter));

        WithinStartAnimalPen(
            hooks,
            group =>
                Assert.Equal(candidateTag, InvokePatch(hooks[2], TagArguments(group, candidateTag)))
        );
    }

    [Fact]
    public void StarterPlacementNeedsTheFullPenAndTagGroupContext()
    {
        ArmStartAnimalPen();
        Patch[] hooks = PatchStarter.Create(LocalStarter(RaisantStarter));

        // Each entry point on its own must leave native selection untouched.
        Assert.Equal(3u, InvokePatch(hooks[2], TagArguments(GroupArguments(), 3)));
        InvokePatch(
            hooks[1],
            GroupArguments(),
            () => Assert.Equal(3u, InvokePatch(hooks[2], TagArguments(GroupArguments(), 3)))
        );
        InvokePatch(
            hooks[0],
            PenArguments(),
            () => Assert.Equal(3u, InvokePatch(hooks[2], TagArguments(GroupArguments(), 3)))
        );
    }

    [Fact]
    public void StarterScopeIsNotSharedWithAnotherManagedThread()
    {
        ArmStartAnimalPen();
        Patch[] hooks = PatchStarter.Create(LocalStarter(RaisantStarter));

        WithinStartAnimalPen(
            hooks,
            group =>
            {
                Exception? otherThreadFailure = null;
                var thread = new Thread(() =>
                {
                    try
                    {
                        Assert.Equal(3u, InvokePatch(hooks[2], TagArguments(group, 3)));
                    }
                    catch (Exception ex)
                    {
                        otherThreadFailure = ex;
                    }
                });
                thread.Start();
                thread.Join();
                if (otherThreadFailure != null)
                    throw otherThreadFailure;

                // The suspended pen on this thread still owns the starter scope.
                Assert.Equal(3u, InvokePatch(hooks[2], TagArguments(group, 43)));
            }
        );
    }

    [Theory]
    [InlineData("aid_taggroup_pinata_markerlist_startanimals")]
    [InlineData(GroupName + "_extra")]
    public void StarterHooksIgnoreADifferentTagGroup(string tagGroupName)
    {
        ArmStartAnimalPen();
        NameAt(Record + 8, tagGroupName);
        Patch[] hooks = PatchStarter.Create(LocalStarter(RaisantStarter));

        WithinStartAnimalPen(
            hooks,
            group => Assert.Equal(3u, InvokePatch(hooks[2], TagArguments(group, 3)))
        );
    }

    [Fact]
    public void StarterHooksIgnoreAnUnrecognizedPenAsset()
    {
        ArmStartAnimalPen(BoringPen + "_extra");
        Patch[] hooks = PatchStarter.Create(LocalStarter(RaisantStarter));

        WithinStartAnimalPen(
            hooks,
            group => Assert.Equal(3u, InvokePatch(hooks[2], TagArguments(group, 3)))
        );
    }

    [Fact]
    public void StarterHooksIgnoreAGardenFeatureWithADifferentSnap()
    {
        ArmStartAnimalPen();
        Patch[] hooks = PatchStarter.Create(LocalStarter(RaisantStarter));

        InvokePatch(
            hooks[0],
            PenArguments(snap: 0x26),
            () =>
                InvokePatch(
                    hooks[1],
                    GroupArguments(),
                    () => Assert.Equal(3u, InvokePatch(hooks[2], TagArguments(GroupArguments(), 3)))
                )
        );
    }

    [Theory]
    [InlineData(TutorialFlag)]
    [InlineData(JustForFunFlag)]
    public void StarterHooksIgnoreTutorialAndJustForFunGardens(uint modeFlag)
    {
        ArmStartAnimalPen();
        NativePatchInterop.Put(modeFlag, 1);
        Patch[] hooks = PatchStarter.Create(LocalStarter(RaisantStarter));

        WithinStartAnimalPen(
            hooks,
            group => Assert.Equal(3u, InvokePatch(hooks[2], TagArguments(group, 3)))
        );
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(4u)]
    [InlineData(0xA0u)]
    public void StarterHooksIgnoreAnUnexpectedGroupRecord(uint recordField)
    {
        ArmStartAnimalPen();
        NativePatchInterop.Put(Record + recordField, 0);
        Patch[] hooks = PatchStarter.Create(LocalStarter(RaisantStarter));

        WithinStartAnimalPen(
            hooks,
            group => Assert.Equal(3u, InvokePatch(hooks[2], TagArguments(group, 3)))
        );
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(5)]
    public void StarterHooksIgnoreAPlacementThatDoesNotBelongToTheGroup(int tagArgumentIndex)
    {
        ArmStartAnimalPen();
        Patch[] hooks = PatchStarter.Create(LocalStarter(RaisantStarter));

        WithinStartAnimalPen(
            hooks,
            group =>
            {
                uint[] tag = TagArguments(group, 3);
                tag[tagArgumentIndex]++;
                Assert.Equal(3u, InvokePatch(hooks[2], tag));
            }
        );
    }

    #endregion

    #region Bridge failure recovery

    [Theory]
    [InlineData(5u, Asset)]
    [InlineData(5u, Record + 8)]
    [InlineData(1u, 4)]
    [InlineData(1u, 9)]
    public void StarterHooksKeepNativeSelectionWhenAContextReadFails(uint operation, uint argument)
    {
        ArmStartAnimalPen();
        Patch[] hooks = PatchStarter.Create(LocalStarter(RaisantStarter));
        NativePatchInterop.FailAccess = (failed, target) =>
            failed == operation && target == argument;

        WithinStartAnimalPen(
            hooks,
            group => Assert.Equal(3u, InvokePatch(hooks[2], TagArguments(group, 3)))
        );
    }

    [Theory]
    [InlineData(RaisantStarter)]
    [InlineData("""{"species":"none","tag":null}""")]
    public void StarterHooksKeepNativeSelectionWhenTheirRewriteFails(string startingPinata)
    {
        ArmStartAnimalPen();
        Patch[] hooks = PatchStarter.Create(LocalStarter(startingPinata));
        NativePatchInterop.FailAccess = (operation, _) => operation == 2 || operation == 8;

        WithinStartAnimalPen(
            hooks,
            group => Assert.Equal(3u, InvokePatch(hooks[2], TagArguments(group, 3)))
        );
    }

    // A replacement makes one original call; an empty pen makes one skip call. The first attempt
    // at that outcome fails, and the recovery path completes the guest operation exactly once.
    [Theory]
    [InlineData(RaisantStarter, 7u)]
    [InlineData("""{"species":"none","tag":null}""", 8u)]
    public void StarterHooksStillReachTheNativeOutcomeOnceAfterATransientFailure(
        string startingPinata,
        uint failingOperation
    )
    {
        ArmStartAnimalPen();
        Patch[] hooks = PatchStarter.Create(LocalStarter(startingPinata));

        WithinStartAnimalPen(
            hooks,
            group =>
            {
                // Only the tag entry's first native outcome attempt fails.
                int attempts = 0;
                NativePatchInterop.FailAccess = (operation, _) =>
                    operation == failingOperation && ++attempts == 1;
                try
                {
                    Assert.Equal(3u, InvokePatch(hooks[2], TagArguments(group, 3)));
                }
                finally
                {
                    NativePatchInterop.FailAccess = null;
                }
            }
        );
    }

    [Fact]
    public void StarterHooksCompleteTheValidatedReplacementWhenArgumentRollbackFails()
    {
        ArmStartAnimalPen();
        Patch[] hooks = PatchStarter.Create(LocalStarter(RaisantStarter));
        const uint nativeStarterTag = 43; // Pretztail
        const uint replacementTag = 3; // Raisant
        const uint writeRegisterOperation = 2;
        const uint callOriginalOperation = 7;

        WithinStartAnimalPen(
            hooks,
            group =>
            {
                int registerWrites = 0;
                int originalAttempts = 0;

                // The replacement write succeeds, but the first original call and the
                // subsequent attempt to restore the native starter tag both fail.
                NativePatchInterop.FailAccess = (operation, _) =>
                    (operation == writeRegisterOperation && ++registerWrites == 2)
                    || (operation == callOriginalOperation && ++originalAttempts == 1);

                try
                {
                    uint result = InvokePatch(
                        hooks[2],
                        TagArguments(group, nativeStarterTag),
                        () => Assert.Equal((ulong)replacementTag, NativePatchInterop.Gpr[4])
                    );

                    // InvokePatch also verifies that the native original completes exactly once.
                    Assert.Equal(replacementTag, result);
                    Assert.Equal(2, registerWrites);
                    Assert.Equal(2, originalAttempts);
                }
                finally
                {
                    NativePatchInterop.FailAccess = null;
                }
            }
        );
    }

    [Fact]
    public void StarterHooksNeverRetryAnOriginalThatThrew()
    {
        ArmStartAnimalPen();
        Patch[] hooks = PatchStarter.Create(LocalStarter(RaisantStarter));
        uint[] group = GroupArguments();

        WithinStartAnimalPen(
            hooks,
            _ =>
            {
                NativePatchInterop.ThrowOriginal = true;
                try
                {
                    Assert.Equal(3u, InvokePatch(hooks[2], TagArguments(group, 3)));
                }
                finally
                {
                    NativePatchInterop.ThrowOriginal = false;
                }
            }
        );

        // The same holds for an outer entry point, and a later entry still works normally.
        NativePatchInterop.ThrowOriginal = true;
        try
        {
            InvokePatch(hooks[0], PenArguments());
        }
        finally
        {
            NativePatchInterop.ThrowOriginal = false;
        }

        InvokePatch(
            hooks[0],
            PenArguments(),
            () =>
            {
                NativePatchInterop.ThrowOriginal = true;
                try
                {
                    InvokePatch(hooks[1], GroupArguments());
                }
                finally
                {
                    NativePatchInterop.ThrowOriginal = false;
                }
                Assert.Equal(3u, InvokePatch(hooks[2], TagArguments(GroupArguments(), 3)));
            }
        );
    }

    #endregion
}
