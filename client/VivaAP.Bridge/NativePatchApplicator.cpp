/**
 * @file NativePatchApplicator.cpp
 * @brief Dispatches managed patch decisions through guarded guest operations.
 */

#include "pch.h"
#include "NativePatchApplicator.h"
#include <Windows.h>
#include <array>
#include <atomic>
#include <condition_variable>
#include <cstddef>
#include <cstring>
#include <mutex>

namespace {

#pragma region ABI values and invocation state
constexpr uint32_t kMaximumGuestCallArguments = 8;
constexpr uint32_t kMaximumMappedRangeSize = 65536;
constexpr uint32_t kMinimumMappedGuestAddress = 0x10000;
constexpr uint32_t kMaximumHookSpecifications = 64;

enum InvocationState : uint32_t {
    OriginalStarted = 1u,
    ReplacementSelected = 2u,
    GuestSideEffectsStarted = 4u,
    OriginalCompleted = 8u,
};

enum PatchOperation : uint32_t {
    ReadGeneralPurposeRegister = 1,
    WriteGeneralPurposeRegister = 2,
    ReadFloatingPointRegister = 3,
    WriteFloatingPointRegister = 4,
    ReadGuestMemory = 5,
    WriteGuestMemory = 6,
    RunOriginalFunction = 7,
    SelectReplacement = 8,
    CallGuestFunction = 9,
    ReadInvocationState = 10,
    CheckWritableGuestRange = 11,
};

using Dispatcher = void(__cdecl*)(uint32_t, uint64_t);
/** @brief One hook identifier and its retail guest address, supplied by managed code. */
struct Specification {
    uint32_t id;
    uint32_t address;
};

/**
 * @brief Fixed request layout used by the managed guest-call operation.
 * @note This payload crosses the C ABI boundary; preserve field order and width.
 */
struct GuestCall {
    uint32_t address;
    uint32_t count;
    uint64_t args[kMaximumGuestCallArguments];
    uint64_t result;
};

/** @brief Couples a hook specification to the RexFabric callback handle. */
struct Slot {
    Specification spec{};
    RexFabricHookId hook{};
};
/**
 * @brief Per-thread invocation state; tokens are never host pointers.
 * @note The stack-linked lifetime is restricted to the current native thread.
 */
struct Invocation {
    Invocation* parent;
    uint64_t token;
    RexFabricCall* call;
    Slot* slot;
    uint32_t state{};
};
const RexFabricApi* api{};
RexFabricMod* mod{};
std::array<Slot, kMaximumHookSpecifications> slots;
size_t used{};
std::mutex registration, admission;
std::condition_variable drained;
Dispatcher dispatcher{};
bool enabled{}, stopping{};
uint32_t inFlight{};
std::atomic<uint64_t> nextToken{1};
thread_local Invocation* current{};
#pragma endregion

#pragma region Guest memory and invocation dispatch
/**
 * @brief Terminates the process when dispatcher state makes fallback unsafe.
 */
[[noreturn]] void ContractFailure() {
    // Continuing after partially executed guest policy has no generic safe rollback.
    OutputDebugStringA("VivaAP native patch contract violation; refusing unsafe original fallback.\n");
    RaiseFailFastException(nullptr, nullptr, 0);
    std::terminate();
}

/**
 * @brief Validates a contiguous guest range and returns its host mapping.
 * @param address Guest address at the start of the requested range.
 * @param size Number of bytes requested.
 * @param write Whether the caller intends to modify the range.
 * @return Host mapping when the whole range is accessible with requested rights;
 *         otherwise nullptr. Executable pages are never writable through this API.
 */
const uint8_t* Map(uint32_t address, uint32_t size, bool write) {
    if (address < kMinimumMappedGuestAddress || !size ||
        size > kMaximumMappedRangeSize || size - 1 > UINT32_MAX - address) {
        return nullptr;
    }

    auto* first = static_cast<const uint8_t*>(api->guest_pointer(address));
    auto* last = static_cast<const uint8_t*>(api->guest_pointer(address + size - 1));
    if (!first || !last ||
        reinterpret_cast<uintptr_t>(last) - reinterpret_cast<uintptr_t>(first) != size - 1) {
        return nullptr;
    }

    MEMORY_BASIC_INFORMATION region{};
    if (!VirtualQuery(first, &region, sizeof(region)) ||
        region.State != MEM_COMMIT || (region.Protect & PAGE_GUARD)) {
        return nullptr;
    }

    const auto offset = reinterpret_cast<uintptr_t>(first) - reinterpret_cast<uintptr_t>(region.BaseAddress);
    if (offset >= region.RegionSize || size > region.RegionSize - offset) {
        return nullptr;
    }

    // Never permit executable memory modification through the managed patch API.
    switch (region.Protect & 0xff) {
    case PAGE_READWRITE:
    case PAGE_WRITECOPY:
        return first;
    case PAGE_READONLY:
    case PAGE_EXECUTE_READ:
    case PAGE_EXECUTE_READWRITE:
    case PAGE_EXECUTE_WRITECOPY:
        return write ? nullptr : first;
    default:
        return nullptr;
    }
}

void Run(Slot& slot, RexFabricCall* call, Dispatcher dispatch);

void Original(Invocation& invocation) {
    if (invocation.state & (OriginalStarted | ReplacementSelected)) {
        ContractFailure();
    }

    // Record the attempt before entering guest code because it may fail after side effects.
    invocation.state |= OriginalStarted;
    api->call_next(invocation.call);
    invocation.state |= OriginalCompleted;
}

/**
 * @brief Invokes managed policy and enforces exactly one original/replacement outcome.
 */
void Run(Slot& slot, RexFabricCall* call, Dispatcher dispatch) {
    Invocation invocation{current, nextToken.fetch_add(1, std::memory_order_relaxed), call, &slot};
    current = &invocation;
    try {
        dispatch(slot.spec.id, invocation.token);
    } catch (...) {
        ContractFailure();
    }

    // If the dispatcher returned without an outcome, only a side-effect-free path may fall back.
    if (!(invocation.state & (OriginalStarted | ReplacementSelected))) {
        if (invocation.state & GuestSideEffectsStarted) {
            ContractFailure();
        }

        Original(invocation);
    }

    current = invocation.parent;
}

void Hook(RexFabricCall* call, void* user) {
    Dispatcher dispatch;
    {
        std::lock_guard lock(admission);
        dispatch = enabled && !stopping ? dispatcher : nullptr;
        if (dispatch) {
            ++inFlight;
        }
    }

    if (!dispatch) {
        api->call_next(call);
        return;
    }

    Run(*static_cast<Slot*>(user), call, dispatch);
    {
        std::lock_guard lock(admission);
        if (--inFlight == 0) {
            drained.notify_all();
        }
    }
}
/** @brief Checks the host callbacks required by patch dispatch and guest access. */
bool Available() {
    return api && mod &&
        api->size >= offsetof(RexFabricApi, write_u32) + sizeof(api->write_u32) &&
        api->is_hookable && api->hook && api->unhook && api->call_next &&
        api->get_gpr && api->set_gpr && api->get_fpr && api->set_fpr &&
        api->call_guest && api->guest_pointer;
}
#pragma endregion

}

