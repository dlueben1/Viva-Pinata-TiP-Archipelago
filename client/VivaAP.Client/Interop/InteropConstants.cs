namespace VivaAP.Client.Interop;

/// <summary>Shared names for the native bridge ABI.</summary>
public static class InteropConstants
{
    /// <summary>
    /// Logical native module name used by all <c>DllImport</c> declarations.
    /// </summary>
    /// <remarks>
    /// <see cref="VivaAP.Client.Utils.LogUtility"/> installs the resolver that maps
    /// this name to the bridge beside the packaged managed directory.
    /// </remarks>
    public const string NativeDLL = "VivaAP.Bridge";
}
