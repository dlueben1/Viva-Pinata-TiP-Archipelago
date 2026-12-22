using System.Runtime.InteropServices;
using VivaAP.Client.Hooks;
using VivaAP.Client.Interop;
using VivaAP.Client.Utils;
using VivaAP.Client.Patches;
using VivaAP.Client.Patches.MainMenu;
using VivaAP.Client.Patches.SeedBag;
using VivaAP.Client.Patches.Seedos;
using VivaAP.Client.Patches.Notifications;
using VivaAP.Client.Patches.Trapping;
using VivaAP.Client.Patches.Pester;
using VivaAP.Client.Patches.StartingPinata;
using VivaAP.Client.Patches.Tutorial;
using VivaAP.Client.Patches.HardSoil;

namespace VivaAP.Client;

/// <summary>Managed runtime entry, service coordination, and shutdown contract.</summary>
/// <remarks>
/// The native bridge resolves the three <see cref="UnmanagedCallersOnlyAttribute"/>
/// entry points by name and expects them to remain process-lifetime static. Managed
/// initialization owns patch registration, observers, and transport services; the
/// native bridge owns RexFabric API lifetime and closes native callback admission.
/// </remarks>
public static class Mod
{
    /// <summary>32-bit success token expected by the native host loader.</summary>
    public const int SuccessToken = 0x56495631;

    private static readonly object _lock = new();
    private static GameHooks? hooks;
    private static MemoryObserver[] observers = [];
    private static GardenerLevelObserver? gardenerLevels;
    private static bool initialized;
    internal static StarterConfiguration Starter { get; private set; } = StarterConfiguration.Native;
    internal static TutorialPolicy Tutorial { get; private set; } = TutorialPolicy.Legacy;
    internal static int? ExpectedPlayer { get; private set; }
    private static TutorialProfile? profile;
    public static string GameName => "Viva Pinata: Trouble in Paradise";

    /// <summary>
    /// Runs the Archipelago Connection task async, so we don't block the incredibly important managed entrypoint
    /// </summary>
    private static Task? apConnectTask;

    #region Managed Entry/Exit Points

    /// <summary>Native-host entry point for the legacy-compatible managed session.</summary>
    /// <returns><see cref="SuccessToken"/> on success; otherwise zero.</returns>
    /// <remarks>
    /// The method is zero-argument, C ABI callable, and invoked synchronously by the
    /// native bridge after CoreCLR and the RexFabric integration objects are ready.
    /// </remarks>
    [UnmanagedCallersOnly]
    public static int VivaApManagedEntry() => Initialize(false);

    /// <summary>Native-host entry point for a launcher session requiring tutorial policy V3.</summary>
    /// <returns><see cref="SuccessToken"/> on success; otherwise zero.</returns>
    [UnmanagedCallersOnly]
    public static int VivaApTutorialV3() => Initialize(true);

