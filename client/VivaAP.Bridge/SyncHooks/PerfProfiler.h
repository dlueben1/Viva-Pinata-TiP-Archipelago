#pragma once
// Temporary AP_PERF=1 shop profiler. Delete this file and its perf:: call sites to remove it.
// Game-thread only: shop hooks run on the guest thread, so counters are plain integers.
#include "../Logger.h"
#include <algorithm>
#include <chrono>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <Windows.h>

namespace vivaap::perf {

inline const bool kEnabled = [] {
    char value[4]{};
    size_t required = 0;
    return getenv_s(&required, value, sizeof(value), "AP_PERF") == 0 && value[0] == '1' && value[1] == 0;
}();

inline int64_t Now() noexcept {
    return std::chrono::duration_cast<std::chrono::nanoseconds>(
        std::chrono::steady_clock::now().time_since_epoch()).count();
}
inline double Ms(int64_t ns) noexcept { return static_cast<double>(ns) / 1e6; }

struct Timer {
    uint32_t n = 0;
    int64_t total = 0, max = 0;
    void Add(int64_t d) noexcept { ++n; total += d; if (d > max) max = d; }
};

// Per-Map breakdown. Laps are exclusive; queryRepeat and hostRead are sampled 1/64 and excluded from total.
struct MapStats {
    Timer total, ptrFirst, ptrSecond, query, queryRepeat, hostRead;
    uint64_t regionSum = 0, regionMax = 0;
    uint32_t reused = 0, regions = 0, lastType = 0, lastProtect = 0;
    uintptr_t lastBase = 0, lastEnd = 0;
};

class MapProbe {
public:
    explicit MapProbe(MapStats* s) noexcept : s_(kEnabled ? s : nullptr) {
        if (s_) start_ = last_ = Now();
    }
    ~MapProbe() { if (s_) s_->total.Add(Now() - start_ - extra_); }
    MapProbe(const MapProbe&) = delete;
    MapProbe& operator=(const MapProbe&) = delete;

    void Lap(Timer MapStats::* slot) noexcept {
        if (!s_) return;
        const int64_t t = Now();
        (s_->*slot).Add(t - last_);
        last_ = t;
    }

