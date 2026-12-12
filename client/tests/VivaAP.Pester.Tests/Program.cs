using VivaAP.Client.Patches;
using VivaAP.Client.Patches.Pester;
using VivaAP.Client.Patches.MainMenu;
using VivaAP.Client.Interop;
using VivaAP.Client.Utils;

try
{
int cases = 0;
void Check(bool condition, string message) { if (!condition) throw new Exception(message); cases++; }
void Reject(Action action, string message)
{
    bool threw = false;
    try { action(); } catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException) { threw = true; }
    Check(threw, message);
}
PesterSlot Slot(string seed = "tests", int slot = 1) => new("localhost:38281", seed, 0, slot);
void Configure(ProfessorPesterOption option, bool owns = false, string seed = "tests") =>
    ConfigurePolicy(PesterPolicy.Current, Slot(seed), option, owns);
void ConfigurePolicy(PesterPolicy policy, PesterSlot scope, ProfessorPesterOption option, bool owns = false)
{
    policy.Initialize(PesterLaunch.Read(scope.Server, scope.Seed, "Test", null,
        System.Text.Json.JsonSerializer.Serialize(new { professor_pester = (int)option })));
    if (owns) policy.Bind(scope, option, [600]);
}

// Local garden entry is available before any network login.
NativePatchInterop.Reset(0x823D2F48);
NativePatchInterop.Gpr[3] = NativePatchInterop.Controller;
NativePatchInterop.Gpr[4] = NativePatchInterop.Actor;
NativePatchInterop.Put(NativePatchInterop.Controller + 0x610, NativePatchInterop.Actor);
NativePatchInterop.Put(NativePatchInterop.Actor + 0x84, 0x87A);
new Patch_MainMenuSelection().Execute(new PatchContext(1));
Check(NativePatchInterop.OriginalCalls == 1, "offline garden entry blocked");
ReceiptScenarios.Run(Check, Reject);

var policy = new PesterPolicy();
Check(policy.Suppress, "legacy local startup default is not disable");
Check(PesterPolicy.ReadOption(null) == null, "unavailable server data changed local option");
Check(PesterPolicy.ReadOption(new Dictionary<string, object>()) == null, "legacy server data changed local option");
foreach (object raw in new object[] { -1L, 3L, "disable", "1", 1.0, true, null! })
    Reject(() => PesterPolicy.ReadOption(new Dictionary<string, object> { ["professor_pester"] = raw }), "invalid option accepted");
foreach (var option in Enum.GetValues<ProfessorPesterOption>())
foreach (bool owned in new[] { false, true })
{
    var scope = Slot($"{option}-{owned}");
    ConfigurePolicy(policy, scope, option);
    long lease = policy.Bind(scope, option, owned ? [600] : []);
    Check(policy.Suppress == (option == ProfessorPesterOption.Disable || option == ProfessorPesterOption.Shuffle && owned), "initial policy matrix");
    policy.Observe(lease, [600, 600]);
    Check(policy.Suppress == (option != ProfessorPesterOption.Vanilla), "receipt matrix");
    policy.Observe(lease, []);
    long replacement = policy.Bind(scope, option, []);
    Check(policy.Suppress == (option != ProfessorPesterOption.Vanilla), "reconnect revoked ownership");
    ConfigurePolicy(policy, Slot("other-session"), ProfessorPesterOption.Shuffle);
    policy.Bind(Slot("other-session"), ProfessorPesterOption.Shuffle, []);
    policy.Observe(lease, [600]); policy.Observe(replacement, [600]);
    Check(!policy.Suppress, "retired session leaked ownership");
}
ConfigurePolicy(policy, Slot("concurrent"), ProfessorPesterOption.Shuffle);
long concurrent = policy.Bind(Slot("concurrent"), ProfessorPesterOption.Shuffle, []);
Parallel.For(0, 1024, _ => policy.Observe(concurrent, [600]));
Check(policy.Suppress, "concurrent duplicates");

