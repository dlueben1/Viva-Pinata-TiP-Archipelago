using System;
using System.Runtime.InteropServices;
using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.Helpers;
using Archipelago.MultiClient.Net.Models;
using VivaAP.Client.Utils;

namespace VivaAP.Client.Interop
{
    /// <summary>
    /// Publishes verified Archipelago ownership state to native shop hooks that
    /// execute entirely inside the C++ bridge.
    /// </summary>
    /// <remarks>
    /// Managed code owns item classification, AP receipt processing, and the
    /// session subscription. Native code owns retail row validation, guest hook
    /// execution, and any later guest-side publication. Registration is
    /// process-lifetime and must complete before preparation activates hooks.
    /// </remarks>
    public static class NativeStateSynchronizer
    {
        #region Native Constants

        /// <summary>Diagnostic flags accumulated by native item-state callbacks.</summary>
        [Flags]
        private enum ItemStateDiagnostic : uint
        {
            SoldOutApplied = 1 << 0,
            PlacementDenied = 1 << 1,
            GrantConfirmed = 1 << 2,
            GrantDeferred = 1 << 3,
            ReelUnqualified = 1 << 4,
            PlacementUnqualified = 1 << 5,
            GrantAttemptFailed = 1 << 6,
        }

        #endregion

        private static readonly object ReceiptGate = new();
        private static ArchipelagoSession? attachedSession;
        private static int processedItems;
        private static bool started;
        private static bool attempted;

        #region Native Imports

        /// <summary>Registers one retail house source row.</summary>
        /// <param name="houseBlockTag">Guest item tag for the house.</param>
        /// <param name="sourceOrdinal">Verified source-row ordinal.</param>
        /// <param name="residentSpeciesTag">Existing native resident-species condition.</param>
        /// <returns>1 when registered; otherwise 0.</returns>
        [DllImport(
            InteropConstants.NativeDLL,
            CallingConvention = CallingConvention.Cdecl,
            EntryPoint = "VivaApHouseRegister"
        )]
        private static extern int RegisterNative(
            uint houseBlockTag,
            uint sourceOrdinal,
            uint residentSpeciesTag
        );

        /// <summary>Registers one ordinary Lottie item and its existing level condition.</summary>
        /// <returns>1 when registered; otherwise 0.</returns>
        [DllImport(
            InteropConstants.NativeDLL,
            CallingConvention = CallingConvention.Cdecl,
            EntryPoint = "VivaApLottieRegister"
        )]
        private static extern int RegisterLottieNative(
            uint tag,
            uint sourceOrdinal,
            uint itemClass,
            uint levelThreshold
        );

        /// <summary>Registers one Paper Pets accessory and its existing pending condition.</summary>
        /// <returns>1 when registered; otherwise 0.</returns>
        [DllImport(
            InteropConstants.NativeDLL,
            CallingConvention = CallingConvention.Cdecl,
            EntryPoint = "VivaApAccessoryRegister"
        )]
        private static extern int RegisterAccessoryNative(
            uint tag,
            uint sourceOrdinal,
            uint itemClass,
            uint levelThreshold,
            uint expectedPendingMask
        );

        /// <summary>Registers one seed with its verified level/acquisition conditions.</summary>
        /// <returns>1 when registered; otherwise 0.</returns>
        [DllImport(
            InteropConstants.NativeDLL,
            CallingConvention = CallingConvention.Cdecl,
            EntryPoint = "VivaApSeedRegister"
        )]
        private static extern int RegisterSeedNative(
            uint tag,
            uint sourceOrdinal,
            uint itemClass,
            uint levelThreshold,
            uint acquisitionTriggerTag,
            uint expectedPendingMask
        );

