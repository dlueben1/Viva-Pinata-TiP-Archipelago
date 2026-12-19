using System.Buffers.Binary;

namespace VivaAP.Client.Patches.Tutorial;

// Issued only after the launcher/profile binding has been verified.
internal sealed class TutorialSession(TutorialProfile profile, bool enabled)
{
    internal readonly TutorialDiagnostics Diagnostics = new();
    internal bool Enabled => enabled;
    internal TutorialProfile Profile => profile;

    // These are correlation IDs only. Never dereference an earlier callback's pointers.
    private readonly object gate = new();
    private uint sceneId, controllerId, markers;
    internal void Suppressed(uint scene, uint controller, uint marker)
    {
        lock (gate)
        {
            if (sceneId != scene || controllerId != controller || markers == 3)
                (sceneId, controllerId, markers) = (scene, controller, 0);
            markers |= marker == 0x002300D2 ? 1u : 2u;
        }
        Diagnostics.Report($"Suppressed starter Poppy at marker {marker:X8}, scene {scene:X8}.");
    }

    internal bool ConsumeNewGarden(uint scene)
    {
        lock (gate)
        {
            bool matched = scene == sceneId && markers == 3;
            sceneId = controllerId = markers = 0;
            return matched;
        }
    }
}

internal sealed class PatchTutorial(uint address, TutorialSession session) : Patch
{
    private const uint Availability = 0x823ACE08, Skip = 0x823ACFC8;
    private const uint Factory = 0x823AD7A0, Transition = 0x823AD890;
    private static readonly GuestFunction Host = new(0x8252ECD0, 0), Assign = new(0x8258AE40, 2);
    internal static Patch[] Create(TutorialSession? s) => s == null ? [] : s.Enabled
        ? [new PatchTutorial(Availability, s), new PatchTutorial(Skip, s)]
        : [new PatchTutorial(Factory, s), new PatchTutorial(Transition, s)];
    internal static GuestFunction[] Dependencies(TutorialSession? s) => s is { Enabled: false } ? [Host, Assign] : [];
    public override uint Address => address;
    [ThreadStatic] private static uint factoryController;

    public override void Execute(PatchContext c)
    {
        try
        {
            switch (Address)
            {
                case Availability: UpdateButtons(c); break;
                case Skip:
                    ulong reason = c.GetGpr(5);
                    if (reason <= 1 && TutorialMap(c, true, out uint mode) && (reason == 0 || mode >= 4))
                    {
                        c.SkipOriginal(); // void callback, the outer handler retains the modal
                        session.Diagnostics.Report($"Blocked tutorial reason {reason} in T{mode}.");
                    }
                    else c.CallOriginal();
                    break;
                case Factory:
                    uint previous = factoryController;
                    factoryController = 0;
                    try
                    {
                        if (c.GetGpr(4) == 2 && Ordinary(c))
                        {
                            uint controller = c.GetGuestAddress(3);
                            if (Word(c, controller, 0x2B8) == 0) factoryController = controller;
                        }
                        c.CallOriginal();
                    }
                    finally { factoryController = previous; }
                    break;
                case Transition:
                    if (c.GetGpr(4) == 1 && factoryController != 0 && c.GetGpr(3) == factoryController)
                    {
                        uint controller = factoryController;
                        factoryController = 0; // consume this origin before any nested guest work
                        try { InitializeCursor(c, controller); }
                        finally
                        {
                            // The outer transition still needs the original arguments,
                            // including after an indeterminate guest call failure.
                            if (c.GetGpr(3) != controller) c.SetGpr(3, controller);
                            if (c.GetGpr(4) != 1) c.SetGpr(4, 1);
                        }
                    }
                    c.CallOriginal();
                    break;
            }
        }
        catch (Exception ex)
        {
            session.Diagnostics.Report($"Cannot enforce policy at {Address:X8}. {ex.Message} No operation will be retried.");
            if (!c.HasOutcome) c.CallOriginal();
        }
    }

