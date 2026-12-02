using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;
using VivaAP.Client.Interop;
using VivaAP.Client.Utils;

namespace VivaAP.Client.Patches.Notifications;

internal static class NotificationNative
{
    private static readonly GuestFunction Allocate = new(0x82223CC0, 1);
    private static readonly GuestFunction Free = new(0x82223DC0, 1);
    private static readonly GuestFunction NewArgs = new(0x825B4F30, 0);
    private static readonly GuestFunction AddText = new(0x825B5128, 3);
    private static readonly GuestFunction ReleaseArgs = new(0x825B4F78, 1);
    private static readonly GuestFunction AddAlert = new(0x825D6D88, 3);
    private static readonly GuestFunction CanShow = new(0x825B03C8, 0);
    private static readonly GuestFunction Enabled = new(0x8262EAD0, 1);
    private static readonly GuestFunction Loading = new(0x825D7230, 1);
    private static readonly ConcurrentDictionary<(uint Bar, uint Handle), string> Previews = new();
    [ThreadStatic] private static NativeNotifications.Request? adding;
    [ThreadStatic] private static uint addingBar;
    private static int draining;
    private static volatile bool faulted;
    private const long DispatchRetryMs = 250;
    private static long nextDispatchAttempt;
    private static long lastDeferredLog;

    internal static readonly GuestFunction[] Dependencies =
        [Allocate, Free, NewArgs, AddText, ReleaseArgs, AddAlert, CanShow, Enabled, Loading];

    internal static Patch[] Create()
    {
        // Temporary A/B switch: skips only the three presentation hooks; AP receipts, grants and checks are unaffected.
        if (Environment.GetEnvironmentVariable("AP_NOTIFICATION_DISABLE") == "1")
        {
            NativeNotifications.Log("AP_NOTIFICATION_DISABLE=1: native notification hooks not installed.");
            return [];
        }
        Patch[] patches = [new Patch_NotificationTick(), new Patch_NotificationDestroy(), new Patch_NotificationSubject()];
        if (patches.Any(p => NativePatchInterop.IsHookable(p.Address) == 0) ||
            Dependencies.Any(f => NativePatchInterop.IsHookable(f.Address) == 0))
        {
            NativeNotifications.Log("native UI entries unavailable; notifications disabled. AP processing remains enabled.");
            return [];
        }
        return patches;
    }

    // One validated read of a small block. Empty when it cannot be mapped as one range, in which
    // case Field falls back to the original single-field read (same errors and short-circuiting).
    private static ReadOnlySpan<byte> ReadBlock(PatchContext context, uint address, Span<byte> buffer) =>
        context.TryReadBytes(address, buffer) ? buffer : default;

    private static uint Field(PatchContext context, ReadOnlySpan<byte> block, uint blockAddress, uint address) =>
        block.IsEmpty ? context.ReadUInt32(address)
            : BinaryPrimitives.ReadUInt32BigEndian(block[(int)(address - blockAddress)..]);

    private static bool ModeFlagsSet(PatchContext context)
    {
        Span<byte> buffer = stackalloc byte[8];
        var modes = ReadBlock(context, 0x83DBED7C, buffer);
        return Field(context, modes, 0x83DBED7C, 0x83DBED7C) != 0 || Field(context, modes, 0x83DBED7C, 0x83DBED80) != 0;
    }

    private static bool SubjectIdle(PatchContext context, uint subject, out string reason)
    {
        reason = "subject unavailable";
        if (subject == 0) return false;
        uint start = subject + 0x1DC;
        Span<byte> buffer = stackalloc byte[0x34]; // 0x1DC..0x210
        var block = ReadBlock(context, start, buffer);
        uint state = Field(context, block, start, subject + 0x1DC);
        if (state != 1)
        {
            reason = "subject preview active";
            return false;
        }
        reason = "subject queue/helper busy";
        return Field(context, block, start, subject + 0x1E0) == Field(context, block, start, subject + 0x1E4) &&
            Field(context, block, start, subject + 0x1F8) != 0 && Field(context, block, start, subject + 0x1FC) != 0 &&
            Field(context, block, start, subject + 0x208) == 0 && Field(context, block, start, subject + 0x20C) == 0;
    }