#pragma region Applicator lifecycle
namespace vivaap {
void InitializePatchApplicator(const RexFabricApi* value, RexFabricMod* owner) {
    api = value;
    mod = owner;
}

void ShutdownPatchApplicator() {
    if (current) {
        ContractFailure();
    }

    std::unique_lock registrations(registration);
    {
        std::lock_guard lock(admission);
        enabled = false;
        stopping = true;
    }

    // Slots are process-lifetime storage. unhook need not drain a chain already copied by the runtime.
    for (size_t i = 0; i < used; ++i) {
        if (slots[i].hook && api->unhook(slots[i].hook)) {
            slots[i].hook = 0;
        }
    }

    // Release registration before waiting so callback draining cannot hold this lock.
    registrations.unlock();
    {
        std::unique_lock lock(admission);
        drained.wait(lock, [] {
            return inFlight == 0;
        });
        dispatcher = nullptr;
    }
}
}
#pragma endregion

#pragma region Managed patch exports
/**
 * @brief Installs one complete set of managed-dispatched guest hooks.
 * @param dispatch Managed callback using the native Windows x64 ABI.
 * @param specs Array of unique hook identifiers and guest addresses.
 * @param count Number of specifications in the array.
 * @return 0 on success; nonzero identifies unavailable input/capabilities,
 *         invalid specifications, duplicate identifiers/addresses, or hook failure.
 * @note C ABI export. Hooks remain inert until every registration succeeds.
 */