        /// <summary>
        /// Validates required guest addresses and activates the complete native
        /// item-state hook set.
        /// </summary>
        /// <returns>1 when active or already prepared; otherwise 0.</returns>
        /// <remarks>
        /// Preparation is all-or-nothing for required hooks. A failed partial
        /// attempt is not a retryable registration protocol.
        /// </remarks>
        [DllImport(
            InteropConstants.NativeDLL,
            CallingConvention = CallingConvention.Cdecl,
            EntryPoint = "VivaApHousePrepare"
        )]
        private static extern int PrepareNative();

        /// <summary>Publishes managed ownership for one registered guest tag.</summary>
        /// <param name="tag">Registered guest item tag.</param>
        /// <param name="owned">Native Boolean: 0 or 1.</param>
        /// <returns>1 when the registered entry was updated; otherwise 0.</returns>
        [DllImport(
            InteropConstants.NativeDLL,
            CallingConvention = CallingConvention.Cdecl,
            EntryPoint = "VivaApItemSetOwned"
        )]
        private static extern int SetOwnedNative(uint tag, int owned);

        /// <summary>
        /// Returns and clears accumulated <see cref="ItemStateDiagnostic"/> flags.
        /// </summary>
        [DllImport(
            InteropConstants.NativeDLL,
            CallingConvention = CallingConvention.Cdecl,
            EntryPoint = "VivaApHouseTakeDiagnostics"
        )]
        private static extern uint TakeDiagnosticsNative();

        /// <summary>Enables or disables native early-grant publication.</summary>
        /// <param name="enabled">Native Boolean: 0 or 1.</param>
        /// <returns>1 when accepted; otherwise 0.</returns>
        [DllImport(
            InteropConstants.NativeDLL,
            CallingConvention = CallingConvention.Cdecl,
            EntryPoint = "VivaApHouseEnableEarlyGrants"
        )]
        private static extern int EnableEarlyGrantsNative(int enabled);

        #endregion

        #region Initialization and Registration

        /// <summary>Registers and prepares the process-lifetime native item filters.</summary>
        /// <remarks>
        /// A failed first attempt is terminal for this process. Registration metadata
        /// and partially installed native slots are not reset for safe replay.
        /// </remarks>
        public static void Start()
        {
            lock (ReceiptGate)
            {
                if (started)
                {
                    return;
                }

                if (attempted)
                {
                    throw new InvalidOperationException(
                        "Native shop initialization previously failed."
                    );
                }

                attempted = true;
                PrepareItems();
                started = true;
            }
        }

        private static void PrepareItems()
        {
            // Register all Items with the native side, so it can start tracking them
            RegisterBlueprints();
            RegisterLottiesItems();
            RegisterAccessories();
            RegisterSeeds();

            // Prepare the native side to start tracking state
            int result = PrepareNative();

            if (result != 1)
            {
                throw new InvalidOperationException("Failed to prepare native item hooks.");
            }

            // Publish before the first shop refresh, even without a connection.
            Mod.Tutorial.PublishStarts(SetShopItemOwned);
        }

        /// <summary>Binds native ownership publication to the current AP receipt stream.</summary>
        /// <remarks>
        /// The previous session subscription is removed first. Receipt delivery is
        /// serialized with <c>ReceiptGate</c>; the existing receipt cursor and
        /// dispatch behavior are intentionally retained.
        /// </remarks>
        internal static void Attach(ArchipelagoSession session)
        {
            lock (ReceiptGate)
            {
                Stop();
                attachedSession = session;
                session.Items.ItemReceived += OnItemReceived;

                // Login may deliver receipts before the continuation validates the slot. Catch
                // up from history after binding, then let the single subscription handle updates.
                if (session.Items is ReceivedItemsHelper helper)
                {
                    OnItemReceived(helper);
                }
            }
        }

        private static void RegisterBlueprints()
        {
            foreach (
                var item in GameUtility.BlueprintLookupTable.DistinctBy(x => x.Value.HouseblockTag)
            )
            {
                var blueprint = item.Value;
                var result = RegisterNative(
                    blueprint.HouseblockTag,
                    blueprint.SourceOrdinal,
                    blueprint.UnlockQueueTriggerTag
                );

                if (result != 1)
                {
                    throw new InvalidOperationException(
                        $"Failed to register {blueprint.DisplayName}"
                    );
                }
            }
        }