    private static bool Ready(PatchContext context, uint bar, uint owner, uint handle, out string reason)
    {
        using var perfScope = PerfProfiler.Time(PerfProfiler.Stat.Ready);
        reason = "garden/UI unavailable";
        if (context.ReadUInt32(bar) != 0x8214D970 || owner == 0 ||
            context.ReadUInt32(bar + 0x20) != owner || context.ReadUInt32(bar + 0x178) != handle ||
            handle == uint.MaxValue || ModeFlagsSet(context))
            return false;
        uint player = context.ReadUInt32(0x83DBED50);
        uint game = context.ReadUInt32(owner + 0x64);
        if (player == 0 || context.ReadUInt32(player + 0x1E6C) != 1 || game == 0 ||
            context.ReadUInt32(game + 0x84) != 1 || context.ReadUInt32(0x83DBECC0) != 0)
            return false;
        uint start = bar + 0x264;
        Span<byte> buffer = stackalloc byte[0x20]; // 0x264..0x284; no guest call before the last use
        var bits = ReadBlock(context, start, buffer);
        reason = "bar rearranging";
        if (Field(context, bits, start, bar + 0x264) != 0) return false;
        reason = "bar selected";
        if (Field(context, bits, start, bar + 0x268) != 0) return false;
        reason = "Pip/camera inspection active";
        if (Field(context, bits, start, bar + 0x26C) != 0) return false;
        reason = "bar moving";
        if (Field(context, bits, start, bar + 0x280) != 0) return false;
        reason = "native pending backlog";
        if (Field(context, bits, start, bar + 0x27C) != 0) return false;
        if (!SubjectIdle(context, Field(context, bits, start, bar + 0x270), out reason) ||
            !SubjectIdle(context, Field(context, bits, start, bar + 0x274), out reason)) return false;

        // AddAlert owns the eight-slot capacity decision, native eviction and pending
        // admission. Displayed-card counts are not an AP readiness requirement.
        reason = "native presentation disabled/loading";
        return context.CallGuest(CanShow, []) != 0 &&
            context.CallGuest(Enabled, [context.ReadUInt32(bar + 4)]) != 0 &&
            context.CallGuest(Loading, [bar]) == 0;
    }

    internal static bool TryBeginTick()
    {
        if (faulted || !NativeNotifications.HasPending ||
            Environment.TickCount64 < Volatile.Read(ref nextDispatchAttempt) ||
            Interlocked.CompareExchange(ref draining, 1, 0) != 0) return false;
        long now = Environment.TickCount64;
        if (now < Volatile.Read(ref nextDispatchAttempt))
        {
            Volatile.Write(ref draining, 0);
            return false;
        }
        // Admission is host-only and happens before even capturing the guest bar.
        // Busy UI must not repeat dozens of bridge/VirtualQuery reads every frame.
        Volatile.Write(ref nextDispatchAttempt, now + DispatchRetryMs);
        return true;
    }

    internal static void EndTick() => Volatile.Write(ref draining, 0);

    internal static void Tick(PatchContext context, uint bar, uint owner, uint handle)
    {
        using var perfScope = PerfProfiler.Time(PerfProfiler.Stat.Tick);
        try
        {
            if (!Ready(context, bar, owner, handle, out var reason))
            {
                long now = Environment.TickCount64;
                if (now - lastDeferredLog >= 30_000)
                {
                    lastDeferredLog = now;
                    NativeNotifications.Log($"dispatch deferred: {reason}.");
                }
                return;
            }
            var request = NativeNotifications.Take();
            if (request == null || !NativeNotifications.CanDisplay(request)) return;
            Submit(context, bar, handle, request); // At most one per qualified natural UI tick.
        }
        catch (Exception ex)
        {
            // The original tick has completed. Never replay a partially submitted card or let
            // presentation failures escape into AP item/check handlers.
            faulted = true;
            NativeNotifications.Log($"native dispatch disabled for this process after uncertain failure: {ex.Message}");
        }
    }