    private static uint Word(PatchContext c, uint p, uint offset) => c.ReadUInt32(PatchContext.Add(p, offset));
    private static uint Ptr(PatchContext c, uint p, uint offset) => PatchContext.GuestAddress(Word(c, p, offset));
    private static bool Ordinary(PatchContext c) => c.ReadUInt32(0x83DBED7C) == 0 && c.ReadUInt32(0x83DBED80) == 0;
    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    private readonly record struct Owner(uint Scene, uint Player, uint Manager, uint Stats);
    private static Owner Identify(PatchContext c, uint controller)
    {
        uint scene = Ptr(c, controller, 0x6C);
        uint garden = Ptr(c, Ptr(c, scene, 0x4A00), 0x8E4);
        uint runtime = PatchContext.Add(controller, 0xA0);
        Require(Ordinary(c) && c.ReadUInt32(0x83DBDBE4) == controller &&
            c.ReadUInt32(runtime) == controller && Word(c, garden, 0x4BC8) == runtime &&
            Word(c, controller, 0xB8) != 0 && Word(c, controller, 0xCC) != 0 &&
            Word(c, controller, 0x2EC) == 0, "Challenges owner, scene or host mismatch.");
        uint player = c.ReadPointer(0x83DBED50), state = Ptr(c, player, 0x1E70);
        return new(scene, player, Ptr(c, state, 0x2D8), Ptr(c, state, 0x18));
    }

    private static uint Table(PatchContext c, uint manager)
    {
        Require(Word(c, manager, 0x764) >> 16 == 0x48 && Word(c, manager, 0x768) >> 16 == 3,
            "Unexpected tutorial stride or count.");
        uint rows = Ptr(c, manager, 0x758);
        ReadOnlySpan<ulong> requirements = [0x54EDC1420FB31532, 0x55E490F80FB31532, 0x54E3A06E0FB31532];
        ReadOnlySpan<ulong> accepted = [0x7D3507BC132FAE44, 0x7C3C5606132FAE44, 0x7D3B6690132FAE44];
        Span<byte> data = stackalloc byte[3 * 0x48];
        c.ReadBytes(rows, data);
        for (int i = 0; i < 3; i++)
        {
            var row = data[(i * 0x48)..];
            Require(BinaryPrimitives.ReadUInt64BigEndian(row) == requirements[i] &&
                BinaryPrimitives.ReadUInt64BigEndian(row[0x18..]) == 0x7D33E537A1C10C34 &&
                BinaryPrimitives.ReadUInt64BigEndian(row[0x28..]) == accepted[i],
                "Unexpected tutorial row identity.");
        }
        return rows;
    }

    private static bool TutorialMap(PatchContext c, bool commitment, out uint mode)
    {
        mode = 0;
        uint destination = checked((uint)c.GetGpr(4));
        if (destination == 0 || c.ReadUInt32(destination) != 3 || !Ordinary(c)) return false;
        uint runtime = c.GetGuestAddress(3), controller = c.ReadPointer(runtime);
        mode = Word(c, controller, 0x2D8);
        if (mode is < 2 or > 5) return false;
        uint map = PatchContext.GuestAddress(checked(destination - 0x200));
        var owner = Identify(c, controller);
        Require(runtime == PatchContext.Add(controller, 0xA0) && Word(c, destination, 4) == 0 &&
            Word(c, map, 0x1E0) == runtime && Word(c, map, 0x1E4) == 0x823ACCF8 &&
            Word(c, map, 0x1E8) == Skip && Word(c, map, 0x1F0) == Availability &&
            Word(c, map, 0x27C) == owner.Manager, "Unexpected Party Map callbacks or manager.");
        uint rows = Table(c, owner.Manager);
        // A confirmation can survive a refresh. The live tutorial owner, kind,
        // table and mode suffice for denial even if the old row has changed.
        if (commitment) return true;
        uint i = Word(c, controller, 0x2E0);
        Require(i < 3 && Word(c, owner.Manager, 0x76C) == i && Word(c, rows, i * 0x48 + 8) != 0 &&
            Cursor(Packed(c, Bank(c, owner.Stats, 0))) == i, "Tutorial offer and profile disagree.");
        return true;
    }

    private void UpdateButtons(PatchContext c)
    {
        if (!TutorialMap(c, false, out _)) { c.CallOriginal(); return; }
        uint skip = c.GetGuestAddress(6);
        uint runtime = c.GetGuestAddress(3), destination = c.GetGuestAddress(4);
        uint controller = c.ReadPointer(runtime), row = Word(c, controller, 0x2E0);
        Require((skip & 3) == 0, "Unaligned Skip output.");
        for (int r = 5; r <= 10; r++)
        {
            uint output = c.GetGuestAddress(r);
            Require((output & 3) == 0 && (r == 6 || output != skip), "Unexpected action output alias.");
            c.ValidateWritableRange(output, 4);
        }
        c.CallOriginal();
        if (c.ReadUInt32(skip) == 0) return;
        Require(c.ReadUInt32(0x83DBDBE4) == controller && c.ReadUInt32(runtime) == controller &&
            c.ReadUInt32(destination) == 3 && Word(c, controller, 0x2E0) == row &&
            Word(c, controller, 0x2D8) is >= 2 and <= 5, "Tutorial changed during ability refresh.");
        c.WriteUInt32(skip, 0);
        if (Interlocked.Exchange(ref reported, 1) == 0)
            session.Diagnostics.Report("Cleared native tutorial Skip availability.");
    }
    private int reported;