foreach (var option in Enum.GetValues<ProfessorPesterOption>())
foreach (bool owns in new[] { false, true })
{
    Configure(option, owns, $"matrix-{option}-{owns}");
    var patch = new Patch_PesterAdmission();
    foreach (uint tag in Enumerable.Range(0, 4096).Select(i => (uint)i).Append(uint.MaxValue))
    foreach (uint visit in new uint[] { 1, 2, 3, 4, 0, uint.MaxValue })
    {
        NativePatchInterop.Reset(patch.Address);
        NativePatchInterop.Gpr[4] = tag; NativePatchInterop.Gpr[5] = visit;
        patch.Execute(new PatchContext(1));
        bool deny = PesterPolicy.Current.Suppress && tag == 403;
        Check(NativePatchInterop.OriginalCalls == (deny ? 0 : 1), "admission original count");
        Check(((NativePatchInterop.State & 2) != 0) == deny, "admission outcome");
        patch.OnFailure(new PatchContext(1));
        Check(NativePatchInterop.OriginalCalls == (deny ? 0 : 1), "recovery double original");
    }
}
Configure(ProfessorPesterOption.Shuffle, seed: "transition");
var admission = new Patch_PesterAdmission();
NativePatchInterop.Reset(admission.Address); NativePatchInterop.Gpr[4] = 403;
admission.Execute(new PatchContext(1));
Check(NativePatchInterop.OriginalCalls == 1, "pre-receipt denied");
long liveLease = PesterPolicy.Current.Bind(Slot("transition"), ProfessorPesterOption.Shuffle, []);
PesterPolicy.Current.Observe(liveLease, [600]);
NativePatchInterop.Reset(admission.Address); NativePatchInterop.Gpr[4] = 403; LogUtility.Throw = true;
admission.Execute(new PatchContext(1));
Check(NativePatchInterop.OriginalCalls == 0, "receipt or logger failed suppression");

