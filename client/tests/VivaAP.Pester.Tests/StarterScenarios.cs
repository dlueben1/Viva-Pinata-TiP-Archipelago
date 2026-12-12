using System.Text;
using Newtonsoft.Json.Linq;
using VivaAP.Client.Patches;
using VivaAP.Client.Patches.Pester;
using VivaAP.Client.Patches.StartingPinata;
using VivaAP.Client.Utils;
using static VivaAP.Client.Interop.NativePatchInterop;

internal static class StarterScenarios
{
    private const uint Scene = 0x30000, Asset = 0x40000, Record = 0x50000, Marker = 0x60000;
    private const string GroupName = "aid_taggroup_pinata_gardenfeature_startanimals";
    private static void NameAt(uint address, string text)
    {
        foreach (byte b in Encoding.ASCII.GetBytes(text + "\0")) { Put(address, (uint)b << 24); address++; }
    }

    private static StarterConfiguration Local(string? field)
    {
        PesterLaunch.Read("offline", "seed", "slot", 1, field == null ? "{}" : "{\"starting_pinata\":" + field + "}", out var starter);
        return starter;
    }

    // Save and restore the harness register file for synchronous nested calls.
    // Surface test errors outside the patch's native failure recovery boundary.
    private static ulong Invoke(Patch patch, uint[] args, Action? body = null, bool skip = false)
    {
        var saved = (State, Original, OriginalCalls, OwnerThread, Registers: Gpr.ToArray());
        State = 0;
        OwnerThread = Environment.CurrentManagedThreadId;
        OriginalCalls = 0;
        for (int i = 0; i < Gpr.Length; ++i) Gpr[i] = (ulong)(0x1000 + i);
        for (int i = 0; i < args.Length; ++i) Gpr[3+i] = args[i];
        ulong[] before = Gpr.ToArray();
        Exception? failure = null;
        Original = () =>
        {
            try { body?.Invoke(); }
            catch (Exception ex) { failure = ex; }
        };
        try
        {
            patch.Execute(new PatchContext(1));
            if (failure != null) throw new Exception("Nested simulated call failed", failure);
            if (OriginalCalls != (skip ? 0 : 1) || (State & 3) != (skip ? 2 : 1))
                throw new Exception($"Incorrect outcome at {patch.Address:X8}");
            if (!skip && patch.Address == 0x823D8050) before[4] = Gpr[4];
            if (!before.SequenceEqual(Gpr) || GuestCalls.Count != 0 || Writes != 0)
                throw new Exception("Unexpected argument, guest call or memory mutation");
            return Gpr[4];
        }
        finally
        {
            (State, Original, OriginalCalls, OwnerThread, _) = saved;
            saved.Registers.CopyTo(Gpr, 0);
        }
    }