    private static uint Bank(PatchContext c, uint stats, uint offset) => Ptr(c, Ptr(c, stats, offset), 8);
    private static uint Packed(PatchContext c, uint bank) => Word(c, bank, 0x184C);
    private static uint Cursor(uint packed) => ((packed >> 15) & 1) | ((packed & 15) << 1);

    private static bool NoHistory(PatchContext c, uint bank, uint stats) =>
        (Word(c, bank, 0x19CC) & 0x000E0000) == 0 && // 2472..74
        (Word(c, bank, 0x1890) & 0xFEFFFFFF) == 0 && (Word(c, bank, 0x1894) & 0x01000000) == 0 &&
        (Word(c, bank, 0x1850) & 0x000C5000) == 0 && // 23E7/8, 23F1/7
        (Word(c, bank, 0x185C) & 0x00008001) == 0 && // 2404/8
        (Word(c, Bank(c, stats, 4), 0x1D4) & 0x200) == 0 && // 2407
        (Word(c, Bank(c, stats, 8), 0) & 0x00800801) == 0; // active roots

    private static bool HasSkipAward(PatchContext c, uint player)
    {
        uint first = Word(c, player, 0x1E48), end = Word(c, player, 0x1E4C);
        Require(end >= first && (end - first) % 0x78 == 0 && end - first <= 4096 * 0x78,
            "Invalid earned award range.");
        Span<byte> key = stackalloc byte[8];
        for (uint entry = first; entry < end; entry += 0x78)
        {
            c.ReadBytes(PatchContext.Add(PatchContext.GuestAddress(entry), 0x70), key);
            if (BinaryPrimitives.ReadUInt64BigEndian(key) is
                0x556FC8F4362B809F or 0x5466994E362B809F or 0x5561A9D8362B809F) return true;
        }
        return false;
    }

    private void InitializeCursor(PatchContext c, uint controller)
    {
        if (Word(c, controller, 0x2D8) != 0) return;
        // This is the first ordinary factory's T0 -> T1 window, even if we
        // subsequently reject its state. Never reuse it for another garden.
        bool first = session.Profile.CanInitialize;
        if (first) session.Profile.Reserve();
        var owner = Identify(c, controller);
        uint bank = Bank(c, owner.Stats, 0), before = Packed(c, bank);
        bool populated = session.ConsumeNewGarden(owner.Scene);
        if (Cursor(before) == 3) return;
        Require(first && populated && Cursor(before) == 0 &&
            Word(c, controller, 0x2B8) == 2 && Word(c, controller, 0x2DC) == 0 &&
            Word(c, controller, 0x2E0) == uint.MaxValue && Word(c, owner.Manager, 0x76C) == uint.MaxValue &&
            Word(c, c.ReadPointer(0x83D27BD4), 4) == owner.Scene &&
            (Word(c, bank, 0x1840) & 0x40) != 0 && NoHistory(c, bank, owner.Stats) &&
            !HasSkipAward(c, owner.Player),
            "Expected a fresh, populated normal garden with no tutorial history.");
        uint rows = Table(c, owner.Manager);
        for (uint i = 0; i < 3; i++)
            Require(Word(c, rows, i * 0x48 + 8) == 0, "Unexpected open tutorial requirement.");
        Require(c.CallGuest(Host, []) == owner.Player && Identify(c, controller) == owner &&
            Packed(c, bank) == before, "Local player changed before tutorial initialization.");

        session.Diagnostics.Report("Qualified fresh managed profile. Assigning tutorial cursor 0 -> 3.");
        c.CallGuest(Assign, [0x23DC, 3]);
        uint after = Packed(c, bank);
        Require(Identify(c, controller) == owner && Bank(c, owner.Stats, 0) == bank &&
            after == (before | 0x8001) && NoHistory(c, bank, owner.Stats),
            "Tutorial cursor readback or neighboring history mismatch.");
        session.Diagnostics.Report("Verified tutorial cursor 3 with unchanged adjacent bits.");
    }
}