    private static void Submit(PatchContext context, uint bar, uint barHandle, NativeNotifications.Request request)
    {
        using var perfScope = PerfProfiler.Time(PerfProfiler.Stat.Submit);
        byte[] text = Encoding.BigEndianUnicode.GetBytes(request.Body + '\0');
        uint size = checked(0x58u + (uint)text.Length);
        uint scratch = 0, args = 0;
        bool scratchKnown = false, argsKnown = false, helpersReturned = true;
        try
        {
            helpersReturned = false;
            uint allocation = (uint)context.CallGuest(Allocate, [size]);
            helpersReturned = true;
            if (allocation == 0) { NativeNotifications.Log("guest allocation refused; card omitted."); return; }
            scratch = PatchContext.GuestAddress(allocation);
            scratchKnown = true;
            if ((scratch & 7) != 0) throw new InvalidOperationException("Guest scratch is not eight-byte aligned.");
            var buffer = new byte[size];
            void Put(int offset, uint value) => BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset, 4), value);
            Put(0, barHandle);
            Put(8, 1); // remains
            Put(0x10, 1); // allowClear; no automatic presentation, timeout, actors or callbacks
            Put(0x18, scratch + 0x4C);
            Put(0x24, scratch + 0x50);
            Put(0x2C, 416); // Helper_jeffe, existing 0264B3941F8F0119 icon and Pip portrait
            Put(0x4C, uint.MaxValue);
            BinaryPrimitives.WriteUInt64BigEndian(buffer.AsSpan(0x50, 8), 0x86E8FAB832C90017);
            text.CopyTo(buffer, 0x58);
            context.WriteBytes(scratch, buffer);
            helpersReturned = false;
            uint list = (uint)context.CallGuest(NewArgs, []);
            helpersReturned = true;
            if (list == 0) { NativeNotifications.Log("argument allocation refused; card omitted."); return; }
            args = PatchContext.GuestAddress(list);
            argsKnown = true;
            helpersReturned = false;
            context.CallGuest(AddText, [args, scratch + 0x58, (ulong)request.Body.Length]);
            helpersReturned = true;
            context.WriteUInt32(scratch + 0x34, args);
            if (!NativeNotifications.CanDisplay(request)) return;
            adding = request;
            addingBar = barHandle; // Immediate preview can run inside AddAlert, before it returns.
            helpersReturned = false;
            long perfAddAlert = PerfProfiler.Begin();
            context.CallGuest(AddAlert, [bar, 0x86, scratch]);
            PerfProfiler.End(PerfProfiler.Stat.AddAlert, perfAddAlert);
            helpersReturned = true;
            uint handle = context.ReadUInt32(scratch + 0x4C);
            if (handle == uint.MaxValue)
            {
                NativeNotifications.Log("native scene creation refused; card omitted.");
                return;
            }
            if (!Contains(context, bar, handle))
                throw new InvalidOperationException($"Created handle {handle:X8} absent from native queues.");
            Previews[(barHandle, handle)] = request.Preview;
            PrunePreviews(context, bar, barHandle);
            PerfProfiler.CountSubmitted();
            NativeNotifications.Log($"submitted Jeffe card {handle:X8}, bar {barHandle:X8}, pending={context.ReadUInt32(bar + 0x27C) != 0}, body={request.Body.Length} UTF-16 units.");
        }
        finally
        {
            adding = null;
            addingBar = 0;
            // Only known caller-owned buffers after ordinary helper returns. Native Character,
            // Pip and preview each own their deep copies. An uncertain guest call has no rollback.
            if (helpersReturned)
            {
                if (argsKnown) context.CallGuest(ReleaseArgs, [args]);
                if (scratchKnown) context.CallGuest(Free, [scratch]);
            }
        }
    }

    private static bool Contains(PatchContext context, uint bar, uint handle)
    {
        using var perfScope = PerfProfiler.Time(PerfProfiler.Stat.Contains);
        Span<byte> headBuffer = stackalloc byte[0x24]; // list heads at +0x25C and +0x27C
        var heads = ReadBlock(context, bar + 0x25C, headBuffer);
        Span<byte> linkBuffer = stackalloc byte[8]; // node +4 (next) and +8 (handle)
        foreach (uint head in new uint[] { 0x25C, 0x27C })
        {
            uint node = Field(context, heads, bar + 0x25C, bar + head);
            for (int i = 0; node != 0 && i < 8; i++)
            {
                var link = ReadBlock(context, node + 4, linkBuffer);
                if (Field(context, link, node + 4, node + 8) == handle) return true;
                node = Field(context, link, node + 4, node + 4);
            }
        }
        return false;
    }

    private static void PrunePreviews(PatchContext context, uint bar, uint barHandle)
    {
        using var perfScope = PerfProfiler.Time(PerfProfiler.Stat.Prune);
        // Only after submission: eviction/dismissal must not leave unbounded host
        // entries, but waiting for dispatch requires no card-list traversal at all.
        // Normally at most eight displayed cards plus the one newly pending card.
        Span<uint> live = stackalloc uint[9];
        int count = 0;
        Span<byte> headBuffer = stackalloc byte[0x24]; // list heads at +0x25C and +0x27C
        var heads = ReadBlock(context, bar + 0x25C, headBuffer);
        Span<byte> linkBuffer = stackalloc byte[8]; // node +4 (next) and +8 (handle)
        foreach (uint head in new uint[] { 0x25C, 0x27C })
        {
            uint node = Field(context, heads, bar + 0x25C, bar + head);
            while (node != 0 && count < live.Length)
            {
                var link = ReadBlock(context, node + 4, linkBuffer);
                live[count++] = Field(context, link, node + 4, node + 8);
                node = Field(context, link, node + 4, node + 4);
            }
            if (node != 0) return; // Do not prune from an incomplete snapshot.
        }
        foreach (var entry in Previews)
            if (entry.Key.Bar == barHandle && !live[..count].Contains(entry.Key.Handle))
                Previews.TryRemove(entry.Key, out _);
    }

    internal static void Destroy(uint barHandle)
    {
        foreach (var entry in Previews)
            if (entry.Key.Bar == barHandle) Previews.TryRemove(entry.Key, out _);
        NativeNotifications.Log($"bar {barHandle:X8} destroyed; native card tracking cleared, queued requests retained for the next garden.");
    }

    internal static void ShortPreview(PatchContext context, uint card, uint outputArgs)
    {
        using var perfScope = PerfProfiler.Time(PerfProfiler.Stat.ShortPreview);
        if (context.ReadUInt32(card) != 0x8214CE70) return;
        uint start = card + 0x408;
        Span<byte> buffer = stackalloc byte[0x50]; // 0x408..0x458
        var block = ReadBlock(context, start, buffer);
        if (Field(context, block, start, card + 0x43C) != 0 || Field(context, block, start, card + 0x454) != 416 ||
            Field(context, block, start, card + 0x448) != 0 || Field(context, block, start, card + 0x44C) != 0 ||
            Field(context, block, start, card + 0x440) != 0x86E8FAB8 ||
            Field(context, block, start, card + 0x444) != 0x32C90017) return;
        uint bar = Field(context, block, start, card + 0x408), handle = context.ReadUInt32(card + 0x178);
        string? preview = Previews.TryGetValue((bar, handle), out var existing) ? existing :
            addingBar == bar ? adding?.Preview : null;
        if (preview == null) return;
        // The original subject virtual produced a fresh type-3 text argument. Change only that
        // caller-owned copy; self+450 and the inspected Pip retain the full expanded message.
        Span<byte> list = stackalloc byte[0x14];
        context.ReadBytes(outputArgs, list);
        if (BinaryPrimitives.ReadUInt16BigEndian(list[0x10..]) != 1) return;
        uint arg = context.ReadPointer(BinaryPrimitives.ReadUInt32BigEndian(list));
        Span<byte> argBuffer = stackalloc byte[12]; // type, text pointer, length
        var argBlock = ReadBlock(context, arg, argBuffer);
        if (Field(context, argBlock, arg, arg) != 3 || Field(context, argBlock, arg, arg + 8) < preview.Length) return;
        uint text = PatchContext.GuestAddress(Field(context, argBlock, arg, arg + 4));
        context.WriteBytes(text, Encoding.BigEndianUnicode.GetBytes(preview + '\0'));
        context.WriteUInt32(arg + 8, (uint)preview.Length);
    }
}

internal sealed class Patch_NotificationTick : Patch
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

internal sealed class Patch_NotificationDestroy : Patch
{
    public override uint Address => 0x825D4F20;
    public override void Execute(PatchContext context)
    {
        NotificationNative.Destroy(context.ReadUInt32(context.GetGuestAddress(3) + 0x178));
        context.CallOriginal();
    }
}

internal sealed class Patch_NotificationSubject : Patch
{
    public override uint Address => 0x825CF5B0;
    public override void Execute(PatchContext context)
    {
        uint card = context.GetGuestAddress(3), args = context.GetGuestAddress(5);
        context.CallOriginal();
        NotificationNative.ShortPreview(context, card, args);
    }
}
