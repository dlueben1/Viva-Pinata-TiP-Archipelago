namespace VivaAP.Client.Patches.StartingPinata;

internal sealed class StarterPatch : Patch
{
    private const uint AddFeature = 0x823D7C38, AddGroup = 0x823D7E90, AddTag = 0x823D8050;
    private const uint Tutorial = 0x83DBED7C, JustForFun = 0x83DBED80;
    private readonly StarterConfiguration choice;
    private long lastWarning;
    public override uint Address { get; }
    private StarterPatch(uint address, StarterConfiguration choice) => (Address, this.choice) = (address, choice);

    internal static Patch[] Create(StarterConfiguration choice) => choice == StarterConfiguration.Native
        ? [] : [new StarterPatch(AddFeature, choice), new StarterPatch(AddGroup, choice), new StarterPatch(AddTag, choice)];

    // Valid only while call_next is executing on this thread. A pen has no
    // Record yet. A group authorizes one direct child with these exact vectors.
    private readonly record struct Scope(uint Controller, uint Scene, uint Record = 0, uint Position = 0, uint Rotation = 0);
    [ThreadStatic] private static Scope active;

    public override void Execute(PatchContext c)
    {
        var parent = active;
        active = default; // Nested nonmatches and their originals are barriers too.
        try
        {
            if (Address == AddFeature)
                active = Pen(c);
            else if (Address == AddGroup && parent.Controller != 0 && parent.Record == 0)
                active = Group(c, parent);
            else if (Address == AddTag && parent.Record != 0 && Matches(c, parent))
            {
                parent = default; // Consume this selector's one placement.
                Place(c);
                return;
            }
            c.CallOriginal();
            if (Address == AddGroup && active.Record != 0)
                Warn("No matching placement observed. Native selection left unchanged.");
        }
        catch (Exception ex)
        {
            active = default;
            if (c.HasOutcome)
                Warn($"Native outcome already started. No retry. {ex.Message}");
            else
            {
                Warn($"Using native starter behavior. {ex.Message}");
                c.CallOriginal();
            }
        }
        finally { active = parent; }
    }

    private static Scope Pen(PatchContext c)
    {
        if ((ushort)c.GetGpr(7) != 0x22 || c.ReadUInt32(Tutorial) != 0 || c.ReadUInt32(JustForFun) != 0)
            return default;
        uint controller = c.GetGuestAddress(3), scene = c.GetGuestAddress(4);
        if (c.ReadUInt32(PatchContext.Add(controller, 0x6C)) != scene || c.ReadUInt32(c.GetGuestAddress(6)) >> 16 != 0x22)
            throw new InvalidDataException("Pen marker or controller scene mismatch.");
        Span<byte> asset = stackalloc byte[128];
        c.ReadBytes(c.GetGuestAddress(5), asset);
        var name = NameBytes(asset);
        if (!name.SequenceEqual("aid_gardenfeature_pinata_pen_boring"u8) &&
            !name.SequenceEqual("aid_gardenfeature_pinata_pen_double"u8) &&
            !name.SequenceEqual("aid_gardenfeature_pinata_pen_notched"u8) &&
            !name.SequenceEqual("aid_gardenfeature_pinata_pen_squaresmall"u8))
            throw new InvalidDataException("Unrecognized pen asset.");
        return new(controller, scene);
    }

    private static ReadOnlySpan<byte> NameBytes(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        return end < 0 ? throw new InvalidDataException("Unterminated asset name.") : bytes[..end];
    }

    private static Scope Group(PatchContext c, Scope pen)
    {
        uint record = c.GetGuestAddress(4);
        if (c.GetGuestAddress(3) != pen.Controller || c.GetGuestAddress(5) != pen.Scene ||
            c.ReadUInt32(record) != 0xA4 || c.ReadUInt32(PatchContext.Add(record, 4)) != 3 ||
            c.ReadUInt32(PatchContext.Add(record, 0xA0)) != 1)
            throw new InvalidDataException("Unexpected pen group record or scene.");
        Span<byte> asset = stackalloc byte[128];
        c.ReadBytes(PatchContext.Add(record, 8), asset);
        if (!NameBytes(asset).SequenceEqual("aid_taggroup_pinata_gardenfeature_startanimals"u8))
            throw new InvalidDataException("Unrecognized pen tag group.");
        return new(pen.Controller, pen.Scene, record, c.GetGuestAddress(6), c.GetGuestAddress(7));
    }

    private static bool Matches(PatchContext c, Scope group) =>
        c.GetGuestAddress(3) == group.Controller && c.GetGuestAddress(5) == group.Scene &&
        c.GetGuestAddress(6) == group.Position && c.GetGuestAddress(7) == group.Rotation &&
        c.GetGuestAddress(8) == PatchContext.Add(group.Record, 0x88) &&
        c.GetGuestAddress(9) == PatchContext.Add(group.Record, 0x94);

    private void Place(PatchContext c)
    {
        ulong original = c.GetGpr(4);
        if (!StarterConfiguration.IsStarter(original))
            throw new InvalidDataException($"Unexpected native tag {original}.");
        if (choice == StarterConfiguration.None)
        {
            // 823D8038 calls a void function. 823D803C resumes with the same
            // group release as the native no-placement path. No result needed.
            c.SkipOriginal();
            return;
        }
        if (choice.Tag is not uint tag || !StarterConfiguration.IsStarter(tag))
            throw new InvalidDataException("Unsupported configured tag.");
        if (tag == original) { c.CallOriginal(); return; }

        c.SetGpr(4, tag);
        try { c.CallOriginal(); }
        catch
        {
            if (!c.HasOutcome)
            {
                // A failed bridge write leaves the prior register intact. If
                // rollback fails, the already validated replacement is safe.
                try { c.SetGpr(4, original); }
                catch
                {
                    Warn("Could not restore r4. Completing the validated replacement.");
                    c.CallOriginal();
                    return;
                }
            }
            throw;
        }
    }

    private void Warn(string reason)
    {
        long now = Environment.TickCount64, previous = Volatile.Read(ref lastWarning);
        if ((previous != 0 && now - previous < 10000) ||
            Interlocked.CompareExchange(ref lastWarning, now, previous) != previous) return;
        try
        {
            ThreadPool.UnsafeQueueUserWorkItem(static text => StarterConfiguration.Warn(text),
                $"Guest {Address:X8}, requested {choice.Species}. {reason}", preferLocal: false);
        }
        catch { /* No synchronous logging or I/O on the gameplay thread. */ }
    }
}
