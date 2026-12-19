/**
 * @file Logger.h
 * @brief Declares native and managed entry points for bridge logging.
 */

#pragma once

#include "include/rexfabric/api.h"

#include <string>

namespace vivaap {

/**
 * @brief Connects bridge logging to the current RexFabric host.
 * @param api Host API table; retained as a borrowed pointer for the module lifetime.
 * @param mod Host-owned module handle used for log calls.
 * @note Call during module initialization before logging through RexFabric.
 */
void InitializeLogger(const RexFabricApi* api, RexFabricMod* mod);

/**
 * @brief Writes a bridge message to RexFabric and the debugger output stream.
 * @param level RexFabric log severity.
 * @param message Message text, copied into the host log line during the call.
 */
void Log(RexFabricLogLevel level, const std::string& message);

} // namespace vivaap

/**
 * @brief Native logging export called by the managed client.
 * @param severity RexFabric severity value: 0 debug, 1 info, 2 warning, 3 error.
 * @param message Borrowed NUL-terminated UTF-8 text supplied by managed marshalling.
 * @note C ABI export. The bridge copies text while composing the log line and
 *       retains no pointer. Invalid severity values are mapped to error severity.
 */
extern "C" REXFABRIC_MOD_EXPORT void VivaApLog(int severity, const char* message);
