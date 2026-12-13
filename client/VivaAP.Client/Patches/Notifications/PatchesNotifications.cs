namespace VivaAP.Client.Patches.Notifications;

// Archipelago notification card presentation patches. The guest notification-bar
// contracts, readiness checks and card submission live in NotificationNative.

#region Notification card presentation

internal sealed class PatchNotificationTick : Patch
{
    public override uint Address => 0x825D54F0;
    public override void Execute(PatchContext context)
    {
        if (!NotificationNative.TryBeginTick())
        {
            context.CallOriginal();
            return;
        }
        try
        {
            uint bar = context.GetGuestAddress(3);
            uint owner = context.ReadUInt32(bar + 0x20), handle = context.ReadUInt32(bar + 0x178);
            context.CallOriginal(); // Preserve original f1 and all arguments, exactly once.
            NotificationNative.Tick(context, bar, owner, handle);
        }
        finally { NotificationNative.EndTick(); }
    }
}

internal sealed class PatchNotificationDestroy : Patch
{
    public override uint Address => 0x825D4F20;
    public override void Execute(PatchContext context)
    {
        NotificationNative.Destroy(context.ReadUInt32(context.GetGuestAddress(3) + 0x178));
        context.CallOriginal();
    }
}

internal sealed class PatchNotificationSubject : Patch
{
    public override uint Address => 0x825CF5B0;
    public override void Execute(PatchContext context)
    {
        uint card = context.GetGuestAddress(3), args = context.GetGuestAddress(5);
        context.CallOriginal();
        NotificationNative.ShortPreview(context, card, args);
    }
}

#endregion