        private static void RegisterLottiesItems()
        {
            foreach (var item in GameUtility.ShopLottieLookupTable)
            {
                var itemData = item.Value;
                var result = RegisterLottieNative(
                    itemData.NativeTag,
                    itemData.SourceOrdinal,
                    itemData.ItemClass,
                    itemData.LevelThreshold
                );

                if (result != 1)
                {
                    throw new InvalidOperationException(
                        $"Failed to register {itemData.DisplayName}"
                    );
                }
            }
        }

        private static void RegisterAccessories()
        {
            foreach (var item in GameUtility.ShopPaperPetsLookupTable)
            {
                var itemData = item.Value;
                var result = RegisterAccessoryNative(
                    itemData.NativeTag,
                    itemData.SourceOrdinal,
                    itemData.ItemClass,
                    itemData.LevelThreshold,
                    itemData.ExpectedPendingMask
                );

                if (result != 1)
                {
                    throw new InvalidOperationException(
                        $"Failed to register {itemData.DisplayName}"
                    );
                }
            }
        }

        private static void RegisterSeeds()
        {
            foreach (var item in GameUtility.ShopSeedLookupTable)
            {
                var itemData = item.Value;
                var result = RegisterSeedNative(
                    itemData.NativeTag,
                    itemData.SourceOrdinal,
                    itemData.ItemClass,
                    itemData.LevelThreshold,
                    itemData.AcquisitionTriggerTag,
                    itemData.ExpectedPendingMask
                );

                if (result != 1)
                {
                    throw new InvalidOperationException(
                        $"Failed to register {itemData.DisplayName}"
                    );
                }
            }
        }

        #endregion

        #region AP Receipt Synchronization

        private static void OnItemReceived(ReceivedItemsHelper helper)
        {
            lock (ReceiptGate)
            {
                if (attachedSession?.Items != helper)
                {
                    return;
                }

                // Index-zero replay can queue old receipts without firing their events. Use
                // receipt positions, not the queue head, and never replay an applied position.
                while (helper.Any())
                {
                    helper.DequeueItem();
                }

                var history = helper.AllItemsReceived;
                ArchipelagoClient.RefreshReceivedItems(history);

                while (processedItems < history.Count)
                {
                    HandleItem(history[processedItems]);
                    processedItems++;
                }
            }
        }

