/**
 * @file ManagedHost.h
 * @brief Declares startup and shutdown operations for the embedded CLR host.
 */

#pragma once

struct RexFabricApi;
struct RexFabricMod;

namespace vivaap {

/**
 * @brief Starts the bundled CLR and invokes the managed client entry point.
 * @param api Borrowed RexFabric API table used for host logging.
 * @param mod Host-owned module handle associated with logging.
 * @param requiresPolicy Selects VivaApTutorialV3 instead of VivaApManagedEntry.
 * @return True only when the managed entry point returns its expected success token.
 * @note This function contains failures and reports them through the native logger.
 *       The managed entry and shutdown exports are zero-argument UnmanagedCallersOnly
 *       functions on the Windows x64 ABI; the entry returns int32_t and shutdown
 *       returns void. The host context remains loaded because CoreCLR cannot safely
 *       be unloaded, and function pointers remain valid for the process lifetime.
 */
bool TryStartManagedRuntime(const RexFabricApi* api, RexFabricMod* mod, bool requiresPolicy);

/**
 * @brief Invokes the managed shutdown entry point when it was resolved.
 * @note The CLR remains loaded for the process lifetime. The function is called
 *       at most once through this pointer and is resolved before managed startup.
 */
void StopManagedRuntime();

} // namespace vivaap
