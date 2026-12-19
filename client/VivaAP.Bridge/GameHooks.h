/**
 * @file GameHooks.h
 * @brief Declares the native hook event ABI and hook management exports.
 */

#pragma once

#include "include/rexfabric/api.h"

#include <cstddef>
#include <cstdint>

/**
 * @brief Fixed-layout event copied from a registered native hook callback.
 * @note This structure is shared across the native/managed boundary. Keep its
 *       128-byte field order and offsets synchronized with the managed mirror.
 *       All address fields are retail 32-bit guest addresses. Guest register
 *       values are carried in host-order u64 values.
 */
struct VivaApHookEvent {
    uint64_t hookId;       /**< Module-local identifier returned by registration. */
    uint64_t r3;           /**< Value of guest GPR 3 at callback entry. */
    uint64_t r4;           /**< Value of guest GPR 4 at callback entry. */
    uint64_t keyBefore;    /**< Optional 64-bit entry snapshot; zero when uncaptured. */
    uint64_t keyAfter;     /**< Reserved and always zero; transient records are not reread. */
    uint32_t address;      /**< Guest address of the registered hook. */
    uint32_t before;       /**< Optional 32-bit entry snapshot. */
    uint32_t after;        /**< Optional post-call 32-bit snapshot. */
    uint32_t flags;        /**< Bitmask of the captured value groups. */
    char text[72];         /**< Entry byte string; source capture is capped at 68 bytes. */
};

/** @brief Event flag indicating the watched 32-bit value was sampled both before and after. */
inline constexpr uint32_t kVivaApHookFlagFieldPair = 1u << 0;

/** @brief Event flag indicating the 64-bit key was captured at call entry. */
inline constexpr uint32_t kVivaApHookFlagKeyAtEntry = 1u << 1;

/** @brief Event flag indicating text was captured at call entry. */
inline constexpr uint32_t kVivaApHookFlagTextAtEntry = 1u << 2;

static_assert(sizeof(VivaApHookEvent) == 128);
static_assert(offsetof(VivaApHookEvent, hookId) == 0);
static_assert(offsetof(VivaApHookEvent, r3) == 8);
static_assert(offsetof(VivaApHookEvent, r4) == 16);
static_assert(offsetof(VivaApHookEvent, keyBefore) == 24);
static_assert(offsetof(VivaApHookEvent, keyAfter) == 32);
static_assert(offsetof(VivaApHookEvent, address) == 40);
static_assert(offsetof(VivaApHookEvent, before) == 44);
static_assert(offsetof(VivaApHookEvent, after) == 48);
static_assert(offsetof(VivaApHookEvent, flags) == 52);
static_assert(offsetof(VivaApHookEvent, text) == 56);

namespace vivaap {

/**
 * @brief Supplies the host API and module handle used by native hook callbacks.
 * @param api Borrowed RexFabric API table, valid for the module lifetime.
 * @param mod Host-owned module handle used when registering callbacks.
 */
void InitializeHooks(const RexFabricApi* api, RexFabricMod* mod);

/**
 * @brief Disables and unregisters every hook created by this module.
 * @note Call before the host API or module handle becomes invalid.
 */
void ShutdownHooks();

} // namespace vivaap

extern "C" {

/**
 * @brief Registers a hook that captures selected call-entry values.
 * @param address Retail guest address to hook.
 * @param fieldEnabled Whether to sample a 32-bit field before and after the call.
 * @param fieldBaseRegister GPR supplying the field base when enabled.
 * @param fieldOffset Byte offset of the watched field.
 * @param keyEnabled Whether to capture a 64-bit key before the call.
 * @param keyBaseRegister GPR supplying the key base when enabled.
 * @param keyOffset Byte offset of the key.
 * @param textEnabled Whether to capture a bounded C string before the call.
 * @param textBaseRegister GPR supplying the text base when enabled.
 * @param textOffset Byte offset of the string.
 * @param id Receives the module-local hook identifier on success.
 * @return 0 on success; 1 for invalid input, 2 for unavailable host state or
 *         capabilities, 3 for an unhookable address, 4 for capacity exhaustion,
 *         or 5 when host hook creation fails.
 * @note C ABI export. Register indices are 0..31, guest addresses are 32-bit
 *       values, and enabled fields must be 0 or 1. A successful registration is
 *       process-lifetime; an unhooked slot is never reused because a copied native
 *       callback may still be in flight.
 * @warning The guest text encoding is not established by this interface. The
 *          bridge only guarantees bounded, NUL-terminated byte capture; the
 *          managed ANSI by-value marshaller performs the subsequent conversion.
 */
REXFABRIC_MOD_EXPORT int VivaApHookRegister(
    uint32_t address,
    uint32_t fieldEnabled,
    uint32_t fieldBaseRegister,
    uint32_t fieldOffset,
    uint32_t keyEnabled,
    uint32_t keyBaseRegister,
    uint32_t keyOffset,
    uint32_t textEnabled,
    uint32_t textBaseRegister,
    uint32_t textOffset,
    uint64_t* id);

/**
 * @brief Unregisters a previously registered hook.
 * @param id Module-local hook identifier.
 * @return Nonzero on host unhook success, or zero when absent/inactive or rejected.
 * @note The native slot is marked inactive before host unhook, so a callback that
 *       is already in flight cannot publish a new event after this export.
 */
REXFABRIC_MOD_EXPORT int VivaApHookUnregister(uint64_t id);

/**
 * @brief Removes the oldest queued hook event.
 * @param event Borrowed writable destination for one complete 128-byte event.
 * @return 1 when an event was copied; otherwise 0.
 * @note Polling may run on a managed background thread. Event ownership transfers
 *       by value; no guest pointer survives the callback.
 */
REXFABRIC_MOD_EXPORT int VivaApHookPoll(VivaApHookEvent* event);

/**
 * @brief Returns and clears the count of events dropped from the bounded queue.
 * @return Number of events dropped since the preceding call.
 * @note Guest hooks use a try-lock and increment this counter instead of waiting
 *       for the queue consumer.
 */
REXFABRIC_MOD_EXPORT uint64_t VivaApHookTakeDropped();

} // extern "C"
