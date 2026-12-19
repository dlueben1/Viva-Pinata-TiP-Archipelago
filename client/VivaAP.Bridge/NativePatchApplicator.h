/**
 * @file NativePatchApplicator.h
 * @brief Declares lifecycle operations for the managed native-patch bridge.
 */

#pragma once

#include "include/rexfabric/api.h"

namespace vivaap {

/**
 * @brief Stores the borrowed host API and module handle for patch registration.
 * @param api RexFabric API table, valid for the module lifetime.
 * @param mod Host-owned module handle used to install hooks.
 * @note This only stores borrowed references. The managed client installs one
 *       complete patch set after both managed and native initialization complete.
 */
void InitializePatchApplicator(const RexFabricApi* api, RexFabricMod* mod);

/**
 * @brief Closes callback admission, removes hooks, and waits for active callbacks.
 * @note Run before managed shutdown so no callback can enter a stopped dispatcher.
 *       The operation is safe for the repeated shutdown call made by the managed
 *       PatchManager path, but it must not run on an active patch callback thread.
 */
void ShutdownPatchApplicator();

} // namespace vivaap
