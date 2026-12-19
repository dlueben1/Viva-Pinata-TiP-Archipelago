using System.Reflection;
using System.Runtime.InteropServices;

namespace VivaAP.Client.Utils;

/// <summary>Routes managed diagnostics to the native RexFabric logger.</summary>
/// <remarks>
/// The native DLL resolver must be installed before the first logging P/Invoke.
/// Strings are marshalled as NUL-terminated UTF-8 and are borrowed only for the
/// duration of the C callback.
/// </remarks>
internal static class LogUtility
{
    private enum NativeSeverity
    {
        Debug = 0,
        Info = 1,
        Warning = 2,
        Error = 3,
    }

    private static bool initialized;

    /// <summary>Installs the process-local resolver for all bridge P/Invokes.</summary>
    internal static void Initialize()
    {
        if (initialized)
        {
            return;
        }

        NativeLibrary.SetDllImportResolver(typeof(LogUtility).Assembly, Resolve);
        initialized = true;
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? paths)
    {
        if (name != "VivaAP.Bridge")
        {
            return IntPtr.Zero;
        }

        string managedDirectory = Path.GetDirectoryName(assembly.Location)!;
        return NativeLibrary.Load(
            Path.GetFullPath(Path.Combine(managedDirectory, "..", "plugins", "VivaAP.Bridge.dll"))
        );
    }

    /// <summary>
    /// Calls the bridge logging export.
    /// </summary>
    /// <param name="severity">Native RexFabric severity value 0 through 3.</param>
    /// <param name="message">UTF-8 text copied by the native logger during the call.</param>
    [DllImport(
        "VivaAP.Bridge",
        CallingConvention = CallingConvention.Cdecl,
        EntryPoint = "VivaApLog"
    )]
    private static extern void LogNative(
        int severity,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string message
    );

    /// <summary>Writes a debug message to the native bridge logger.</summary>
    internal static void Debug(string message) => LogNative((int)NativeSeverity.Debug, message);

    /// <summary>Writes an informational message to the native bridge logger.</summary>
    internal static void Info(string message) => LogNative((int)NativeSeverity.Info, message);

    /// <summary>Writes a warning to the native bridge logger.</summary>
    internal static void Warn(string message) => LogNative((int)NativeSeverity.Warning, message);

    /// <summary>Writes an error to the native bridge logger.</summary>
    internal static void Error(string message) => LogNative((int)NativeSeverity.Error, message);
}
