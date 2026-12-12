using VivaAP.Client.Patches.Tutorial;

namespace VivaAP.Client.Patches.StartingPinata;

internal sealed class StarterPatch : Patch
{
    private const uint AddFeature = 0x823D7C38, AddGroup = 0x823D7E90, AddTag = 0x823D8050;
    private const uint Tutorial = 0x83DBED7C, JustForFun = 0x83DBED80;
    private readonly StarterConfiguration choice;
    private long lastWarning;
    public override uint Address { get; }
    private readonly TutorialSession? session;
    private StarterPatch(uint address, StarterConfiguration choice, TutorialSession? session) =>
        (Address, this.choice, this.session) = (address, choice, session);

    internal static Patch[] Create(StarterConfiguration choice, TutorialSession? session = null) =>
        choice == StarterConfiguration.Native && session is not { Enabled: false }
            ? [] : [new StarterPatch(AddFeature, choice, session), new StarterPatch(AddGroup, choice, session),
                new StarterPatch(AddTag, choice, session)];

    // Valid only while call_next is executing on this thread. A pen has no
    // Record yet. A group authorizes one direct child with these exact vectors.
    private readonly record struct Scope(uint Controller, uint Scene, uint Record = 0, uint Position = 0,
        uint Rotation = 0, Bed? Flowerbed = null, uint Marker = 0, bool Consumed = false);
    private sealed record Bed(uint X, uint Z, uint Yaw);
    [ThreadStatic] private static Scope active;

    public override void Execute(PatchContext c)
    {
        var parent = active;
        active = default; // Nested nonmatches and their originals are barriers too.
        try
        {
            if (Address == AddFeature)
                active = session is { Enabled: false } && (ushort)c.GetGpr(7) == 0x23
                    ? Flowerbed(c) : choice == StarterConfiguration.Native ? default : Pen(c);
            else if (Address == AddGroup && parent.Controller != 0 && parent.Record == 0 && parent.Flowerbed == null)
                active = Group(c, parent);
            else if (Address == AddTag && parent.Flowerbed != null && c.GetGpr(4) == 1073)
            {
                if (parent.Consumed || !MatchesPoppy(c, parent))
                    throw new InvalidDataException("Unexpected or duplicate flowerbed Poppy record. Preserving native placement.");
                parent = parent with { Consumed = true };
                c.SkipOriginal(); // void child only. The parser still advances and releases the list.
                session!.Suppressed(parent.Scene, parent.Controller, parent.Marker);
                return;
            }
            else if (Address == AddTag && parent.Record != 0 && Matches(c, parent))
            {
                parent = default; // Consume this selector's one placement.
                Place(c);
                return;
            }
            c.CallOriginal();
            if (Address == AddFeature && active.Flowerbed != null && !active.Consumed)
                Warn("Flowerbed finished without a verified starter Poppy. Check the installed layout.");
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

    private static Scope Flowerbed(PatchContext c)
    {
        if (c.ReadUInt32(Tutorial) != 0 || c.ReadUInt32(JustForFun) != 0) return default;
        uint controller = c.GetGuestAddress(3), scene = c.GetGuestAddress(4);
        uint marker = c.ReadUInt32(c.GetGuestAddress(6));
        if (marker is not (0x002300D2 or 0x002300D3) || c.GetGpr(8) != 1 ||
            c.ReadUInt32(PatchContext.Add(controller, 0x6C)) != scene)
            throw new InvalidDataException("Flowerbed marker, snap or controller mismatch.");
        Span<byte> asset = stackalloc byte[128];
        c.ReadBytes(c.GetGuestAddress(5), asset);
        var name = NameBytes(asset);
        Bed bed = name.SequenceEqual("aid_gardenfeature_pinata_flowerbed_clump"u8) ? new(0xC148E0A3, 0xC1045D31, 0) :
            name.SequenceEqual("aid_gardenfeature_pinata_flowerbed_ornamental"u8) ? new(0xC0D4AEFB, 0xC10796B2, 0) :
            name.SequenceEqual("aid_gardenfeature_pinata_flowerbed_poppies"u8) ? new(0x3F008334, 0xBEDA01CD, 0xBDCC59FB) :
            name.SequenceEqual("aid_gardenfeature_pinata_flowerbed_rectangle"u8) ? new(0xC1A96414, 0x41C48C66, 0) :
            name.SequenceEqual("aid_gardenfeature_pinata_flowerbed_target"u8) ? new(0x4115BF77, 0xC1B8A5C7, 0xBFC1AE60) :
            throw new InvalidDataException("Unrecognized flowerbed asset.");
        return new(controller, scene, Flowerbed: bed, Marker: marker);
    }

    private static bool MatchesPoppy(PatchContext c, Scope scope)
    {
        uint record = PatchContext.GuestAddress(checked(c.GetGuestAddress(8) - 0xC));
        uint frame = c.GetGuestAddress(1);
        if (c.GetGuestAddress(3) != scope.Controller || c.GetGuestAddress(5) != scope.Scene ||
            c.ReadUInt32(PatchContext.Add(scope.Controller, 0x6C)) != scope.Scene ||
            c.GetGuestAddress(6) != PatchContext.Add(frame, 0x60) ||
            c.GetGuestAddress(7) != PatchContext.Add(frame, 0x70) ||
            c.GetGuestAddress(9) != PatchContext.Add(record, 0x18) ||
            c.ReadUInt32(Tutorial) != 0 || c.ReadUInt32(JustForFun) != 0) return false;
        var bed = scope.Flowerbed!;
        ReadOnlySpan<uint> words = [0x24, 2, 1073, bed.X, 0, bed.Z, 0, bed.Yaw, 0];
        for (int i = 0; i < words.Length; i++)
            if (c.ReadUInt32(PatchContext.Add(record, (uint)i * 4)) != words[i]) return false;
        return true;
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