Configure(ProfessorPesterOption.Disable, seed: "cleanup");
foreach (uint[] tags in new uint[][] { [], [403], [391,403], [403,391], [391,403,392], [403,403,391,403] })
foreach (bool wait in new[] { false, true })
foreach (bool viewed in new[] { false, true })
{
    var patch = new Patch_PesterPending();
    NativePatchInterop.Reset(patch.Address); NativePatchInterop.Queue(tags, pending: true);
    NativePatchInterop.Put(NativePatchInterop.Workspace + 0x14, wait ? 1u : 0);
    NativePatchInterop.Put(NativePatchInterop.Workspace + 0x18, 123); NativePatchInterop.Viewed = viewed;
    NativePatchInterop.Put(NativePatchInterop.Workspace + 0x10, 1); // A separate active actor may own this marker.
    patch.Execute(new PatchContext(1));
    bool remove = !wait || viewed;
    Check(NativePatchInterop.QueueTags(true).SequenceEqual(remove ? tags.Where(tag => tag != 403) : tags), "pending tag preservation");
    Check(NativePatchInterop.Freed.Count == (remove ? tags.Count(tag => tag == 403) : 0), "native free count");
    Check(NativePatchInterop.Destructed.Count == NativePatchInterop.Freed.Count, "owned list destruction");
    Check(NativePatchInterop.OriginalCalls == 1, "pending original count");
    Check(NativePatchInterop.Get(NativePatchInterop.Workspace + 0x10) == 1, "pending removal cleared active marker");
    if (remove && tags.Contains(403u)) Check(NativePatchInterop.Get(NativePatchInterop.Workspace + 0x14) == 0, "completed orphan wait remained");
    int calls = NativePatchInterop.GuestCalls.Count; NativePatchInterop.State = 0;
    patch.Execute(new PatchContext(1));
    Check(!remove || NativePatchInterop.GuestCalls.Count == calls, "repeated cleanup");
}
NativePatchInterop.Reset(0x823F9928); NativePatchInterop.Queue([403], pending: true);
NativePatchInterop.Put(NativePatchInterop.Node(0) + 8, NativePatchInterop.Actor);
new Patch_PesterPending().Execute(new PatchContext(1));
Check(NativePatchInterop.Freed.Count == 0 && NativePatchInterop.OriginalCalls == 0, "already-owned pending actor reached native creation again");
foreach (uint handle in new uint[] { 0, uint.MaxValue, 123 })
{
    var patch = new Patch_PesterPending();
    NativePatchInterop.Reset(patch.Address); NativePatchInterop.Queue([403,391], pending: true);
    NativePatchInterop.Put(NativePatchInterop.Node(1) + 0x10, 3);
    NativePatchInterop.Put(NativePatchInterop.Workspace + 0x14, 1);
    NativePatchInterop.Put(NativePatchInterop.Workspace + 0x18, handle); NativePatchInterop.Viewed = true;
    patch.Execute(new PatchContext(1));
    Check(NativePatchInterop.Get(NativePatchInterop.Workspace + 0x14) == 1 && NativePatchInterop.Get(NativePatchInterop.Workspace + 0x18) == handle, "ordinary introduction wait changed");
    Check(NativePatchInterop.QueueTags(true).SequenceEqual(new uint[] {391}), "shared intro retained Pester");
}
foreach (uint state in Enumerable.Range(0,15).Select(i => (uint)i))
{
    var patch = new Patch_PesterActive();
    NativePatchInterop.Reset(patch.Address); NativePatchInterop.Queue([391,403,392], pending: false);
    NativePatchInterop.Put(NativePatchInterop.Node(1) + 0x4C, state);
    patch.Execute(new PatchContext(1));
    Check(NativePatchInterop.QueueTags(false).SequenceEqual(new uint[] {391,403,392}), "active node freed");
    Check(NativePatchInterop.GuestCalls.Count == (state is 7 or 11 ? 0 : 1), "departure count");
    Check(NativePatchInterop.Get(NativePatchInterop.Node(1) + 0x4C) == (state == 11 ? 11 : 7), "departure state");
    NativePatchInterop.State = 0; int calls = NativePatchInterop.GuestCalls.Count;
    patch.Execute(new PatchContext(1));
    Check(NativePatchInterop.GuestCalls.Count == calls, "repeated departure");
}
foreach (bool suppress in new[] {false,true})
foreach (uint tag in new uint[] {390,391,392,393,402,403,57})
foreach (uint state in Enumerable.Range(0,15).Select(i => (uint)i))
{
    Configure(suppress ? ProfessorPesterOption.Disable : ProfessorPesterOption.Vanilla, seed: $"behaviour-{suppress}");
    var behaviour = new Patch_PesterBehaviour();
    NativePatchInterop.Reset(behaviour.Address);
    NativePatchInterop.Gpr[3] = NativePatchInterop.Node(0); NativePatchInterop.Gpr[4] = state;
    NativePatchInterop.Put(NativePatchInterop.Node(0) + 0x14, tag);
    behaviour.Execute(new PatchContext(1));
    Check(NativePatchInterop.Gpr[4] == (suppress && tag == 403 && state is not (7 or 11) ? 7u : state), "behaviour policy");
    Check(NativePatchInterop.OriginalCalls == 1, "behaviour original count");
    var factory = new Patch_PesterCreation();
    NativePatchInterop.Reset(factory.Address); NativePatchInterop.Gpr[4] = NativePatchInterop.Node(0);
    NativePatchInterop.Put(NativePatchInterop.Node(0) + 0x14, tag); factory.Execute(new PatchContext(1));
    Check(NativePatchInterop.OriginalCalls == (suppress && tag == 403 ? 0 : 1), "factory policy");
    if (suppress && tag == 403) Check(NativePatchInterop.Gpr[3] == 0, "factory bool result");
    var introduction = new Patch_PesterIntroduction();
    NativePatchInterop.Reset(introduction.Address); NativePatchInterop.Gpr[3] = tag;
    introduction.Execute(new PatchContext(1));
    Check(NativePatchInterop.OriginalCalls == (suppress && tag == 403 ? 0 : 1), "intro policy");
    if (suppress && tag == 403) Check(NativePatchInterop.Gpr[3] == uint.MaxValue, "intro handle result");
}
Configure(ProfessorPesterOption.Vanilla, seed: "vanilla-no-access");
foreach (Patch patch in new Patch[] {new Patch_PesterPending(), new Patch_PesterActive()})
{
    NativePatchInterop.Reset(patch.Address); patch.Execute(new PatchContext(1));
    Check(NativePatchInterop.OriginalCalls == 1 && NativePatchInterop.Reads == 0, "vanilla cleanup touched guest");
}
foreach (Patch patch in new Patch[] {new Patch_PesterAdmission(), new Patch_PesterPending(), new Patch_PesterActive()})
{
    NativePatchInterop.Reset(patch.Address); NativePatchInterop.Gpr[4] = 391; NativePatchInterop.ThrowOriginal = true;
    try { patch.Execute(new PatchContext(1)); } catch (InvalidOperationException) { patch.OnFailure(new PatchContext(1)); }
    Check(NativePatchInterop.OriginalCalls == 1, "failed original was retried");
}
var oldToggle = Environment.GetEnvironmentVariable("VIVAAP_EXPERIMENT_SUPPRESS_PESTER");
try
{
    foreach (string value in new[] { "0", "1", "invalid" })
    {
        Environment.SetEnvironmentVariable("VIVAAP_EXPERIMENT_SUPPRESS_PESTER", value);
        Check(!PesterPolicy.Current.Suppress, "removed override changed YAML policy");
    }
}
finally { Environment.SetEnvironmentVariable("VIVAAP_EXPERIMENT_SUPPRESS_PESTER", oldToggle); }
OfflineAndRecoveryScenarios.Run(Check, Reject);
StarterScenarios.Run(Check);
TutorialScenarios.Run(Check, Reject);
Console.WriteLine($"PASS: {cases:N0} assertions against production policy/patches with simulated interop. Native/gameplay validation is separate.");
}
catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
