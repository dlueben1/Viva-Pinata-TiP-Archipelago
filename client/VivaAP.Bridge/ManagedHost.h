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
 * @param requiresPolicy Whether startup must resolve the tutorial-policy entry point.
 * @return True only when the managed entry point returns its expected success token.
 * @note This function contains failures and reports them through the native logger.
 *       The host context remains loaded because CoreCLR cannot safely be unloaded.
 */
bool TryStartManagedRuntime(const RexFabricApi* api, RexFabricMod* mod, bool requiresPolicy);

/**
 * @brief Invokes the managed shutdown entry point when it was resolved.
 * @note The CLR remains loaded for the process lifetime.
 */
void StopManagedRuntime();

} // namespace vivaap
