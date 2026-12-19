using BrilliantSkies.Core;
using BrilliantSkies.Ui.Special.InfoStore;

namespace AdventurePatch
{
    /// <summary>
    /// Shows a notification on the local screen and, when hosting, relays it to the other players.
    /// Modded clients receive the notification (including its real duration) over the mod's own RPC;
    /// vanilla clients receive the vanilla HUD info message, which always lasts 4.5 seconds.
    /// Clients never broadcast: notifications they create are only shown on their own screen.
    /// </summary>
    public static class NetworkedInfoStore
    {
        public static void Add(string message, float duration = 4.5f)
        {
            Add(message.GetHashCode(), message, duration);
        }
        public static void Add(int hash, string message, float duration = 4.5f)
        {
            Show(hash, message, duration);
            if (Net.IsServer)
            {
                AP_SyncRpc.SendNotification(hash, message, duration);
            }
        }
        public static void Add(int hash, string str1, string str2, float duration = 4.5f)
        {
            Add(hash, $"{str1}{str2}", duration);
        }

        /// <summary>Displays a notification on the local screen only.</summary>
        internal static void Show(int hash, string message, float duration)
        {
            if (hash == message.GetHashCode())
            {
                // The string overload is the only InfoStore entry point that honours a duration.
                InfoStore.Add(message, duration);
            }
            else
            {
                InfoStore.Add(hash, message);
            }
        }

        /// <summary>
        /// Sends a notification only to players without the mod (who have no HUD progress bar).
        /// Nothing is displayed locally or sent to modded clients.
        /// </summary>
        public static void AddToVanillaClientsOnly(string message)
        {
            if (Net.IsServer)
            {
                AP_SyncRpc.SendNotificationToVanillaClientsOnly(message);
            }
        }

        public static bool IsMultiplayer => Net.IsConnected;
    }
}
