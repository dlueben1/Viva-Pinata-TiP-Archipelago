using VivaAP.Client.Interop;
using VivaAP.Client.Patches;
using VivaAP.Client.Patches.MainMenu;
using Xunit;

namespace VivaAP.RegressionTests;

// The main menu selection hook must never block ordinary single-player entry, including
// before the Archipelago connection exists.
public class MainMenuTests
{
    private const uint GardenSignTag = 0x87A;

    [Fact]
    public void OrdinaryGardenSignKeepsNativeSelection()
    {
        var selection = new Patch_MainMenuSelection();
        NativePatchInterop.Reset(selection.Address);
        NativePatchInterop.Gpr[3] = NativePatchInterop.Controller;
        NativePatchInterop.Gpr[4] = NativePatchInterop.Actor;
        NativePatchInterop.Put(NativePatchInterop.Controller + MainMenuAvailability.SignPointers,
            NativePatchInterop.Actor);
        NativePatchInterop.Put(NativePatchInterop.Actor + MainMenuAvailability.ActorTag, GardenSignTag);

        selection.Execute(new PatchContext(1));

        Assert.Equal(1, NativePatchInterop.OriginalCalls);
        Assert.Empty(NativePatchInterop.GuestCalls);
    }

    [Fact]
    public void RestrictedMenuTagOutsideTheControllerSignTableKeepsNativeSelection()
    {
        var selection = new Patch_MainMenuSelection();
        NativePatchInterop.Reset(selection.Address);
        NativePatchInterop.Gpr[3] = NativePatchInterop.Controller;
        NativePatchInterop.Gpr[4] = NativePatchInterop.Actor;
        NativePatchInterop.Put(NativePatchInterop.Controller + MainMenuAvailability.SignPointers,
            NativePatchInterop.Actor + 0x10);
        NativePatchInterop.Put(NativePatchInterop.Actor + MainMenuAvailability.ActorTag,
            MainMenuAvailability.Credits);

        selection.Execute(new PatchContext(1));

        Assert.Equal(1, NativePatchInterop.OriginalCalls);
        Assert.Empty(NativePatchInterop.GuestCalls);
    }
}
