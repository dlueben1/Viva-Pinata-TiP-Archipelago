using VivaAP.Client.Patches;
using VivaAP.Client.Patches.Pester;
using VivaAP.Client.Interop;
using VivaAP.Client.Utils;

int cases = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}
foreach (bool enabled in new[] { false, true })
{
    var patch = new Patch_PesterAdmission(enabled);
    long expectedCount = 0;
    foreach (uint tag in Enumerable.Range(0, 4096).Select(i => (uint)i).Concat(new[] { uint.MaxValue }))
    foreach (uint visit in new uint[] { 1, 2, 3, 4, 0, uint.MaxValue })
    {
        NativePatchInterop.Reset(tag, visit);
        var c = new PatchContext(1);
        patch.Execute(c);
        bool deny = enabled && tag == 403;
        if (deny) expectedCount++;
        Check(NativePatchInterop.OriginalCalls == (deny ? 0 : 1), $"original {enabled}/{tag}/{visit}");
        Check(c.OriginalSkipped == deny && c.HasOutcome, "outcome");
        Check(patch.DeniedCount == expectedCount, "denial counter");
        Check(LogUtility.Messages.Count == (deny ? 1 : 0), "log count");
        if (deny) Check(LogUtility.Messages[0].Contains($"visitType={visit} deniedTotal={expectedCount}"), "log fields");
        patch.OnFailure(c); // Recovery after either outcome must not execute original again.
        Check(NativePatchInterop.OriginalCalls == (deny ? 0 : 1), "recovery double call");
        cases++;
    }
}
var failingLog = new Patch_PesterAdmission(true);
NativePatchInterop.Reset(403, 1); LogUtility.Throw = true;
var context = new PatchContext(1); failingLog.Execute(context); failingLog.OnFailure(context);
Check(context.OriginalSkipped && NativePatchInterop.OriginalCalls == 0 && failingLog.DeniedCount == 1, "logging failure changes policy");
NativePatchInterop.Reset(391, 1); NativePatchInterop.ThrowOriginal = true;
try { failingLog.Execute(context); } catch (InvalidOperationException) { failingLog.OnFailure(context); }
Check(NativePatchInterop.OriginalCalls == 1 && context.OriginalStarted, "original exception retried");
var previous = Environment.GetEnvironmentVariable(Patch_PesterAdmission.Toggle);
try
{
    foreach (var (value, expected) in new (string?, bool)[] { (null, true), ("", true), ("0", false), ("1", true) })
    {
        Environment.SetEnvironmentVariable(Patch_PesterAdmission.Toggle, value);
        Check(Patch_PesterAdmission.ReadEnabled() == expected, "startup toggle");
    }
    Environment.SetEnvironmentVariable(Patch_PesterAdmission.Toggle, "invalid");
    bool rejected = false;
    try { Patch_PesterAdmission.ReadEnabled(); } catch (InvalidOperationException) { rejected = true; }
    Check(rejected, "invalid toggle accepted");
}
finally { Environment.SetEnvironmentVariable(Patch_PesterAdmission.Toggle, previous); }
Console.WriteLine($"PASS: {cases} production callback cases plus logging-failure and toggle checks. Simulated interop; no native registration/gameplay claim.");

namespace VivaAP.Client.Utils
{
    internal static class PerfProfiler { internal static void GuestAccess(uint operation) { } }
    internal static class LogUtility
    {
        internal static readonly List<string> Messages = [];
        internal static bool Throw;
        internal static void Info(string message) { if (Throw) throw new Exception("logger unavailable"); Messages.Add(message); }
    }
}
namespace VivaAP.Client.Interop
{
    // Exercises the production PatchContext operation contract; all unexpected writes/calls fail.
    internal static unsafe class NativePatchInterop
    {
        internal struct GuestCall { internal uint Address, Count; internal fixed ulong Arguments[8]; internal ulong Result; }
        internal static uint State, Tag, Visit;
        internal static int OriginalCalls;
        internal static bool ThrowOriginal;
        internal static void Reset(uint tag, uint visit)
        { State = 0; Tag = tag; Visit = visit; OriginalCalls = 0; ThrowOriginal = false; LogUtility.Messages.Clear(); LogUtility.Throw = false; }
        internal static int Access(ulong token, uint operation, uint argument, void* data, uint size)
        {
            if (token != 1) throw new Exception("unexpected token");
            switch (operation)
            {
                case 1: *(ulong*)data = argument switch { 4 => Tag, 5 => Visit, _ => throw new Exception("unexpected register read") }; break;
                case 7: if ((State & 3) != 0) throw new Exception("double outcome"); State |= 1; OriginalCalls++; if (ThrowOriginal) throw new InvalidOperationException("original failed"); State |= 8; break;
                case 8: if ((State & 3) != 0) throw new Exception("double outcome"); State |= 2; break;
                case 10: *(uint*)data = State; break;
                default: throw new Exception($"unexpected interop operation {operation}");
            }
            return 0;
        }
    }
}
