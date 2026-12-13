namespace VivaAP.Client.Patches.MainMenu;

// Main menu sign restriction patches. The guest entry contracts, actor tags and the
// shared restriction helpers live in MainMenuAvailability.

#region Sign setup

internal sealed class PatchMainMenuSetup : Patch
{
    public override uint Address => 0x823D2250;

    public override void Execute(PatchContext context)
    {
        uint controller = context.GetGuestAddress(3);
        context.CallOriginal(); // Native initialization and permitted options stay intact.

        for (uint i = 0; i < MainMenuAvailability.SignCount; ++i)
        {
            uint actor = context.ReadUInt32(PatchContext.Add(controller, MainMenuAvailability.SignPointers + 4 * i));
            if (actor == 0) continue;
            uint tag = context.ReadUInt32(PatchContext.Add(actor, MainMenuAvailability.ActorTag));
            if (MainMenuAvailability.IsRestricted(tag))
                MainMenuAvailability.RestrictSign(context, actor);
        }
    }

    public override void OnFailure(PatchContext context) =>
        Environment.FailFast("Main menu restriction setup failed; availability may be inconsistent.");
}

#endregion

#region Sign selection

internal sealed class PatchMainMenuSelection : Patch
{
    public override uint Address => 0x823D2F48;

    public override void Execute(PatchContext context)
    {
        uint controller = context.GetGuestAddress(3);
        uint actor = context.GetGuestAddress(4);
        uint tag = context.ReadUInt32(PatchContext.Add(actor, MainMenuAvailability.ActorTag));
        if (!MainMenuAvailability.IsRestricted(tag) || !MainMenuAvailability.OwnsSign(context, controller, actor))
        {
            context.CallOriginal();
            return;
        }

        // Connectivity polling may have changed ability53 since setup. Reapply permission
        // immediately before native selection, without touching progression/profile stats.
        MainMenuAvailability.RestrictSign(context, actor);
        if (tag != MainMenuAvailability.JustForFun)
        {
            context.CallOriginal(); // Native locked Credits / LIVE / System Link branches.
            return;
        }

        // JFF has no native locked arm. Reuse the Credits rejection's popup, duplicate
        // guard and callback (823D4B28 clears controller+43C on dismissal).
        uint popup = PatchContext.Add(controller, MainMenuAvailability.PopupHandle);
        context.SkipOriginal(); // Void entry; its caller still consumes the action.
        if (context.ReadUInt32(popup) == uint.MaxValue)
            context.CallGuest(MainMenuAvailability.ShowLockedPopup,
                [0, popup, controller, 0xEF, 0xFFFFFFFF823D4B28UL, controller]);
    }

    public override void OnFailure(PatchContext context) =>
        Environment.FailFast("Main menu selection restriction failed; refusing unrestricted selection.");
}

#endregion

#region Sign presentation

// Required beyond setup/selection: mode6 polls connectivity and calls this helper to
// restore the online signs' base textures at 823D1200/124C. Keep their native cross.
internal sealed class PatchMainMenuPresentation : Patch
{
    public override uint Address => 0x823D0F60;

    public override void Execute(PatchContext context)
    {
        uint actor = context.GetGuestAddress(3);
        uint tag = context.ReadUInt32(PatchContext.Add(actor, MainMenuAvailability.ActorTag));
        if (MainMenuAvailability.IsRestricted(tag))
            context.SetGpr(4, 0);
        context.CallOriginal();
    }

    public override void OnFailure(PatchContext context) =>
        Environment.FailFast("Main menu disabled presentation failed; availability may be inconsistent.");
}

#endregion