    internal static void Run(Action<bool, string> check)
    {
        Reset(0);
        var legacy = Local(null);
        check(StarterPatch.Create(legacy).Length == 0, "legacy patch installed an override");
        foreach (string bad in new[] { "null", "{}", "3", """{"species":"none","tag":1}""",
            """{"species":"raisant","tag":58}""", """{"species":"random","tag":3}""",
            """{"species":"raisant","tag":3.0}""", """{"species":"none","tag":null,"tag":null}""" })
            check(Local(bad) == legacy, "invalid starter activated");

        var none = Local("""{"species":"none","tag":null}""");
        var server = new Dictionary<string, object> { ["starting_pinata"] = JObject.Parse("""{"species":"none","tag":null}""") };
        LogUtility.Warnings.Clear();
        none.CheckServer(server);
        legacy.CheckServer(null);
        check(LogUtility.Warnings.IsEmpty, "valid starter comparison failed");
        legacy.CheckServer(server);
        none.CheckServer(null);
        server["starting_pinata"] = JObject.Parse("""{"species":"raisant","tag":3}""");
        none.CheckServer(server);
        server["starting_pinata"] = new { species = "bunnycomb", tag = 3 };
        none.CheckServer(server);
        check(LogUtility.Warnings.Count == 4 && none == StarterConfiguration.None, "server changed local choice or missing diagnostic");

        Put(Controller + 0x6C, Scene);
        Put(Marker, 0x00220000);
        Put(Record, 0xA4); Put(Record + 4, 3); Put(Record + 0xA0, 1);
        NameAt(Record + 8, GroupName);
        uint[] pen = [Controller, Scene, Asset, Marker, 0x22, 1];
        uint[] group = [Controller, Record, Scene, 0x70000, 0x71000];
        uint[] tag = [Controller, 3, Scene, group[3], group[4], Record + 0x88, Record + 0x94];
        foreach (var (species, target) in new (string, uint)[] { ("raisant", 3), ("pretztail", 43), ("lickatoad", 44),
            ("syrupent", 54), ("fudgehog", 58), ("bunnycomb", 96), ("none", 0) })
        {
            var config = target == 0 ? none : Local(System.Text.Json.JsonSerializer.Serialize(new { species, tag = target }));
            var hooks = StarterPatch.Create(config);
            check(hooks.Select(p => p.Address).SequenceEqual([0x823D7C38u, 0x823D7E90u, 0x823D8050u]), "starter entry addresses");
            void Garden(Action body) => Invoke(hooks[0], pen, () => Invoke(hooks[1], group, body));
            void Native() => check(Invoke(hooks[2], tag) == tag[1], "unrelated placement affected");
            void Configured() => check(Invoke(hooks[2], tag, skip: target == 0) == (target == 0 ? tag[1] : target), "incorrect placement");
            foreach (string layout in new[] { "boring", "double", "notched", "squaresmall" })
            {
                NameAt(Asset, "aid_gardenfeature_pinata_pen_" + layout);
                foreach (uint incoming in new uint[] { 3, 43, 44, 54, 58, 96 })
                {
                    tag[1] = incoming;
                    Garden(() => { Configured(); Native(); });
                }
            }

            Native();
            Invoke(hooks[1], group, Native);
            Invoke(hooks[0], pen, Native);
            foreach (uint decoration in new uint[] { 973, 974, 1073, 1419, 1421, 135 })
            {
                tag[1] = decoration;
                Garden(Native);
            }
            tag[1] = 3;
            foreach (uint flag in new uint[] { 0x83DBED7C, 0x83DBED80 })
            {
                Put(flag, 1); Garden(Native); Put(flag, 0);
            }
            foreach (int index in new[] { 0, 2, 3, 4, 5, 6 })
            {
                tag[index]++; Garden(Native); tag[index]--;
            }
            foreach (int index in new[] { 0, 2 }) { group[index]++; Garden(Native); group[index]--; }
            foreach (uint offset in new uint[] { 0, 4, 0xA0 })
            {
                uint saved = Get(Record + offset);
                Put(Record + offset, 0); Garden(Native); Put(Record + offset, saved);
            }
            NameAt(Record + 8, "aid_taggroup_pinata_markerlist_startanimals"); Garden(Native);
            NameAt(Record + 8, GroupName + "_extra"); Garden(Native);
            NameAt(Record + 8, GroupName);
            NameAt(Asset, "aid_gardenfeature_pinata_pen_boring_extra"); Garden(Native);
            NameAt(Asset, "aid_gardenfeature_pinata_pen_boring");
            pen[4] = 0x26; Garden(Native); pen[4] = 0x22;
            Garden(() =>
            {
                Invoke(hooks[1], group, Native);
                Invoke(hooks[0], [Controller, Scene, Asset, Marker, 0x23, 1], Native);
                // Parent remains suspended. The same registers on a different
                // managed thread must have no access to its starter scope.
                Exception? failure = null;
                var thread = new Thread(() => { try { Native(); } catch (Exception ex) { failure = ex; } });
                thread.Start(); thread.Join();
                if (failure != null) throw failure;
                Configured();
            });

            foreach (var (operation, argument) in new (uint, uint)[] { (5, Asset), (5, Record + 8), (1, 4), (1, 9) })
            {
                FailAccess = (op, arg) => op == operation && arg == argument;
                Garden(Native);
                FailAccess = null;
            }
            FailAccess = (op, arg) => op == (target == 0 ? 8 : 2);
            Garden(Native);
            FailAccess = null;
            Garden(() =>
            {
                int attempts = 0;
                FailAccess = (op, _) => op == (target == 0 ? 8 : 7) && ++attempts == 1;
                try { Native(); }
                finally { FailAccess = null; }
            });
            if (target != 0 && target != tag[1])
                Garden(() =>
                {
                    int writes = 0, calls = 0;
                    FailAccess = (op, _) => (op == 2 && ++writes == 2) || (op == 7 && ++calls == 1);
                    try { Configured(); }
                    finally { FailAccess = null; }
                });
            Garden(() =>
            {
                ThrowOriginal = true;
                try { Configured(); }
                finally { ThrowOriginal = false; }
            });
            ThrowOriginal = true;
            Invoke(hooks[0], pen);
            ThrowOriginal = false;
            Native();
            Invoke(hooks[0], pen, () =>
            {
                ThrowOriginal = true;
                try { Invoke(hooks[1], group); }
                finally { ThrowOriginal = false; }
                Native();
            });
            Garden(Configured);
        }
    }
}
