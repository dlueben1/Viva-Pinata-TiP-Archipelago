/**
 * @file ItemStateHooks.h
 * @brief Declares native shop observation, qualification, and publication APIs.
 */

#pragma once

#include "../include/rexfabric/api.h"

#include <cstdint>

namespace vivaap {

/**
 * @brief Supplies the RexFabric host used by item-state callbacks.
 * @param api Borrowed API table retained for the module lifetime.
 * @param mod Host-owned module handle used to register hooks.
 */
void InitializeItemStateHooks(const RexFabricApi* api, RexFabricMod* mod);

/**
 * @brief Disables and unregisters all item-state hooks.
 * @note Call while the RexFabric API and module handle are still valid.
 */
void ShutdownItemStateHooks();

} // namespace vivaap

/**
 * @brief Native exports consumed by the managed client.
 * @note C# imports these functions using the C calling convention. Registration
 *       metadata must describe existing retail source rows and conditions.
 *       Registration and preparation are startup operations; ownership and
 *       diagnostic exports are thread-safe atomic handoffs. Guest callbacks run
 *       synchronously on their guest thread and never call managed code directly.
 *       At most 629 distinct guest tags can be registered before preparation.
 */
extern "C" {

/**
 * @brief Registers one ordinary house source row before hook preparation.
 * @param houseBlockTag Guest item tag identifying the house source row.
 * @param sourceOrdinal Ordinal of the source row supplied by the managed client.
 * @param residentSpeciesTag Existing species condition for the house row.
 * @return 1 when registered; otherwise 0.
 * @warning Registration must complete before VivaApHousePrepare. The row is not
 *          guest-validated until a qualifying hook observes it.
 */
REXFABRIC_MOD_EXPORT int32_t VivaApHouseRegister(
    uint32_t houseBlockTag,
    uint32_t sourceOrdinal,
    uint32_t residentSpeciesTag);

/**
 * @brief Registers an ordinary Lottie item with its existing level condition.
 * @param tag Guest item tag.
 * @param sourceOrdinal Source row ordinal.
 * @param itemClass Existing item class value.
 * @param levelThreshold Existing level threshold.
 * @return 1 when registered; otherwise 0.
 * @warning Metadata is accepted only for an ordinary General Store row with
 *          the existing single queue 1 level condition (mask 0x2). No guest
 *          state is changed by registration.
 */
REXFABRIC_MOD_EXPORT int32_t VivaApLottieRegister(
    uint32_t tag,
    uint32_t sourceOrdinal,
    uint32_t itemClass,
    uint32_t levelThreshold);

/**
 * @brief Registers a Paper Pets accessory with one existing level condition.
 * @param tag Guest item tag.
 * @param sourceOrdinal Source row ordinal.
 * @param itemClass Existing item class value.
 * @param levelThreshold Existing level threshold.
 * @param expectedPendingMask Existing pending queue mask supplied by the caller.
 * @return 1 when registered; otherwise 0.
 * @note This accepts mask 0x2 and validates class 4; it does not reinterpret the
 *       mask into another queue. Exact retail row identity is checked at use.
 */
REXFABRIC_MOD_EXPORT int32_t VivaApAccessoryRegister(
    uint32_t tag,
    uint32_t sourceOrdinal,
    uint32_t itemClass,
    uint32_t levelThreshold,
    uint32_t expectedPendingMask);

/**
 * @brief Registers a seed while retaining its existing native conditions.
 * @param tag Guest item tag.
 * @param sourceOrdinal Source row ordinal.
 * @param itemClass Existing item class value.
 * @param levelThreshold Existing level condition.
 * @param acquisitionTriggerTag Existing acquisition trigger tag.
 * @param expectedPendingMask Existing pending queue mask; default seeds use zero.
 * @return 1 when registered; otherwise 0.
 * @note The accepted shared seed row uses queues 2 and 3 (mask 0x6); the two
 *       built-in seed registrations use mask 0. No native condition or guest
 *       row is changed during registration.
 */
REXFABRIC_MOD_EXPORT int32_t VivaApSeedRegister(
    uint32_t tag,
    uint32_t sourceOrdinal,
    uint32_t itemClass,
    uint32_t levelThreshold,
    uint32_t acquisitionTriggerTag,
    uint32_t expectedPendingMask);

/**
 * @brief Installs the validated native hooks after all entries are registered.
 * @return 1 when prepared or already active; otherwise 0.
 * @warning A failed preparation can leave immutable registrations in process
 *          memory; callers must treat it as terminal rather than replaying
 *          registration. Hook installation itself is rolled back.
 */
REXFABRIC_MOD_EXPORT int32_t VivaApHousePrepare();

/**
 * @brief Enables or disables publication during a matching shop refresh.
 * @param enabled Must be 0 or 1.
 * @return 1 when the value was accepted; otherwise 0.
 * @note This export changes only an atomic host policy flag. Changing it to 0
 *       does not undo any guest publication that already occurred.
 */
REXFABRIC_MOD_EXPORT int32_t VivaApHouseEnableEarlyGrants(int32_t enabled);

/**
 * @brief Publishes the managed client's ownership state for a registered tag.
 * @param tag Guest item tag.
 * @param owned Must be 0 or 1.
 * @return 1 when the entry was found and updated; otherwise 0.
 * @note The ownership write is host-atomic and side-effect-free to guest memory.
 *       Native callbacks may later consume the value to alter guest shop state.
 */
REXFABRIC_MOD_EXPORT int32_t VivaApItemSetOwned(uint32_t tag, int32_t owned);

/**
 * @brief Compatibility alias for setting a registered house's ownership state.
 * @param houseBlockTag Guest item tag for the registered house.
 * @param owned Must be 0 or 1.
 * @return Same result as VivaApItemSetOwned.
 */
REXFABRIC_MOD_EXPORT int32_t VivaApHouseSetOwned(uint32_t houseBlockTag, int32_t owned);

/**
 * @brief Returns and clears accumulated item-state diagnostic flags.
 * @return Diagnostic bitmask accumulated since the preceding call.
 * @note The operation is atomic; the bit meanings are defined by the local
 *       Diagnostic enum in the implementation.
 */
REXFABRIC_MOD_EXPORT uint32_t VivaApHouseTakeDiagnostics();

} // extern "C"
