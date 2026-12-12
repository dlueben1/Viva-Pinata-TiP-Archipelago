// Phase 2 sign-of-life: initialize the .NET 10 runtime from the native
// bridge and execute one managed method in VivaAP.Client.dll.
//
// Only Microsoft's supported native hosting APIs are used:
//   nethost.dll      -> get_hostfxr_path   (official runtime discovery)
//   hostfxr.dll      -> hostfxr_initialize_for_runtime_config
//                       hostfxr_get_runtime_delegate
//   coreclr delegate -> load_assembly_and_get_function_pointer
//                       (UNMANAGEDCALLERSONLY_METHOD)
//
// Design notes:
// - Every path is derived from the location of the loaded VivaAP.Bridge.dll
//   (mods\VivaAP\plugins\..), never from the process working directory.
//   Everything is wide-char so paths with spaces are safe.
// - nethost is not link-time dependent: a deployed copy of nethost.dll next
//   to the managed assemblies is loaded by absolute path. The runtime is the
//   private, framework-dependent copy in <modRoot>\managed\dotnet; it is
//   passed as dotnet_root to both get_hostfxr_path and hostfxr, and there is
//   deliberately no fallback to a global .NET install.
// - The host context is intentionally never closed: once hostpolicy/CoreCLR
//   is loaded there is no supported way to unload it, and closing the
//   context while managed code could still run is unsafe. Leaking the one
//   handle is the conservative choice.
// - Every failure path logs an actionable line and returns false. Nothing
//   here may crash ReTiP or undo the Phase 1 native sign-of-life.

#include "pch.h"
#include "ManagedHost.h"
#include "Logger.h"
#include "include/rexfabric/api.h"

// GetProcAddress is used for nethost; keep the header from dllimporting it.
#ifndef NETHOST_USE_AS_STATIC
#define NETHOST_USE_AS_STATIC
#endif
#include "include/nethost/nethost.h"
#include "include/nethost/hostfxr.h"
#include "include/nethost/coreclr_delegates.h"

#include <Windows.h>

#include <cstdarg>
#include <cstdint>
#include <cstdio>
#include <filesystem>
#include <string>

namespace vivaap
{
namespace
{
    namespace fs = std::filesystem;

    // Must match C#'s SuccessToken ("VIV1").
    constexpr int32_t kManagedSuccessToken = 0x56495631;

    constexpr char_t kManagedTypeName[] =
        L"VivaAP.Client.Mod, VivaAP.Client";
    constexpr char_t kManagedMethodName[] = L"VivaApManagedEntry";

    using get_hostfxr_path_fn =
        int(NETHOST_CALLTYPE*)(char_t*, size_t*, const get_hostfxr_parameters*);

    // The managed entry point is [UnmanagedCallersOnly] with a zero-argument,
    // int-returning signature. x64 Windows has a single calling convention.
    using managed_entry_fn = int32_t(*)();

    using managed_shutdown_fn = void(*)();
    managed_shutdown_fn g_shutdown = nullptr;

    void Log(const RexFabricApi*, RexFabricMod*, RexFabricLogLevel level, const std::string& line)
    {
        vivaap::Log(level, line);
    }

    std::string WideToUtf8(const std::wstring& text)
    {
        if (text.empty())
        {
            return {};
        }

        const int size = WideCharToMultiByte(
            CP_UTF8, 0, text.data(), static_cast<int>(text.size()),
            nullptr, 0, nullptr, nullptr);
        if (size <= 0)
        {
            return {"<unprintable>"};
        }

        std::string out(static_cast<size_t>(size), '\0');
        WideCharToMultiByte(
            CP_UTF8, 0, text.data(), static_cast<int>(text.size()),
            out.data(), size, nullptr, nullptr);
        return out;
    }

    std::string Format(const char* format, ...)
    {
        char buffer[1024];
        va_list args;
        va_start(args, format);
        const int written =
            _vsnprintf_s(buffer, sizeof(buffer),
                _TRUNCATE, format, args);
        va_end(args);
        return written < 0 ? std::string("<log truncated>") : std::string(buffer);
    }

    bool FileExists(const fs::path& path)
    {
        std::error_code ec;
        return fs::is_regular_file(path, ec);
    }

    bool PathIsUnder(const fs::path& path, const fs::path& root)
    {
        std::error_code ec;
        const auto canonicalPath = fs::weakly_canonical(path, ec);
        if (ec) { return false; }
        const auto canonicalRoot = fs::weakly_canonical(root, ec);
        if (ec) { return false; }
        const auto rel = canonicalPath.lexically_relative(canonicalRoot);
        return !rel.empty() && *rel.begin() != L"..";
    }

