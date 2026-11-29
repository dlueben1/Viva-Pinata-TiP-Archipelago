using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.Enums;
using Archipelago.MultiClient.Net.MessageLog.Messages;
using Archipelago.MultiClient.Net.Models;
using VivaAP.Client.Interop;
using VivaAP.Client.Utils;
using static System.Collections.Specialized.BitVector32;

namespace VivaAP.Client
{
    public static class ArchipelagoClient
    {
        private static bool nativeItemsStarted;
        private static readonly object goalLock = new();
        private static bool goalReported;
        public static int GardenerLevelGoal { get; private set; }

        public static string? Host { get; set; }
        public static int? Port { get; set; }
        public static string? Slot { get; set; }
        public static string? Seed { get; set; }
        public static string? Password { get; set; }

        /// <summary>
        /// The Archipelago Session
        /// </summary>
        private static volatile ArchipelagoSession? session;
        public static ArchipelagoSession? Session => session;

        // The AP library publishes a read-only copy when a receipt batch changes its history.
        public static IReadOnlyList<ItemInfo> ReceivedItems =>
            Session?.Items.AllItemsReceived ?? (IReadOnlyList<ItemInfo>)Array.Empty<ItemInfo>();

        public static bool HasReceivedItem(long itemId) =>
            ReceivedItems.Any(item => item.ItemId == itemId);

        static ArchipelagoClient()
        {
            // Grab all the environmental variables that are passed in from the patch file
            Host = Environment.GetEnvironmentVariable("AP_SERVER");
            Port = int.TryParse(Environment.GetEnvironmentVariable("AP_PORT"), out var port)
                ? port
                : null;
            Slot = Environment.GetEnvironmentVariable("AP_SLOT");
            Seed = Environment.GetEnvironmentVariable("AP_SEED");
            Password = Environment.GetEnvironmentVariable("AP_PASSWORD");
        }

        /// <summary>
        /// Connect to the Archipelago Server as a specific slot.
        /// Technically, all of this info is stored inside the client from the environment variables,
        /// but I'll leave it with parameters for now in case I want to adjust the connection logic later.
        /// </summary>
        /// <param name="host">Server IP Address/Location</param>
        /// <param name="port">Server's Port Number</param>
        /// <param name="slot">Player's Slot Name</param>
        /// <param name="password">Optional Password for the Server</param>
        /// <returns>Whether the connection succeed or not</returns>
        public static async Task<bool> ConnectAsync(
            string host,
            int port,
            string slot,
            string? password = null
        )
        {
            try
            {
                lock (goalLock)
                {
                    GardenerLevelGoal = 0;
                    goalReported = false;
                }
                CoinRewards.Disconnect();
                // A re-login to the launched room keeps the library's receipt handler attached.
                session ??= ArchipelagoSessionFactory.CreateSession(host, port);

                await session.ConnectAsync();

                // Attach before login so the initial receipt history reaches the native unlock handler.
                if (!nativeItemsStarted)
                {
                    NativeStateSynchronizer.Start();
                    nativeItemsStarted = true;
                }

                var result = await session.LoginAsync(
                    "Viva Pinata: Trouble in Paradise",
                    slot,
                    ItemsHandlingFlags.AllItems,
                    password: password,
                    requestSlotData: true
                );

                if (!result.Successful)
                {
                    LogUtility.Warn("Archipelago login failed.");
                    return false;
                }

                // Listen for messages
                session.MessageLog.OnMessageReceived += OnMessageReceived;

                var slotData = ((LoginSuccessful)result).SlotData;
                lock (goalLock)
                {
                    GardenerLevelGoal =
                        slotData != null
                        && slotData.TryGetValue("reach_gardener_level", out var value)
                        && int.TryParse(value?.ToString(), out var goal)
                        && goal > 0
                            ? goal
                            : 0;
                }
                CoinRewards.Start(session);
                LogUtility.Info($"Connected to Archipelago as {slot}");
                return true;
            }
            catch (Exception ex)
            {
                LogUtility.Error($"Archipelago connection failed: {ex.Message}");
                return false;
            }
        }

        private static void OnMessageReceived(LogMessage message)
        {
            LogUtility.Info(message.ToString());
        }

        internal static void ReportGardenerLevel(uint level)
        {
            lock (goalLock)
            {
                if (
                    GardenerLevelGoal <= 0
                    || level < GardenerLevelGoal
                    || goalReported
                    || session?.Socket.Connected != true
                )
                    return;

                try
                {
                    session.SetGoalAchieved();
                    goalReported = true;
                    LogUtility.Info($"Archipelago goal achieved at Gardener Level {level}.");
                }
                catch (Exception ex)
                {
                    // Leave the latch open for the next observation and preserve location checks.
                    LogUtility.Warn($"Could not report Gardener Level victory: {ex.Message}");
                }
            }
        }
    }
}
