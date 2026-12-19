/**
 * @file BridgeEntry.cpp
 * @brief Validates launcher configuration and coordinates bridge lifecycle.
 */

#include "pch.h"
#include "include/rexfabric/api.h"
#include "ManagedHost.h"
#include "Logger.h"
#include "GameHooks.h"
#include "SyncHooks/ItemStateHooks.h"
#include "NativePatchApplicator.h"
#include <Windows.h>
#include <cstddef>
#include <cwchar>
#include <string>

namespace
{
    constexpr wchar_t kLaunchedEnvironmentValue[] = L"1";
    constexpr wchar_t kTutorialPolicySessionVersion[] = L"3";
    constexpr long kMinimumServerPort = 1;
    constexpr long kMaximumServerPort = 65535;

    /**
     * @brief Reads one environment variable from the ReTiP process.
     * @param name Null-terminated environment-variable name.
     * @return Variable value, or an empty string when it is absent or unreadable.
     */
    std::wstring ReadEnvironment(const wchar_t* name)
    {
        DWORD required = GetEnvironmentVariableW(
            name, nullptr, 0);

        if (required <= 1) {
            return {};
        }

        std::wstring value(required, L'\0');

        DWORD written = GetEnvironmentVariableW(
            name, value.data(), required);

        if (written == 0 || written >= required) {
            return {};
        }

        value.resize(written);
        return value;
    }

    /**
     * @brief Checks the launcher fields and selected save directory required by the bridge.
     * @return True when the process has a valid Archipelago launch configuration.
     */
    bool HasValidLauncherConfiguration()
    {
        // First, require the launcher's explicit flag.
        if (ReadEnvironment(L"AP_LAUNCHED") != kLaunchedEnvironmentValue)
            return false;

        // Then check the required configuration.
        if (ReadEnvironment(L"AP_SERVER").empty() ||
            ReadEnvironment(L"AP_SLOT").empty() ||
            ReadEnvironment(L"AP_SEED").empty()) {
            return false;
        }

        // Check the server port.
        const std::wstring portText = ReadEnvironment(L"AP_PORT");

        if (portText.empty()) {
            return false;
        }

        wchar_t* end = nullptr;
        const long port = std::wcstol(portText.c_str(), &end, 10);

        if (*end != L'\0' || port < kMinimumServerPort || port > kMaximumServerPort) {
            return false;
        }

        // Verify the launcher-selected save directory exists.
        const std::wstring saveRoot = ReadEnvironment(L"REX_USER_DATA_ROOT");

        if (saveRoot.empty()) {
            return false;
        }

        const DWORD attributes = GetFileAttributesW(saveRoot.c_str());

        if (attributes == INVALID_FILE_ATTRIBUTES ||
            !(attributes & FILE_ATTRIBUTE_DIRECTORY)) {
            return false;
        }

        return true;
    }
}

/**
 * @brief RexFabric startup export that validates and initializes the bridge.
 * @param api Borrowed host API table for the module lifetime.
 * @param mod Host-owned module handle used by registered callbacks.
 * @return 1 when initialized; 0 when startup is declined or cannot complete.
 * @note C ABI export. Host table and module pointers are borrowed for the module
 *       lifetime. Logger, observational hooks, item-state filters, and patch
 *       dispatch retain those pointers. V3 policy sessions display a blocking
 *       startup error rather than silently continuing after managed startup failure.
 */
extern "C" REXFABRIC_MOD_EXPORT int RexFabricModInit(
    const RexFabricApi* api,
    RexFabricMod* mod)
{
    const bool requiresPolicy = ReadEnvironment(L"AP_LAUNCHED") == kLaunchedEnvironmentValue &&
        ReadEnvironment(L"AP_SESSION_VERSION") == kTutorialPolicySessionVersion;
    const auto startupFailed = [requiresPolicy]() {
        if (requiresPolicy) {
            MessageBoxW(nullptr,
                L"VivaAP could not initialize this managed session. Do not open or save a garden. "
                L"Close ReTiP and check the VivaAP logs and installed client version.",
                L"VivaAP - Tutorial policy unavailable", MB_OK | MB_ICONERROR | MB_SETFOREGROUND);
        }
        return 0;
    };
    if (!api || !mod ||
        api->version < REXFABRIC_API_VERSION ||
        api->size < offsetof(RexFabricApi, log) +
        sizeof(api->log) ||
        !api->log)
    {
        return startupFailed();
    }

    // Validate launch settings before pinning the DLL or registering hooks.
    if (!HasValidLauncherConfiguration())
    {
        if (requiresPolicy) {
            return startupFailed();
        }
        MessageBoxW(
            nullptr,
            L"Open the Archipelago Launcher, choose Launch TiP, "
            L"and select your Archipelago patch file.\n\n"
            L"The Archipelago mod will be disabled "
            L"for this session. The game can continue normally.",
            L"VivaAP - Launcher Required",
            MB_OK | MB_ICONWARNING | MB_SETFOREGROUND
        );

        return 0;
    }

    // Pin the bridge before registering callbacks that retain native or managed
    // code pointers.
    HMODULE pinned = nullptr;

    if (!GetModuleHandleExW(
        GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
        GET_MODULE_HANDLE_EX_FLAG_PIN,
        reinterpret_cast<LPCWSTR>(&RexFabricModInit),
        &pinned))
    {
        return startupFailed();
    }

    vivaap::InitializeLogger(api, mod);
    vivaap::InitializeHooks(api, mod);
    vivaap::InitializeItemStateHooks(api, mod);
    vivaap::InitializePatchApplicator(api, mod);

    vivaap::Log(
        REXFABRIC_LOG_INFO,
        "Native bridge initialized"
    );

    if (!vivaap::TryStartManagedRuntime(api, mod, requiresPolicy) && requiresPolicy) {
        // A mandatory policy failure must not leave partly registered callbacks
        // available after the host is told to reject the module.
        vivaap::ShutdownPatchApplicator();
        vivaap::ShutdownHooks();
        vivaap::ShutdownItemStateHooks();
        return startupFailed();
    }
    return 1;
}

/**
 * @brief RexFabric shutdown export that stops callbacks before managed services.
 * @note C ABI export. Patch admission is closed and drained first, then managed
 *       transport/policy state is stopped, followed by observational and native
 *       shop hook shutdown. The managed dispatcher remains available until native
 *       patch callbacks have drained.
 */
extern "C" REXFABRIC_MOD_EXPORT void RexFabricModShutdown()
{
    vivaap::ShutdownPatchApplicator();
    vivaap::StopManagedRuntime();
    vivaap::ShutdownHooks();
    vivaap::ShutdownItemStateHooks();
}
