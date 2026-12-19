using System.Buffers.Binary;
using VivaAP.Client.Utils;

namespace VivaAP.Client.Patches.Seedos;

internal static class SeedosSelectionPolicy
{
    private const int CandidateRowCount = 66;
    private const int CandidateRowSize = 0x14;
    private const int CandidateTableByteSize = CandidateRowCount * CandidateRowSize;
    private const int CandidateTagOffset = 0;
    private const int CandidateUsableOffset = 4;
    private const int CandidateXpThresholdOffset = 8;
    private const int CandidateClassificationOffset = 12;
    private const uint FirstSeedTag = 431;
    private const uint SceneControllerOffset = 0x4B18;
    private const uint ControllerTableOffset = 0x1434;
    private static readonly Dictionary<uint, string> controlledSeeds = GameUtility.ShopSeedLookupTable.Values
        .ToDictionary(seed => seed.NativeTag, seed => seed.DisplayName);
    private static readonly HashSet<uint> previouslySelected = new();

    internal static bool Allows(uint tag) =>
        Mod.Tutorial.OwnsSeed(tag) || !controlledSeeds.TryGetValue(tag, out var name) ||
        ArchipelagoClient.ReceivedItems.Any(item =>
            IsSeedReceipt(item.ItemId) && item.ItemDisplayName == name);

    private static bool IsSeedReceipt(long itemId) =>
        itemId >= (long)APItemType.Seed && itemId < (long)APItemType.Accessory;

    private static int Candidates(PatchContext c, uint scene, int xp, uint weed,
        Span<uint> candidates)
    {
        uint controller = c.ReadUInt32(PatchContext.Add(scene, SceneControllerOffset));
        if (controller == 0)
        {
            uint root = c.ReadPointer(scene);
            uint list = PatchContext.Add(root, SeedosNative.FindControllerListOffset); // Inline controller list, not a pointer slot.
            controller = checked((uint)c.CallGuest(SeedosNative.FindController, [list, SeedosNative.FindControllerSearchArgument]));
        }
        if (controller == 0) return 0;
        uint table = c.ReadUInt32(PatchContext.Add(controller, ControllerTableOffset));
        if (table == 0) return 0;
        Span<byte> rows = stackalloc byte[CandidateTableByteSize];
        c.ReadBytes(table, rows); // One bounded bulk transfer; bytes are guest endian.
        // Use the same item names and seed classification as native receipt synchronization.
        Span<bool> received = stackalloc bool[CandidateRowCount];
        received.Clear();
        foreach (var item in ArchipelagoClient.ReceivedItems)
        {
            if (IsSeedReceipt(item.ItemId) &&
                GameUtility.ShopSeedLookupTable.TryGetValue(item.ItemDisplayName, out var seed))
                received[(int)(seed.NativeTag - FirstSeedTag)] = true;
        }

        int count = 0;
        for (int i = 0; i < CandidateRowCount; ++i)
        {
            ReadOnlySpan<byte> row = rows.Slice(i * CandidateRowSize, CandidateRowSize);
            uint tag = BinaryPrimitives.ReadUInt32BigEndian(row[CandidateTagOffset..]);
            uint usable = BinaryPrimitives.ReadUInt32BigEndian(row[CandidateUsableOffset..]);
            int threshold = BinaryPrimitives.ReadInt32BigEndian(row[CandidateXpThresholdOffset..]);
            uint classification = BinaryPrimitives.ReadUInt32BigEndian(row[CandidateClassificationOffset..]);
            if (tag != FirstSeedTag + i || usable > 1 || classification > SeedosNative.WeedClassification)
                throw new InvalidOperationException("Native Seedos candidate table does not match the qualified retail layout.");
            if (usable == 0 || classification != weed) continue;
            if (controlledSeeds.ContainsKey(tag) ? !received[i] && !Mod.Tutorial.OwnsSeed(tag) : threshold > xp) continue;
            candidates[count++] = tag;
        }
        return count;
    }

    internal static bool HasCandidates(PatchContext c, uint scene, bool weeds)
    {
        Span<uint> tags = stackalloc uint[CandidateRowCount];
        return Candidates(c, scene, SeedosNative.Xp(c), weeds ? SeedosNative.WeedClassification : SeedosNative.OrdinaryClassification, tags) != 0;
    }

    internal static uint Select(PatchContext c, uint scene, int xp, uint weed)
    {
        Span<uint> tags = stackalloc uint[CandidateRowCount];
        int count = Candidates(c, scene, xp, weed, tags);
        if (count == 0) return SeedosNative.NullSelection;

        lock (previouslySelected)
        {
            // Partition unseen candidates into the front of the existing buffer.
            int unseen = 0;
            for (int i = 0; i < count; ++i)
            {
                if (previouslySelected.Contains(tags[i])) continue;
                (tags[unseen], tags[i]) = (tags[i], tags[unseen]);
                ++unseen;
            }
            uint selected = tags[Random.Shared.Next(unseen == 0 ? count : unseen)];
            previouslySelected.Add(selected);
            return selected;
        }
    }
}
