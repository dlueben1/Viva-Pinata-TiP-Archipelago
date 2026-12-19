/**
 * @file Logger.cpp
 * @brief Routes native bridge and managed-client log messages.
 */

#include "pch.h"
#include "Logger.h"

#include <Windows.h>

namespace {

const RexFabricApi* g_api = nullptr;
RexFabricMod* g_mod = nullptr;

/**
 * @brief Sends one prefixed message to RexFabric and the debugger.
 * @param level RexFabric severity used when the host logger is available.
 * @param prefix Source label prepended to the message.
 * @param message Message text; null is treated as an empty string.
 */
void Write(RexFabricLogLevel level, const char* prefix, const char* message) {
    std::string line(prefix);

    if (message) {
        line += message;
    }

    if (g_api && g_api->log && g_mod) {
        g_api->log(g_mod, level, line.c_str());
    }

    OutputDebugStringA(line.c_str());
    OutputDebugStringA("\n");
}

} // namespace

namespace vivaap {

void InitializeLogger(const RexFabricApi* api, RexFabricMod* mod) {
    g_api = api;
    g_mod = mod;
}

void Log(RexFabricLogLevel level, const std::string& message) {
    Write(level, "[Bridge] ", message.c_str());
}

} // namespace vivaap

extern "C" REXFABRIC_MOD_EXPORT void VivaApLog(int severity, const char* message) {
    try {
        // Keep all unrecognized managed values visible as failures.
        if (severity < REXFABRIC_LOG_DEBUG || severity > REXFABRIC_LOG_ERROR) {
            severity = REXFABRIC_LOG_ERROR;
        }

        Write(static_cast<RexFabricLogLevel>(severity), "[Client] ", message);
    } catch (...) {
        // Logging is a diagnostic boundary; it must not throw into managed code.
        OutputDebugStringA("[Bridge] Managed log failed\n");
    }
}
