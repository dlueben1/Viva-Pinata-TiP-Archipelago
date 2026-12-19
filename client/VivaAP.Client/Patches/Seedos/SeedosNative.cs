namespace VivaAP.Client.Patches.Seedos;

// Retail guest contracts. No native row/descriptor pointer is retained across guest callbacks.
internal static class SeedosNative
{
    internal const uint NullSelection = 1;
    internal const uint ActorTag = 0x183;
    internal const uint MinimumGuestPointer = 0x10000;
    internal const uint ActorPointerOffset = 0x68;
    internal const uint ActorTagOffset = 0x84;
    internal const uint ScenePointerOffset = 0xAA8;
    internal const uint TalkRootPointerOffset = 0xF8;
    internal const uint ControlPointerOffset = 0x4A00;
    internal const uint TalkScenePointerOffset = 0x8E4;
    internal const uint LocalPlayerAddress = 0x83DBED50;
    internal const uint TutorialPlayerAddress = 0x83DBED64;
    internal const uint TutorialModeAddress = 0x83DBED7C;
    internal const uint JustForFunModeAddress = 0x83DBED80;
    internal const uint PlayerStateOffset = 8;
    internal const uint PlayerXpOffset = 0x10;
    internal const uint FindControllerArgumentCount = 2;
    internal const uint WeedSubstateArgumentCount = 2;
    internal const uint FinishWeedsSubstate = 0x2B;
    internal const uint FindControllerListOffset = 0xEC;
    internal const uint FindControllerSearchArgument = 0x8A;
    internal const uint SelectedTagOffset = 0x149C;
    internal const uint WeedsRequestFirst = 0x4B6;
    internal const uint WeedsRequestSecond = 0x4B7;
    internal const uint WeedsWaitForTalkRequest = 0x4B8;
    internal const uint OrdinaryClassification = 0;
    internal const uint WeedClassification = 1;
    internal static readonly GuestFunction FindController = new(0x8225E990, (int)FindControllerArgumentCount);
    internal static readonly GuestFunction WeedSubstate = new(0x824941B8, (int)WeedSubstateArgumentCount);

    internal static uint Actor(PatchContext c, uint strategy) => c.ReadPointer(PatchContext.Add(strategy, ActorPointerOffset));
    internal static bool IsSeedos(PatchContext c, uint actor) => actor >= MinimumGuestPointer && actor <= uint.MaxValue - ActorTagOffset &&
        c.TryReadUInt32(actor + ActorTagOffset, out uint tag) && tag == ActorTag;
    internal static uint Scene(PatchContext c, uint actor) => c.ReadPointer(PatchContext.Add(actor, ScenePointerOffset));
    internal static uint TalkScene(PatchContext c, uint actor)
    {
        uint root = c.ReadPointer(PatchContext.Add(actor, TalkRootPointerOffset));
        uint control = c.ReadPointer(PatchContext.Add(root, ControlPointerOffset));
        return c.ReadPointer(PatchContext.Add(control, TalkScenePointerOffset));
    }
    private static uint Player(PatchContext c)
    {
        uint player = c.ReadUInt32(LocalPlayerAddress);
        if (c.ReadUInt32(TutorialModeAddress) != 0 || c.ReadUInt32(JustForFunModeAddress) != 0)
        {
            uint tutorial = c.ReadUInt32(TutorialPlayerAddress);
            if (tutorial != 0) player = tutorial;
        }
        return PatchContext.GuestAddress(player);
    }
    internal static int Xp(PatchContext c)
    {
        uint player = Player(c);
        return c.ReadUInt32(PatchContext.Add(player, PlayerStateOffset)) == 0 ? 0 : unchecked((int)c.ReadUInt32(PatchContext.Add(player, PlayerXpOffset)));
    }
    internal static void FinishWeeds(PatchContext c, uint strategy) => c.CallGuest(WeedSubstate, [strategy, FinishWeedsSubstate]);
}