        private static void HandleItem(ItemInfo item)
        {
            // The receipt still occupies its real position and can notify normally.
            if (Mod.Tutorial.Owns(item.ItemId))
            {
                return;
            }

            // Permanent host policy is reconciled independently of this processing
            // cursor, including historical receipts. The normal notification adapter
            // still presents the item; it has no shop ownership to publish.
            if (item.ItemId == Patches.Pester.PesterPolicy.ScareAwayItem)
            {
                return;
            }

            // Determine what category the item is from
            APItemType? category = ItemUtility.ClassifyItem(item);

            // If somehow we don't know what category this item is, we can't handle it
            if (category == null)
            {
                LogUtility.Error(
                    $"Item '{item.ItemDisplayName}' (ID: {item.ItemId}) is not within the range of any known Archipelago Item Type."
                );
            }

            // Handle Blueprints/Houses
            switch (category)
            {
                case APItemType.House:
                {
                    // Grab the blueprint data
                    const string suffix = " Home Blueprints";

                    if (!item.ItemDisplayName.EndsWith(suffix, StringComparison.Ordinal))
                    {
                        LogUtility.Error($"Unexpected blueprint: {item.ItemDisplayName}");
                        return;
                    }

                    string pinata = item.ItemDisplayName[..^suffix.Length];

                    // Simple fix for the Flutterscotch shared home name
                    if (pinata == "Flutterscotch")
                        pinata = "White Flutterscotch";

                    var blueprint = GameUtility.BlueprintLookupTable.TryGetValue(pinata, out var bp)
                        ? bp
                        : null;

                    if (blueprint != null)
                    {
                        // Unlock the house on the native side
                        SetShopItemOwned(blueprint.HouseblockTag, true);
                    }
                    else
                    {
                        // We had a problem with getting the blueprint data, so we can't handle this item
                        LogUtility.Error(
                            $"Could not find blueprint data for house item '{item.ItemDisplayName}' (ID: {item.ItemId})."
                        );
                    }
                    break;
                }
                case APItemType.GardenItem:
                case APItemType.Produce:
                case APItemType.Candy:
                {
                    var itemData = GameUtility.ShopLottieLookupTable.TryGetValue(
                        item.ItemDisplayName,
                        out var lottie
                    )
                        ? lottie
                        : null;

                    if (itemData != null)
                        SetShopItemOwned(itemData.NativeTag, true);
                    else
                        LogUtility.Error(
                            $"Could not find Lottie Shop ItemData for item '{item.ItemDisplayName}' (ID: {item.ItemId})."
                        );
                    break;
                }
                case APItemType.Seed:
                {
                    var itemData = GameUtility.ShopSeedLookupTable.TryGetValue(
                        item.ItemDisplayName,
                        out var seed
                    )
                        ? seed
                        : null;

                    if (itemData != null)
                        SetShopItemOwned(itemData.NativeTag, true);
                    else
                        LogUtility.Error(
                            $"Could not find Seed ItemData for item '{item.ItemDisplayName}' (ID: {item.ItemId})."
                        );
                    break;
                }
                case APItemType.Accessory:
                {
                    var itemData = GameUtility.ShopPaperPetsLookupTable.TryGetValue(
                        item.ItemDisplayName,
                        out var accessory
                    )
                        ? accessory
                        : null;

                    if (itemData != null)
                        SetShopItemOwned(itemData.NativeTag, true);
                    else
                        LogUtility.Error(
                            $"Could not find Paper Pets ItemData for item '{item.ItemDisplayName}' (ID: {item.ItemId})."
                        );
                    break;
                }
            }
        }

        #endregion

        #region Managed Ownership API

        /// <summary>
        /// Registers a verified, ordinary Lottie item before Start prepares the hooks.
        /// Its source row must be level-only (queue 1, pending mask 0x2); pass
        /// the retail class, source ordinal and original level threshold.
        /// </summary>
        public static void RegisterLottieItem(
            uint tag,
            uint sourceOrdinal,
            uint itemClass,
            uint levelThreshold
        )
        {
            if (RegisterLottieNative(tag, sourceOrdinal, itemClass, levelThreshold) != 1)
            {
                throw new InvalidOperationException($"Failed to register Lottie item {tag}.");
            }
        }

        /// <summary>Publishes independent AP ownership for any registered shop item.</summary>
        /// <remarks>
        /// This call atomically changes native host-side state only. A guest-side
        /// effect, if any, occurs later inside a validated native shop callback.
        /// </remarks>
        public static void SetShopItemOwned(uint tag, bool owned)
        {
            if (SetOwnedNative(tag, owned ? 1 : 0) != 1)
            {
                throw new InvalidOperationException($"Shop item {tag} is not registered.");
            }
        }

        #endregion

        #region Shutdown

        /// <summary>
        /// Detaches receipt callbacks without unregistering the process-lifetime
        /// native item hooks or resetting their registered ownership state.
        /// </summary>
        public static void Stop()
        {
            lock (ReceiptGate)
            {
                if (attachedSession != null)
                {
                    attachedSession.Items.ItemReceived -= OnItemReceived;
                }

                attachedSession = null;
            }
        }

        #endregion
    }
}
