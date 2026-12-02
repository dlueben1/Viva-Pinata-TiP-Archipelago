using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using VivaAP.Client.Interop;

namespace VivaAP.Client.Utils;

// Temporary AP_PERF=1 notification profiler. Delete this file and its PerfProfiler call sites to remove it.
// Hot paths only add to static counters; the existing presentation worker formats one summary per window.
internal static class PerfProfiler
{
    internal static readonly bool Enabled = Environment.GetEnvironmentVariable("AP_PERF") == "1";

    internal enum Stat { Tick, Ready, Submit, AddAlert, ShortPreview, Contains, Prune, Log }
    private static readonly string[] Names = ["tick", "ready", "submit", "addAlert", "shortPreview", "contains", "prune", "log"];
    private const long WindowMs = 5000;

    private static readonly long[] Count = new long[8], Total = new long[8], Max = new long[8];
    private static readonly long[] PrevCount = new long[8], PrevTotal = new long[8];
    private static long reads, writes, calls, submitted;
    private static long prevReads, prevWrites, prevCalls, prevSubmitted, nextReport;
    // Guest accesses are attributed to notifications only inside a Tick or ShortPreview scope.
    [ThreadStatic] private static int depth;

    // Inclusive timer: nested scopes (for example AddAlert inside Submit) are included in their parents.
    internal readonly struct Scope : IDisposable
    {
        private readonly Stat stat;
        private readonly long start;
        internal Scope(Stat stat)
        {
            this.stat = stat;
            if (Enabled && stat is Stat.Tick or Stat.ShortPreview) depth++;
            start = Enabled ? Stopwatch.GetTimestamp() : 0;
        }
        public void Dispose()
        {
            if (!Enabled) return;
            Record(stat, Stopwatch.GetTimestamp() - start);
            if (stat is Stat.Tick or Stat.ShortPreview) depth--;
        }
    }

    internal static Scope Time(Stat stat) => new(stat);
    internal static long Begin() => Enabled ? Stopwatch.GetTimestamp() : 0;
    internal static void End(Stat stat, long start) { if (Enabled) Record(stat, Stopwatch.GetTimestamp() - start); }
    internal static void CountSubmitted() { if (Enabled) Interlocked.Increment(ref submitted); }

    // Operations match PatchContext.Access: 5 = guest read, 6 = guest write, 9 = guest function call.
    internal static void GuestAccess(uint operation)
    {
        if (!Enabled || depth == 0) return;
        if (operation == 5) Interlocked.Increment(ref reads);
        else if (operation == 6) Interlocked.Increment(ref writes);
        else if (operation == 9) Interlocked.Increment(ref calls);
    }

    private static void Record(Stat stat, long ticks)
    {
        int i = (int)stat;
        Interlocked.Increment(ref Count[i]);
        Interlocked.Add(ref Total[i], ticks);
        if (ticks > Volatile.Read(ref Max[i])) Volatile.Write(ref Max[i], ticks); // Racy max is acceptable here.
    }

    // Fills the bridge's managed-patch Map breakdown for the last window; returns 0 when idle.
    [DllImport(InteropConstants.NativeDLL, CallingConvention = CallingConvention.Cdecl, EntryPoint = "VivaApPerfSummary")]
    private static extern int NativeSummary([Out] byte[] buffer, uint size);

    // Called from the existing 100 ms presentation worker; logs only when a window had activity.
    internal static void ReportIfDue()
    {
        if (!Enabled) return;
        long now = Environment.TickCount64;
        if (nextReport == 0) nextReport = now + WindowMs;
        if (now < nextReport) return;
        nextReport = now + WindowMs;

        double ms = 1000.0 / Stopwatch.Frequency;
        var line = new StringBuilder();
        for (int i = 0; i < Names.Length; i++)
        {
            long count = Volatile.Read(ref Count[i]), total = Volatile.Read(ref Total[i]);
            long windowCount = count - PrevCount[i], windowTotal = total - PrevTotal[i];
            long max = Interlocked.Exchange(ref Max[i], 0);
            PrevCount[i] = count;
            PrevTotal[i] = total;
            if (windowCount == 0) continue;
            line.Append(FormattableString.Invariant(
                $" {Names[i]}[n={windowCount} total={windowTotal * ms:F2} avg={windowTotal * ms / windowCount:F3} max={max * ms:F2}]"));
        }
        long r = Volatile.Read(ref reads), w = Volatile.Read(ref writes), c = Volatile.Read(ref calls), s = Volatile.Read(ref submitted);
        long dr = r - prevReads, dw = w - prevWrites, dc = c - prevCalls, ds = s - prevSubmitted;
        prevReads = r; prevWrites = w; prevCalls = c; prevSubmitted = s;
        if (line.Length != 0 || dr + dw + dc + ds != 0)
            ArchipelagoClient.SafeLog(
                $"[AP_PERF notifications 5s, ms, inclusive] tick n = dispatch attempts;{line} | guest reads={dr} writes={dw} calls={dc} | submitted={ds}");
        try
        {
            var buffer = new byte[1280];
            int length = NativeSummary(buffer, (uint)buffer.Length);
            if (length > 0) ArchipelagoClient.SafeLog(Encoding.UTF8.GetString(buffer, 0, length));
        }
        catch (Exception ex) { ArchipelagoClient.SafeLog($"[AP_PERF] bridge summary unavailable: {ex.Message}"); }
    }
}
