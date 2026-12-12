using System.Text;
using System.Text.Json;
using Newtonsoft.Json.Linq;
using VivaAP.Client.Patches;
using VivaAP.Client.Patches.Pester;
using VivaAP.Client.Patches.StartingPinata;
using VivaAP.Client.Patches.Tutorial;
using static VivaAP.Client.Interop.NativePatchInterop;

internal static class TutorialScenarios
{
    private const uint Scene = 0x30000, Map = 0x40000, Player = 0x50000, Stats = 0x60000,
        Bank = 0x70000, Manager = 0x81000, Rows = 0x82000, Garden = 0x90000, Stack = 0xA0000,
        Marker = 0xB0000, Asset = 0xC0000, Record = 0xD0000, R = Controller + 0xA0;
    private static readonly string Config = """{"tutorial":true,"tutorial_start_items":[103,412,430]}""";
    private static readonly string Disabled = """{"tutorial":false,"tutorial_start_items":[]}""";
    private static PesterLaunch Launch(string config, out TutorialPolicy policy) =>
        PesterLaunch.Read("offline", "test", "slot", 1, config, out _, out policy);

    private static string NewRoot(string config)
    {
        string root = Path.Combine(AppContext.BaseDirectory, "tutorial-fixtures", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, ".vivaap-tutorial.json"),
            "{\"version\":1,\"seed\":\"test\",\"slot\":\"slot\",\"player\":1," + config[1..]);
        return root;
    }

    private static TutorialProfile Open(string root, string config) =>
        TutorialProfile.Open(root, Launch(config, out var policy), policy, true)!;

    private static void Key(uint address, ulong key)
    {
        Put(address, (uint)(key >> 32)); Put(address + 4, (uint)key);
    }

    private static void Setup()
    {
        Reset(0);
        Put(0x83DBED50, Player); Put(0x83DBDBE4, Controller);
        Put(0x83D27BD4, 0x12000); Put(0x12004, Scene);
        Put(R, Controller); Put(Controller + 0x6C, Scene);
        Put(Controller + 0xCC, 1); Put(Controller + 0xB8, 1);
        Put(Controller + 0x2E0, uint.MaxValue);
        Put(Scene + 0x4A00, 0x13000); Put(0x138E4, Garden); Put(Garden + 0x4BC8, R);
        Put(Player + 0x1E70, 0x14000); Put(0x142D8, Manager); Put(0x14018, Stats);
        for (uint i = 0; i < 3; i++)
        {
            Put(Stats + i * 4, 0x15000 + i * 0x100);
            Put(0x15008 + i * 0x100, Bank + i * 0x2000);
        }
        Put(Bank + 0x1840, 0x40); Put(Bank + 0x184C, 0x123412A0);
        Put(Manager + 0x758, Rows); Put(Manager + 0x764, 0x480000);
        Put(Manager + 0x768, 0x30000); Put(Manager + 0x76C, uint.MaxValue);
        ulong[] req = [0x54EDC1420FB31532, 0x55E490F80FB31532, 0x54E3A06E0FB31532];
        ulong[] play = [0x7D3507BC132FAE44, 0x7C3C5606132FAE44, 0x7D3B6690132FAE44];
        for (uint i = 0; i < 3; i++)
        {
            uint row = Rows + i * 0x48;
            Key(row, req[i]); Key(row + 0x18, 0x7D33E537A1C10C34); Key(row + 0x28, play[i]);
        }
        Put(Map + 0x1E0, R); Put(Map + 0x1E4, 0x823ACCF8); Put(Map + 0x1E8, 0x823ACFC8);
        Put(Map + 0x1F0, 0x823ACE08); Put(Map + 0x200, 3); Put(Map + 0x27C, Manager);
    }

    // Each synchronous guest entry gets its own invocation state, even on reentry.
    private static int Invoke(Patch patch, uint[] args, Action? body = null)
    {
        var saved = (State, OriginalCalls, Original, Registers: Gpr.ToArray());
        State = 0; OriginalCalls = 0; Gpr[1] = Stack;
        for (int i = 0; i < args.Length; ++i) Gpr[3 + i] = args[i];
        Exception? failure = null;
        Original = () =>
        {
            try { body?.Invoke(); }
            catch (Exception ex) { failure = ex; }
        };
        try
        {
            patch.Execute(new PatchContext(1));
            if (failure != null) throw failure;
            if (OriginalCalls > 1 || (State & 3) != (OriginalCalls == 1 ? 1 : 2))
                throw new Exception("No unique native outcome");
            return OriginalCalls;
        }
        finally
        {
            (State, OriginalCalls, Original, _) = saved;
            saved.Registers.CopyTo(Gpr, 0);
        }
    }

    internal static void Run(Action<bool, string> check, Action<Action, string> reject)
    {
        Launch("{}", out var legacy);
        Launch(Disabled, out var disabled);
        Launch(Config, out var enabled);
        List<uint> published = [];
        void Publish(uint tag, bool owned) { if (owned) published.Add(tag); }
        legacy.PublishStarts(Publish);
        disabled.PublishStarts(Publish);
        check(published.Count == 0, "implicit ownership");
        enabled.PublishStarts(Publish);
        check(published.SequenceEqual([1514u, 441u, 444u]), "embedded starting item mappings");
        Launch("""{"tutorial":false,"tutorial_start_items":[430]}""", out var explicitStart);
        check(explicitStart.OwnsSeed(444) && !explicitStart.OwnsSeed(441), "user-specified start");
        check(legacy.Enabled == null && disabled.Enabled == false && enabled.Enabled == true, "policy states");
        check(enabled.Owns(103) && enabled.OwnsSeed(441) && enabled.OwnsSeed(444) &&
            !enabled.Owns(321) && !disabled.Owns(103) && !legacy.OwnsSeed(444), "offline starts");
        enabled.CheckServer(new Dictionary<string,object> { ["tutorial"] = true,
            ["tutorial_start_items"] = JArray.Parse("[103,412,430]") });
        legacy.CheckServer(null);
        reject(() => disabled.CheckServer(null), "absent slot treated as disabled");
        reject(() => enabled.CheckMatch(disabled), "changed policy");
        reject(() => Launch("""{"tutorial":true,"tutorial_start_items":[103,412]}""", out _), "missing start");
        reject(() => Launch("""{"tutorial":false,"tutorial_start_items":[412,412]}""", out _), "duplicate");
        reject(() => Launch("""{"tutorial":null}""", out _), "unknown policy");
        string root = NewRoot(Disabled);
        reject(() => Open(root, Config), "profile migration");
        reject(() => TutorialProfile.Open(root, Launch("{}", out var old), old, false), "legacy downgrade");
        check(TutorialPatch.Create(null).Length == 0, "legacy installed policy");
        using var profile = Open(root, Disabled);
        reject(() => profile.SignalReady("../escape"), "invalid launch token");
        string launchId = Guid.NewGuid().ToString("N");
        profile.SignalReady(launchId);
        check(File.Exists(Path.Combine(root, ".vivaap-ready-" + launchId)), "no startup acknowledgment");
        using var guided = Open(NewRoot(Config), Config);
        var session = new TutorialSession(profile, false);
        var manual = new TutorialSession(guided, true);
        foreach (var policy in new[] { manual, session })
        foreach (var starter in new[] { StarterConfiguration.Native, StarterConfiguration.None })
        {
            Patch[] hooks = [.. StarterPatch.Create(starter, policy), .. TutorialPatch.Create(policy)];
            check(hooks.DistinctBy(p => p.Address).Count() == hooks.Length &&
                !hooks.Any(p => p.Address is 0x82622DD0 or 0x823AC470) &&
                (!policy.Enabled || hooks.All(p => p.Address != 0x823AD890)), "unexpected hook ownership");
        }
        MapCases(manual, check);
        Beds(session, check);
        CursorCases(check);
    }

    private static void MapCases(TutorialSession session, Action<bool,string> check)
    {
        var hooks = TutorialPatch.Create(session);
        uint[] args = [R, Map + 0x200, Stack, Stack+4, Stack+8, Stack+12, Stack+16, Stack+20];
        foreach (uint kind in new uint[] { 2, 3 })
        foreach (uint mode in Enumerable.Range(0, 8).Select(x => (uint)x))
        {
            Setup();
            uint row = mode % 3;
            Put(Controller + 0x2D8, mode); Put(Map + 0x200, kind);
            Put(Controller + 0x2E0, row); Put(Manager + 0x76C, row); Put(Rows + row * 0x48 + 8, Record);
            Put(Bank + 0x184C, (row & 1) << 15 | row >> 1);
            Put(R + 0x230, 27);
            int calls = Invoke(hooks[0], args, () =>
            {
                for (uint i = 0; i < 6; i++) Put(Stack + i * 4, i + 1);
                Put(Stack + 16, Get(R + 0x230)); Put(R + 0x230, 0);
                Gpr[6] = 0;
            });
            bool match = kind == 3 && mode is >= 2 and <= 5;
            check(calls == 1 && Get(R + 0x230) == 0 && Get(Stack + 16) == 27 &&
                Get(Stack) == 1 && Get(Stack + 4) == (match ? 0 : 2) &&
                Get(Stack + 8) == 3 && Get(Stack + 12) == 4 && Get(Stack + 20) == 6 &&
                Writes == (match ? 1 : 0), "output preservation");
            Put(Manager + 0x76C, uint.MaxValue); // stale refresh
            for (uint reason = 0; reason < 3; reason++)
                check(Invoke(hooks[1], [R, Map + 0x200, reason]) ==
                    (match && (reason == 0 || (mode >= 4 && reason == 1)) ? 0 : 1), "skip guard");
        }
        Setup(); Put(Controller + 0x2D8, 4); Put(Controller + 0x2E0, 0); Put(Manager + 0x76C, 0);
        Put(Rows + 8, Record); Put(Stack + 4, 1);
        FailAccess = (op, _) => op == 11;
        check(Invoke(hooks[0], args) == 1 && Writes == 0, "unwritable pointer");
        FailAccess = null; FailWrites.Add(1);
        check(Invoke(hooks[0], args) == 1 && Get(Stack + 4) == 1, "retry after failed availability write");
        Put(Map + 0x1E8, 0);
        check(Invoke(hooks[1], [R, Map+0x200, 0]) == 1, "unrelated owner");
    }

    private static void Beds(TutorialSession session, Action<bool,string> check)
    {
        var hooks = StarterPatch.Create(StarterConfiguration.Native, session);
        uint[] parser = [Controller, Scene, Asset, Marker, 0x23, 1];
        uint[] leaf = [Controller, 1073, Scene, Stack+0x60, Stack+0x70, Record+12, Record+24];
        foreach (var (suffix, x, z, yaw) in new (string, uint, uint, uint)[] {
            ("clump",0xC148E0A3,0xC1045D31,0), ("ornamental",0xC0D4AEFB,0xC10796B2,0),
            ("poppies",0x3F008334,0xBEDA01CD,0xBDCC59FB), ("rectangle",0xC1A96414,0x41C48C66,0),
            ("target",0x4115BF77,0xC1B8A5C7,0xBFC1AE60) })
        {
            Setup();
            uint at = Asset;
            foreach (byte b in Encoding.ASCII.GetBytes("aid_gardenfeature_pinata_flowerbed_" + suffix + "\0"))
                Put(at++, (uint)b << 24);
            Put(Record, 36); Put(Record+4, 2); Put(Record+8, 1073);
            Put(Record+12, x); Put(Record+20, z); Put(Record+28, yaw);
            void Native() => check(Invoke(hooks[2], leaf) == 1, "unrelated creation suppressed");
            Native();
            foreach (uint marker in new uint[] { 0x002300D2, 0x002300D3 })
            {
                Put(Marker, marker);
                check(Invoke(hooks[0], parser, () =>
                {
                    Invoke(hooks[1], [], Native);
                    for (int i = 0; i < leaf.Length; ++i) { leaf[i]++; Native(); leaf[i]--; }
                    Put(Record+4, 3); Native(); Put(Record+4, 2);
                    Put(Record+20, z ^ 1); Native(); Put(Record+20, z);
                    check(Invoke(hooks[2], leaf) == 0, "authored poppy not suppressed");
                    Native();
                }) == 1, "parser skipped");
                Native();
            }
            Put(Marker, 0x002300D4); Invoke(hooks[0], parser, Native);
            Put(Marker, 0x002300D2);
            foreach (uint flag in new uint[] {0x83DBED7C, 0x83DBED80})
            {
                Put(flag, 1); Invoke(hooks[0], parser, Native); Put(flag, 0);
            }
            parser[5] = 0; Invoke(hooks[0], parser, Native); parser[5] = 1;
            ThrowOriginal = true; Invoke(hooks[0], parser); ThrowOriginal = false; Native();
            Put(Asset, 0); Invoke(hooks[0], parser, Native);
        }
    }

    private static void CursorCases(Action<bool,string> check)
    {
        foreach (string scenario in new[] { "fresh", "restored", "history", "cursor", "table", "scene", "skip",
            "objective", "earned", "open", "nonhost", "wrongOrigin", "failed", "badReadback" })
        {
            Setup();
            string root = NewRoot(Disabled);
            using (var profile = Open(root, Disabled))
            {
                var session = new TutorialSession(profile, false);
                var hooks = TutorialPatch.Create(session);
                void Beds()
                {
                    session.Suppressed(Scene, Actor, 0x002300D2);
                    session.Suppressed(Scene, Actor, 0x002300D3);
                }
                if (scenario != "restored") Beds();
                switch (scenario)
                {
                    case "history": Put(Bank+0x1890, 0x02000000); break;
                    case "cursor": Put(Bank+0x184C, 1); break;
                    case "table": Put(Rows+0x48, 0); break;
                    case "scene": Put(0x12004, Scene+4); break;
                    case "skip": Put(Bank+0x19CC, 0x00040000); break;
                    case "objective": Put(Bank+0x1850, 0x40000); break;
                    case "earned":
                        Put(Player+0x1E48, Asset); Put(Player+0x1E4C, Asset+0x78);
                        Key(Asset+0x70, 0x556FC8F4362B809F); break;
                    case "open": Put(Manager+0x76C, 0); break;
                    case "nonhost": Put(Controller+0xCC, 0); break;
                    case "failed": FailGuestAfter = 0x8258AE40; break;
                }
                AssignCursor = () =>
                {
                    Gpr[3] = 0; Gpr[4] = 0;
                    if (scenario != "badReadback") Put(Bank+0x184C, 0x123492A1);
                };
                void Enter() => check(Invoke(hooks[1], [Controller, 1], () =>
                    check(Gpr[3] == Controller && Gpr[4] == 1, "transition arguments")) == 1, "transition count");
                void Factory()
                {
                    Put(Controller+0x2B8, 0);
                    check(Invoke(hooks[0], [Controller, 2], () =>
                    {
                        Put(Controller+0x2B8, 2);
                        Enter();
                    }) == 1, "factory count");
                }
                if (scenario == "wrongOrigin") { Put(Controller+0x2B8, 2); Enter(); }
                else Factory();
                bool attempted = scenario is "fresh" or "failed" or "badReadback";
                check(GuestCalls.Count(g => g.Address == 0x8258AE40) == (attempted ? 1 : 0), scenario);
                if (scenario == "wrongOrigin") continue;
                if (attempted)
                    check(GuestCalls.Last().Args.SequenceEqual([0x23DCUL, 3UL]) && Writes == 0, "numeric API");
                Put(Bank+0x184C, 0x123412A0); Beds(); Factory();
                check(GuestCalls.Count(g => g.Address == 0x8258AE40) == (attempted ? 1 : 0), "repeated assignment");
            }
            using var again = Open(root, Disabled);
            check(!again.CanInitialize, "reopened uncertain cursor");
        }
    }
}