extern "C" REXFABRIC_MOD_EXPORT int VivaApPatchInstall(
    Dispatcher dispatch,
    const Specification* specs,
    uint32_t count) {
    std::lock_guard registrations(registration);
    if (!Available() || !dispatch || !specs || !count || count > slots.size() || used || stopping) {
        return 1;
    }

    for (uint32_t i = 0; i < count; ++i) {
        if (!specs[i].id || !api->is_hookable(specs[i].address)) {
            return 2;
        }

        for (uint32_t j = 0; j < i; ++j) {
            if (specs[i].id == specs[j].id || specs[i].address == specs[j].address) {
                return 3;
            }
        }
    }

    // All hooks stay inert until the complete registration set exists.
    for (uint32_t i = 0; i < count; ++i) {
        auto& slot = slots[used++];
        slot.spec = specs[i];
        slot.hook = api->hook(mod, specs[i].address, Hook, &slot);
        if (!slot.hook) {
            for (size_t j = 0; j < used; ++j) {
                if (slots[j].hook && api->unhook(slots[j].hook)) {
                    slots[j].hook = 0;
                }
            }

            return 4;
        }
    }

    std::lock_guard lock(admission);
    dispatcher = dispatch;
    enabled = true;
    return 0;
}

/** @brief C ABI shutdown export for the native patch applicator. */
extern "C" REXFABRIC_MOD_EXPORT void VivaApPatchStop() {
    vivaap::ShutdownPatchApplicator();
}

/**
 * @brief Checks whether RexFabric permits a guest address to be hooked.
 * @param address Retail guest address.
 * @return Nonzero when the host reports the address as hookable.
 */
extern "C" REXFABRIC_MOD_EXPORT int VivaApPatchIsHookable(uint32_t address) {
    return api && api->size >= offsetof(RexFabricApi, is_hookable) + sizeof(api->is_hookable) &&
        api->is_hookable && api->is_hookable(address);
}

// The handle is a monotonically unique token, never a host pointer. Only the innermost invocation
// on THIS native thread can use it; stale, outer-during-nesting, and foreign-thread calls fail.
/**
 * @brief Performs one operation against the current native invocation.
 * @note Only the innermost invocation on the calling thread may use its token.
 *       Operation values and payload layouts are a C ABI contract with managed code.
 */
extern "C" REXFABRIC_MOD_EXPORT int VivaApPatchAccess(
    uint64_t token,
    uint32_t operation,
    uint32_t argument,
    void* data,
    uint32_t size) {
    auto* p = current;
    if (!p || p->token != token) {
        return 1;
    }

    if (operation == RunOriginalFunction) {
        if (p->state & (OriginalStarted | ReplacementSelected)) {
            return 2;
        }

        Original(*p);
        return 0;
    }

    if (operation == SelectReplacement) {
        if (p->state & (OriginalStarted | ReplacementSelected)) {
            return 2;
        }

        p->state |= ReplacementSelected;
        return 0;
    }

    if (operation == CheckWritableGuestRange) {
        return Map(argument, size, true) ? 0 : 4;
    }

    if (!data) {
        return 3;
    }

    if (operation == ReadInvocationState && size == sizeof(uint32_t)) {
        *static_cast<uint32_t*>(data) = p->state;
        return 0;
    }

    if (operation >= ReadGeneralPurposeRegister && operation <= WriteFloatingPointRegister) {
        if (argument > 31 || size != sizeof(uint64_t)) {
            return 3;
        }

        auto& bits = *static_cast<uint64_t*>(data);
        auto& real = *static_cast<double*>(data);

        if (operation == ReadGeneralPurposeRegister) {
            bits = api->get_gpr(p->call, argument);
        }

        if (operation == WriteGeneralPurposeRegister) {
            p->state |= GuestSideEffectsStarted;
            api->set_gpr(p->call, argument, bits);
        }

        if (operation == ReadFloatingPointRegister) {
            real = api->get_fpr(p->call, argument);
        }

        if (operation == WriteFloatingPointRegister) {
            p->state |= GuestSideEffectsStarted;
            api->set_fpr(p->call, argument, real);
        }

        return 0;
    }

    if (operation == ReadGuestMemory || operation == WriteGuestMemory) {
        const auto* memory = Map(argument, size, operation == WriteGuestMemory);
        if (!memory) {
            return 4;
        }

        if (operation == ReadGuestMemory) {
            std::memcpy(data, memory, size);
        } else {
            p->state |= GuestSideEffectsStarted;
            std::memcpy(const_cast<uint8_t*>(memory), data, size);
        }

        return 0;
    }

    if (operation == CallGuestFunction && size == sizeof(GuestCall)) {
        auto& request = *static_cast<GuestCall*>(data);

        if (request.count > kMaximumGuestCallArguments ||
            !api->is_hookable(request.address)) {
            return 3;
        }

        // A guest call may have changed state even when it never returns.
        p->state |= GuestSideEffectsStarted;
        request.result = api->call_guest(p->call, request.address, request.args, request.count);
        return 0;
    }

    return 3;
}
#pragma endregion