    // Same result as VirtualQuery. Region reuse is measured against the previous Map of this operation.
    SIZE_T Query(const void* begin, uint32_t address, uint32_t size, MEMORY_BASIC_INFORMATION& r,
                 uint32_t (*readU32)(uint32_t)) noexcept {
        const SIZE_T got = VirtualQuery(begin, &r, sizeof(r));
        if (!s_) return got;
        Lap(&MapStats::query);
        const auto p = reinterpret_cast<uintptr_t>(begin);
        if (got) {
            if (s_->lastEnd && p >= s_->lastBase && p + size <= s_->lastEnd) ++s_->reused;
            s_->lastBase = reinterpret_cast<uintptr_t>(r.BaseAddress);
            s_->lastEnd = s_->lastBase + r.RegionSize;
            s_->lastType = r.Type;
            s_->lastProtect = r.Protect;
            s_->regionSum += r.RegionSize;
            ++s_->regions;
            if (r.RegionSize > s_->regionMax) s_->regionMax = r.RegionSize;
        }
        if ((s_->total.n & 63) == 0) Sample(begin, address, size, r, got, readU32);
        return got;
    }

private:
    void LapExtra(Timer MapStats::* slot) noexcept {
        const int64_t t = Now();
        (s_->*slot).Add(t - last_);
        extra_ += t - last_;
        last_ = t;
    }
    // Read-only probes of an already-validated address; they never affect the Map result.
    void Sample(const void* begin, uint32_t address, uint32_t size, const MEMORY_BASIC_INFORMATION& r,
                SIZE_T got, uint32_t (*readU32)(uint32_t)) noexcept {
        MEMORY_BASIC_INFORMATION again{};
        VirtualQuery(begin, &again, sizeof(again));
        LapExtra(&MapStats::queryRepeat);
        const auto offset = reinterpret_cast<uintptr_t>(begin) - reinterpret_cast<uintptr_t>(r.BaseAddress);
        if (got && readU32 && size == 4 && r.State == MEM_COMMIT && !(r.Protect & PAGE_GUARD) &&
            (r.Protect & (PAGE_READONLY | PAGE_READWRITE | PAGE_WRITECOPY | PAGE_EXECUTE_READ |
                          PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY)) &&
            offset < r.RegionSize && 4 <= r.RegionSize - offset) {
            volatile uint32_t sink = readU32(address);
            (void)sink;
            LapExtra(&MapStats::hostRead);
        }
    }
    MapStats* s_;
    int64_t start_ = 0, last_ = 0, extra_ = 0;
};

// One operation (a refresh or a reel build). Timers are inclusive of anything nested in them.
struct Section {
    const char* name;
    Timer total, original, seedMatch, findPending, membership, publisher, findRecord;
    MapStats mapStats;
    uint32_t map = 0, virtualQuery = 0, visited = 0, attempts = 0, label = 0;
    // SeedQueuesMatch scan shape: row locality and how the tag reads were grouped.
    uint32_t seedScans = 0, seedOcc = 0, seedUnique = 0, seedClusters = 0, seedSplits = 0, seedSingles = 0;
    uint32_t seedPages = 0, gap256 = 0, gap4k = 0, gap16k = 0, gapFar = 0, seedSpanMax = 0;
    bool active = false, marked = false;
    explicit Section(const char* n) noexcept : name(n) {}
    void Reset() noexcept { *this = Section(name); }
};

inline Section refresh{"shop-refresh shop"};
inline Section reel{"reel-built class"};
inline Section* cur = nullptr; // Null outside an operation, and while the original game call runs.
inline MapStats* CurrentMapStats() noexcept { return kEnabled && cur ? &cur->mapStats : nullptr; }
inline MapStats appMap; // Managed patch Access reads/writes (all patches), reported through VivaApPerfSummary.

class Line {
public:
    template <class... A>
    void Add(const char* format, A... args) noexcept {
        if (len_ >= sizeof(buf_) - 1) return;
        const int written = std::snprintf(buf_ + len_, sizeof(buf_) - len_, format, args...);
        if (written > 0) len_ = (std::min)(len_ + static_cast<size_t>(written), sizeof(buf_) - 1);
    }
    void Add(const char* label, const Timer& t) noexcept {
        if (t.n) Add(" %s[n=%u tot=%.3f avg=%.3f max=%.3f]", label, t.n, Ms(t.total),
                     Ms(t.total) / t.n, Ms(t.max));
    }
    const char* c_str() const noexcept { return buf_; }
private:
    char buf_[2048]{};
    size_t len_ = 0;
};

// rest = Map total minus the three exclusive laps (argument checks, region checks, return).
inline void AppendMap(Line& line, const MapStats& m) noexcept {
    if (!m.total.n) return;
    const int64_t rest = m.total.total - m.ptrFirst.total - m.ptrSecond.total - m.query.total;
    line.Add(" | Map:");
    line.Add("total", m.total);
    line.Add("ptrFirst", m.ptrFirst);
    line.Add("ptrSecond", m.ptrSecond);
    line.Add("query", m.query);
    line.Add("queryRepeat(1/64)", m.queryRepeat);
    line.Add("hostReadU32(1/64)", m.hostRead);
    line.Add(" rest=%.3f region[max=%.0fKB avg=%.0fKB reused=%u/%u type=0x%x protect=0x%x]",
             Ms(rest > 0 ? rest : 0), static_cast<double>(m.regionMax) / 1024.0,
             m.regions ? static_cast<double>(m.regionSum) / m.regions / 1024.0 : 0.0,
             m.reused, m.regions, m.lastType, m.lastProtect);
}

inline void Print(const Section& s) noexcept {
    try {
        Line line;
        const int64_t ours = s.total.total - s.original.total;
        // total is inclusive of original; ours = total - original. Times are in milliseconds.
        line.Add("[AP_PERF] %s=%u total=%.3f original=%.3f ours=%.3f |", s.name, s.label,
                 Ms(s.total.total), Ms(s.original.total), Ms(ours > 0 ? ours : 0));
        line.Add("seedMatch", s.seedMatch);
        line.Add("findPending", s.findPending);
        line.Add("membership", s.membership);
        line.Add("publisher", s.publisher);
        line.Add("findRecord", s.findRecord);
        line.Add(" | map=%u virtualQuery=%u pendingVisited=%u publishAttempts=%u",
                 s.map, s.virtualQuery, s.visited, s.attempts);
        if (s.seedScans)
            line.Add(" | seed[scans=%u occ=%u unique=%u clusters=%u splits=%u singles=%u pages=%u gaps<=256B:%u <=4K:%u <=16K:%u >16K:%u maxSpan=%.0fKB]",
                     s.seedScans, s.seedOcc, s.seedUnique, s.seedClusters, s.seedSplits, s.seedSingles, s.seedPages,
                     s.gap256, s.gap4k, s.gap16k, s.gapFar, static_cast<double>(s.seedSpanMax) / 1024.0);
        AppendMap(line, s.mapStats);
        vivaap::Log(REXFABRIC_LOG_INFO, line.c_str());
    } catch (...) {}
}

// Formats and resets the managed-patch Map window for the C# 5 s report. Returns 0 when idle.
inline int TakeAppMapSummary(char* buffer, uint32_t size) noexcept {
    if (!kEnabled || !buffer || !size || !appMap.total.n) return 0;
    Line line;
    line.Add("[AP_PERF bridge managed-patch memory access 5s, ms]");
    AppendMap(line, appMap);
    appMap = MapStats{};
    const size_t n = (std::min)(std::strlen(line.c_str()), static_cast<size_t>(size) - 1);
    std::memcpy(buffer, line.c_str(), n);
    buffer[n] = 0;
    return static_cast<int>(n);
}

// Outermost scope of a hook. Prints one summary on exit if Mark() was called.
class Run {
public:
    explicit Run(Section& s) noexcept {
        if (!kEnabled || s.active) return;
        s_ = &s;
        s.Reset();
        s.active = true;
        prev_ = cur;
        cur = &s;
        start_ = Now();
    }
    void Mark(uint32_t label) noexcept { if (s_) { s_->marked = true; s_->label = label; } }
    ~Run() {
        if (!s_) return;
        s_->total.Add(Now() - start_);
        cur = prev_;
        s_->active = false;
        if (s_->marked) Print(*s_);
    }
    Run(const Run&) = delete;
    Run& operator=(const Run&) = delete;
private:
    Section* s_ = nullptr;
    Section* prev_ = nullptr;
    int64_t start_ = 0;
};

// Wraps the original game call. Attribution is paused so game-internal work is not counted as ours.
class Original {
public:
    Original() noexcept {
        if (!kEnabled || !cur) return;
        s_ = cur;
        cur = nullptr;
        start_ = Now();
    }
    ~Original() {
        if (!s_) return;
        s_->original.Add(Now() - start_);
        cur = s_;
    }
    Original(const Original&) = delete;
    Original& operator=(const Original&) = delete;
private:
    Section* s_ = nullptr;
    int64_t start_ = 0;
};

class Scope {
public:
    explicit Scope(Timer Section::* slot) noexcept {
        if (!kEnabled || !cur) return;
        t_ = &(cur->*slot);
        start_ = Now();
    }
    ~Scope() { if (t_) t_->Add(Now() - start_); }
    Scope(const Scope&) = delete;
    Scope& operator=(const Scope&) = delete;
private:
    Timer* t_ = nullptr;
    int64_t start_ = 0;
};

inline void Inc(uint32_t Section::* counter) noexcept {
    if (kEnabled && cur) ++(cur->*counter);
}

// Records the address distribution of the sorted, unique pending-row pointers of one scan.
inline void NoteSeedRows(const uint32_t* unique, size_t count, size_t occurrences) noexcept {
    if (!kEnabled || !cur) return;
    Section& s = *cur;
    ++s.seedScans;
    s.seedOcc += static_cast<uint32_t>(occurrences);
    s.seedUnique += static_cast<uint32_t>(count);
    uint32_t previousPage = ~0u;
    for (size_t i = 0; i < count; ++i) {
        if ((unique[i] >> 12) != previousPage) { ++s.seedPages; previousPage = unique[i] >> 12; }
        if (!i) continue;
        const uint32_t gap = unique[i] - unique[i - 1];
        ++(gap <= 0x100 ? s.gap256 : gap <= 0x1000 ? s.gap4k : gap <= 0x4000 ? s.gap16k : s.gapFar);
    }
    if (count > 1 && unique[count - 1] - unique[0] > s.seedSpanMax) s.seedSpanMax = unique[count - 1] - unique[0];
}

} // namespace vivaap::perf