    private static int Initialize(bool requiresPolicy)
    {
        lock (_lock)
        {
            if (initialized)
            {
                return SuccessToken;
            }

            // Initialize Observers
            gardenerLevels = new GardenerLevelObserver();
            observers = new MemoryObserver[] { gardenerLevels, new AwardObserver() };

            try
            {
                // Start the Logger
                LogUtility.Initialize();
                LogUtility.Info("Managed client initialized");

                // Quick Validation test
                if (
                    string.IsNullOrWhiteSpace(ArchipelagoClient.Host)
                    || string.IsNullOrWhiteSpace(ArchipelagoClient.Slot)
                    || string.IsNullOrWhiteSpace(ArchipelagoClient.Seed)
                    || !ArchipelagoClient.Port.HasValue
                    || ArchipelagoClient.Port.Value is < 1 or > 65535
                )
                {
                    LogUtility.Error("Invalid Archipelago launch configuration.");
                    return 0;
                }

                string? playerText = Environment.GetEnvironmentVariable("AP_PLAYER");
                int? expectedPlayer = string.IsNullOrWhiteSpace(playerText) ? null : int.Parse(playerText);
                var localConfiguration = PesterLaunch.Read(
                    PesterLaunch.Endpoint(ArchipelagoClient.Host, ArchipelagoClient.Port.Value),
                    ArchipelagoClient.Seed, ArchipelagoClient.Slot, expectedPlayer,
                    Environment.GetEnvironmentVariable("AP_WORLD_CONFIG"), out var starter, out var tutorial);
                string? userDataRoot = Environment.GetEnvironmentVariable("REX_USER_DATA_ROOT");
                profile = TutorialProfile.Open(userDataRoot, localConfiguration, tutorial, requiresPolicy);
                Tutorial = tutorial;
                ExpectedPlayer = expectedPlayer;
                var managed = profile == null ? null : new TutorialSession(profile, tutorial.Enabled!.Value);
                LogUtility.Info($"[Tutorial] Experimental policy={tutorial.Enabled?.ToString() ?? "legacy"}, " +
                    $"player={expectedPlayer}, bound={profile != null}, cursor unclaimed={profile?.CanInitialize}.");
                PesterPolicy.Current.Initialize(localConfiguration, string.IsNullOrWhiteSpace(userDataRoot)
                    ? null : new PesterEntitlementStore(userDataRoot));
                Starter = starter;
                var starterPatches = PatchStarter.Create(Starter, managed);
                var tutorialPatches = PatchTutorial.Create(managed);
                foreach (var patch in starterPatches.Concat(tutorialPatches))
                {
                    if (NativePatchInterop.IsHookable(patch.Address) != 0) continue;
                    if (managed != null)
                        throw new InvalidOperationException($"Required managed garden hook {patch.Address:X8} unavailable.");
                    StarterConfiguration.Warn($"Guest {patch.Address:X8} unavailable. Using native starters instead of {Starter.Species}.");
                    starterPatches = [];
                    break;
                }
                if (managed != null)
                {
                    LogUtility.Info("[Tutorial] Garden entry preflight passed. Preparing offline shop ownership.");

                    // Native item filters must be complete before shop callbacks can observe ownership.
                    NativeStateSynchronizer.Start();
                }

                // Experimental only: in Debug builds, new gardens convert
                // starting grass to hard soil at native initialization.
                // Never part of production AP behaviour and absent from
                // Release builds.
                PatchManager.Start(
                    [.. PatchesSeedos.Create(), new PatchSeedBagAdmission(), new PatchSeedBagMembership(),
                        new PatchSeedBagEligibility(),
                        new PatchMainMenuSetup(), new PatchMainMenuSelection(), new PatchMainMenuPresentation(),
                        new PatchCoinRewards(), .. NotificationNative.Create(), .. UniversalBait.Create(),
                        .. PesterNative.Create(), .. starterPatches, .. tutorialPatches,
#if DEBUG
                        new PatchHardSoilConstructionScope(), new PatchHardSoilNewGarden(), .. PatchHardSoilC245Tint.Create(),
#endif
                    ],
                    [.. PatchesSeedos.Dependencies, .. PatchSeedBagEligibility.Dependencies,
                        .. MainMenuAvailability.Dependencies, PatchCoinRewards.Credit, .. UniversalBait.Dependencies,
                        .. PesterNative.Dependencies, .. PatchTutorial.Dependencies(managed),
#if DEBUG
                        .. PatchHardSoilNewGarden.Dependencies,
#endif
                    ]
                );
#if DEBUG
                PatchHardSoilC245Tint.LogRegistration();
#endif
                // Emitted only after the native API successfully registers the complete patch set.
                LogUtility.Info($"[Tutorial] Registered [{string.Join(", ", tutorialPatches.Select(p => p.Address.ToString("X8")))}].");
                LogUtility.Info("[Pester] Registered admission and native cleanup patches with local offline policy.");
                LogUtility.Info($"[StartingPinata] Local starting_pinata={Starter.Species}, tag={Starter.Tag?.ToString() ?? "n/a"}, " +
                    $"registered=[{string.Join(", ", starterPatches.Select(p => p.Address.ToString("X8")))}].");
                NativeNotifications.Start();

                // Queue-based observers are registered only after managed gameplay patches.
                hooks = new GameHooks();

                try
                {
                    foreach (var observer in observers)
                    {
                        observer.Register(hooks);
                    }
                }
                catch (Exception ex)
                {
                    LogUtility.Warn($"Observer registration failed: {ex.Message}");
                }

                LogUtility.Info(
                    $"Launcher detected: {Environment.GetEnvironmentVariable("AP_LAUNCHED")}"
                );
                LogUtility.Info(
                    $"Archipelago server: {Environment.GetEnvironmentVariable("AP_SERVER")}"
                );
                LogUtility.Info(
                    $"Archipelago slot: {Environment.GetEnvironmentVariable("AP_SLOT")}"
                );
                LogUtility.Info(
                    $"Save root: {Environment.GetEnvironmentVariable("REX_USER_DATA_ROOT")}"
                );

                // Launch the Archipelago Connection as a background task, so we don't block the managed entrypoint
                profile?.SignalReady(Environment.GetEnvironmentVariable("AP_LAUNCH_ID"));
                ArchipelagoClient.LoggedIn += gardenerLevels.OnConnected;
                apConnectTask = Task.Run(async () =>
                {
                    await ArchipelagoClient.ConnectAsync(
                        ArchipelagoClient.Host,
                        ArchipelagoClient.Port.Value,
                        ArchipelagoClient.Slot,
                        string.IsNullOrWhiteSpace(ArchipelagoClient.Password)
                            ? null
                            : ArchipelagoClient.Password
                    );
                });

                // Mark the managed runtime as initialized so we don't try to start it again
                initialized = true;
                return SuccessToken;
            }
            catch (Exception ex)
            {
                if (gardenerLevels != null)
                    ArchipelagoClient.LoggedIn -= gardenerLevels.OnConnected;
                ArchipelagoClient.Disconnect();
                PesterPolicy.Current.Dispose();
                PatchManager.Stop();
                profile?.Dispose();
                hooks?.Dispose();
                hooks = null;
                LogUtility.Error($"Managed startup failed: {ex.Message}");
                return 0;
            }
        }
    }

    /// <summary>
    /// Native-host shutdown entry point that releases managed services and callbacks.
    /// </summary>
    /// <remarks>
    /// The native bridge closes managed patch admission before calling this method.
    /// This method then disconnects transport services, disposes local policy state,
    /// stops patch dispatch, and unregisters queue-based observers. CoreCLR itself
    /// remains loaded for the process lifetime.
    /// </remarks>
    [UnmanagedCallersOnly]
    public static void VivaApManagedShutdown()
    {
        lock (_lock)
        {
            try
            {
                ArchipelagoClient.Disconnect();
                PesterPolicy.Current.Dispose();
                if (gardenerLevels != null)
                    ArchipelagoClient.LoggedIn -= gardenerLevels.OnConnected;
                PatchManager.Stop();
                profile?.Dispose();
                hooks?.Dispose();
            }
            catch (Exception ex)
            {
                LogUtility.Error($"Managed shutdown failed: {ex.Message}");
            }

            hooks = null;
        }
    }

    #endregion
}
