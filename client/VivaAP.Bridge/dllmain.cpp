/**
 * @file dllmain.cpp
 * @brief Provides the Windows DLL loader entry point for the bridge.
 */

#include "pch.h"

/**
 * @brief Accepts DLL attach and detach notifications without loader-lock work.
 * @param hModule Unused module handle supplied by Windows.
 * @param ul_reason_for_call Loader notification reason.
 * @param lpReserved Unused process-attach/detach reservation flag.
 * @return TRUE for every notification handled by this entry point.
 * @note Runtime startup and shutdown are owned by the RexFabric exports. No
 *       managed hosting, native hook, or synchronization work occurs here.
 */
BOOL APIENTRY DllMain(HMODULE hModule, DWORD ul_reason_for_call, LPVOID lpReserved) {
    switch (ul_reason_for_call) {
    case DLL_PROCESS_ATTACH:
    case DLL_THREAD_ATTACH:
    case DLL_THREAD_DETACH:
    case DLL_PROCESS_DETACH:
        break;
    }

    return TRUE;
}