    // Directory containing the loaded VivaAP.Bridge.dll.
    fs::path GetBridgeModuleDirectory()
    {
        HMODULE self = nullptr;
        if (!GetModuleHandleExW(
                GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
                    GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                reinterpret_cast<LPCWSTR>(&GetBridgeModuleDirectory),
                &self))
        {
            SetLastError(ERROR_FUNCTION_FAILED);
            return {};
        }

        std::wstring buffer(32768, L'\0');
        const DWORD length = GetModuleFileNameW(self, buffer.data(),
                                                static_cast<DWORD>(buffer.size()));
        if (length == 0 || length >= buffer.size())
        {
            return {};
        }

        buffer.resize(length);
        return fs::path(buffer).parent_path();
    }
}

bool TryStartManagedRuntime(const RexFabricApi* api, RexFabricMod* mod, bool requiresPolicy)
{
    try
    {
        Log(api, mod, REXFABRIC_LOG_INFO, "VivaAP: Initializing .NET runtime");

        /// All hosting files live in <modRoot>\managed, beside the
        /// RexFabric-scanned plugins\ folder.
        const auto pluginDirectory = GetBridgeModuleDirectory();
        const DWORD gleResolve = GetLastError();
        if (pluginDirectory.empty())
        {
            Log(api, mod, REXFABRIC_LOG_ERROR,
                Format("VivaAP: .NET hosting aborted: could not resolve the path "
                       "of VivaAP.Bridge.dll (gle=%lu)",
                       static_cast<unsigned long>(gleResolve)));
            return false;
        }

        const auto modRoot = pluginDirectory.parent_path();
        const auto managedDirectory = modRoot / L"managed";
        const auto nethostPath = managedDirectory / L"nethost.dll";
        const auto runtimeConfigPath = managedDirectory / L"VivaAP.Client.runtimeconfig.json";
        const auto assemblyPath = managedDirectory / L"VivaAP.Client.dll";
        const auto dotnetRoot = managedDirectory / L"dotnet";
        const auto dotnetRootString = dotnetRoot.native();

        std::error_code dotnetEc;
        if (!fs::is_directory(dotnetRoot / L"host" / L"fxr", dotnetEc) ||
            !fs::is_directory(dotnetRoot / L"shared" / L"Microsoft.NETCore.App", dotnetEc))
        {
            Log(api, mod, REXFABRIC_LOG_ERROR,
                "VivaAP: bundled .NET runtime missing or incomplete at " +
                WideToUtf8(dotnetRootString) +
                " (reinstall the mod; no global .NET fallback is used)");
            return false;
        }

        if (!FileExists(runtimeConfigPath))
        {
            Log(api, mod, REXFABRIC_LOG_ERROR,
                "VivaAP: missing " + WideToUtf8(runtimeConfigPath.native()) +
                " (build/deploy VivaAP.Client first)");
            return false;
        }
        if (!FileExists(assemblyPath))
        {
            Log(api, mod, REXFABRIC_LOG_ERROR,
                "VivaAP: missing " + WideToUtf8(assemblyPath.native()) +
                " (build/deploy VivaAP.Client first)");
            return false;
        }
        if (!FileExists(nethostPath))
        {
            Log(api, mod, REXFABRIC_LOG_ERROR,
                "VivaAP: missing " + WideToUtf8(nethostPath.native()) +
                " (deploy an nethost.dll copy from the .NET host pack first)");
            return false;
        }

        // Stage 1: nethost's official get_hostfxr_path discovery.
        HMODULE nethost = LoadLibraryExW(
            nethostPath.c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
        if (!nethost)
        {
            Log(api, mod, REXFABRIC_LOG_ERROR,
                Format("VivaAP: failed to load %s (gle=%lu)",
                       WideToUtf8(nethostPath.native()).c_str(),
                       static_cast<unsigned long>(GetLastError())));
            return false;
        }

        const auto getHostfxrPath = reinterpret_cast<get_hostfxr_path_fn>(
            GetProcAddress(nethost, "get_hostfxr_path"));
        if (!getHostfxrPath)
        {
            Log(api, mod, REXFABRIC_LOG_ERROR,
                Format("VivaAP: %s has no get_hostfxr_path export (gle=%lu)",
                       WideToUtf8(nethostPath.native()).c_str(),
                       static_cast<unsigned long>(GetLastError())));
            return false;
        }

        std::wstring hostfxrPath(4096, L'\0');
        size_t hostfxrPathSize = hostfxrPath.size();
        get_hostfxr_parameters fxrParameters{};
        fxrParameters.size = sizeof(get_hostfxr_parameters);
        fxrParameters.dotnet_root = dotnetRootString.c_str();
        const int probeResult = getHostfxrPath(
            hostfxrPath.data(), &hostfxrPathSize, &fxrParameters);
        if (probeResult != 0)
        {
            Log(api, mod, REXFABRIC_LOG_ERROR,
                Format("VivaAP: hostfxr not found in bundled runtime %s "
                       "(hr=0x%08X)",
                       WideToUtf8(dotnetRootString).c_str(),
                       static_cast<unsigned>(static_cast<uint32_t>(probeResult))));
            return false;
        }
        hostfxrPath.resize(hostfxrPathSize > 0 ? hostfxrPathSize - 1 : 0);

        if (!PathIsUnder(fs::path(hostfxrPath), dotnetRoot))
        {
            Log(api, mod, REXFABRIC_LOG_ERROR,
                "VivaAP: refusing hostfxr outside the bundled runtime: " +
                WideToUtf8(hostfxrPath));
            return false;
        }

        Log(api, mod, REXFABRIC_LOG_INFO,
            "VivaAP: hostfxr located at " + WideToUtf8(hostfxrPath));

        // Stage 2: load hostfxr and initialize the hosting components from
        // the managed app's runtimeconfig.json.
        HMODULE hostfxr = LoadLibraryExW(
            hostfxrPath.c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
        if (!hostfxr)
        {
            Log(api, mod, REXFABRIC_LOG_ERROR,
                Format("VivaAP: failed to load %s (gle=%lu)",
                       WideToUtf8(hostfxrPath).c_str(),
                       static_cast<unsigned long>(GetLastError())));
            return false;
        }

        const auto initializeForRuntimeConfig =
            reinterpret_cast<hostfxr_initialize_for_runtime_config_fn>(
                GetProcAddress(hostfxr, "hostfxr_initialize_for_runtime_config"));
        const auto getRuntimeDelegate =
            reinterpret_cast<hostfxr_get_runtime_delegate_fn>(
                GetProcAddress(hostfxr, "hostfxr_get_runtime_delegate"));
        if (!initializeForRuntimeConfig || !getRuntimeDelegate)
        {
            Log(api, mod, REXFABRIC_LOG_ERROR,
                Format("VivaAP: %s is missing hostfxr exports (gle=%lu)",
                       WideToUtf8(hostfxrPath).c_str(),
                       static_cast<unsigned long>(GetLastError())));
            return false;
        }

        hostfxr_handle hostContext = nullptr;
        hostfxr_initialize_parameters initParameters{};
        initParameters.size = sizeof(hostfxr_initialize_parameters);
        initParameters.host_path = nethostPath.c_str();
        initParameters.dotnet_root = dotnetRootString.c_str();
        int32_t hr = initializeForRuntimeConfig(
            runtimeConfigPath.c_str(), &initParameters, &hostContext);
        /// 0x0 Success, 0x1 Success_HostAlreadyInitialized,
        /// 0x2 Success_DifferentRuntimeProperties are all usable.
        if (hr < 0 || !hostContext)
        {
            Log(api, mod, REXFABRIC_LOG_ERROR,
                Format("VivaAP: hostfxr could not initialize %s (hr=0x%08X)",
                       WideToUtf8(runtimeConfigPath.native()).c_str(),
                       static_cast<unsigned>(static_cast<uint32_t>(hr))));
            if (hostContext)
            {
                if (const auto closeFn = reinterpret_cast<hostfxr_close_fn>(
                        GetProcAddress(hostfxr, "hostfxr_close")))
                {
                    closeFn(hostContext);
                }
            }
            return false;
        }

        Log(api, mod, REXFABRIC_LOG_INFO, "VivaAP: hostfxr initialized");

        /// Stage 3: obtain load_assembly_and_get_function_pointer (this is
        /// the call that actually brings CoreCLR online), then resolve the
        /// managed entry point.
        void* loaderDelegate = nullptr;
        hr = getRuntimeDelegate(
            hostContext, hdt_load_assembly_and_get_function_pointer,
            &loaderDelegate);
        if (hr != 0 || !loaderDelegate)
        {
            Log(api, mod, REXFABRIC_LOG_ERROR,
                Format("VivaAP: hostfxr_get_runtime_delegate("
                       "load_assembly_and_get_function_pointer) failed "
                       "(hr=0x%08X)",
                       static_cast<unsigned>(static_cast<uint32_t>(hr))));
            // The runtime may already be loaded and impossible to unload;
            // leave the host context open.
            return false;
        }

        const auto loadAssemblyAndGetFunctionPointer =
            reinterpret_cast<load_assembly_and_get_function_pointer_fn>(
                loaderDelegate);

        // CoreCLR is loaded now; confirm it and the framework came from the bundle.
        {
            const auto getProperty =
                reinterpret_cast<hostfxr_get_runtime_property_value_fn>(
                    GetProcAddress(hostfxr, "hostfxr_get_runtime_property_value"));
            const char_t* fxDeps = nullptr;
            if (getProperty &&
                getProperty(hostContext, L"FX_DEPS_FILE", &fxDeps) == 0 && fxDeps)
            {
                const fs::path depsPath(fxDeps);
                Log(api, mod, REXFABRIC_LOG_INFO,
                    "VivaAP: runtime version " +
                    WideToUtf8(depsPath.parent_path().filename().native()) +
                    " (framework " + WideToUtf8(depsPath.native()) + ")");
            }

            std::wstring coreClrPath(32768, L'\0');
            const HMODULE coreClr = GetModuleHandleW(L"coreclr.dll");
            const DWORD length = coreClr
                ? GetModuleFileNameW(coreClr, coreClrPath.data(),
                                     static_cast<DWORD>(coreClrPath.size()))
                : 0;
            coreClrPath.resize(length < coreClrPath.size() ? length : 0);
            Log(api, mod, REXFABRIC_LOG_INFO,
                "VivaAP: coreclr loaded from " +
                (coreClrPath.empty() ? std::string("<unknown>") : WideToUtf8(coreClrPath)));
            if (coreClrPath.empty() || !PathIsUnder(fs::path(coreClrPath), dotnetRoot))
            {
                Log(api, mod, REXFABRIC_LOG_ERROR,
                    "VivaAP: CoreCLR was not loaded from the bundled runtime; aborting");
                return false;
            }
        }

        void* entryPointer = nullptr;
        hr = loadAssemblyAndGetFunctionPointer(
            assemblyPath.c_str(), kManagedTypeName, requiresPolicy ? L"VivaApTutorialV3" : kManagedMethodName,
            UNMANAGEDCALLERSONLY_METHOD, nullptr, &entryPointer);
        if (hr != 0 || !entryPointer)
        {
            Log(api, mod, REXFABRIC_LOG_ERROR,
                Format("VivaAP: could not resolve %s.%s in %s (hr=0x%08X)",
                       "VivaAP.Client.Mod", requiresPolicy ? "VivaApTutorialV3" : "VivaApManagedEntry",
                       WideToUtf8(assemblyPath.native()).c_str(),
                       static_cast<unsigned>(static_cast<uint32_t>(hr))));
            return false;
        }

        /// Stage 4: invoke the managed sign-of-life method. The host context
        /// is deliberately left open (see file header): unloading the CLR is
        /// unsupported and unsafe while managed code may still run.
        void* shutdownPointer = nullptr;
        hr = loadAssemblyAndGetFunctionPointer(
            assemblyPath.c_str(), kManagedTypeName, L"VivaApManagedShutdown",
            UNMANAGEDCALLERSONLY_METHOD, nullptr, &shutdownPointer);
        if (hr != 0 || !shutdownPointer)
        {
            Log(api, mod, REXFABRIC_LOG_ERROR, "Could not resolve managed shutdown entry point");
            return false;
        }
        g_shutdown = reinterpret_cast<managed_shutdown_fn>(shutdownPointer);
        const auto managedEntry =
            reinterpret_cast<managed_entry_fn>(entryPointer);
        const int32_t result = managedEntry();

        if (result == kManagedSuccessToken)
        {
            Log(api, mod, REXFABRIC_LOG_INFO,
                "VivaAP: managed entry returned successfully");
            return true;
        }

        Log(api, mod, REXFABRIC_LOG_WARN,
            Format("VivaAP: managed entry returned unexpected result 0x%08X "
                   "(expected 0x%08X)",
                   static_cast<unsigned>(static_cast<uint32_t>(result)),
                   static_cast<unsigned>(static_cast<uint32_t>(kManagedSuccessToken))));
        return false;
    }
    catch (...)
    {
        Log(api, mod, REXFABRIC_LOG_ERROR,
            "VivaAP: .NET hosting aborted by an unexpected native exception");
        return false;
    }
}

void StopManagedRuntime()
{
    if (g_shutdown) { g_shutdown(); g_shutdown = nullptr; }
}
}
