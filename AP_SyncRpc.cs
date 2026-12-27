using BrilliantSkies.Core;
using BrilliantSkies.Core.Logger;
using BrilliantSkies.Core.Timing;
using BrilliantSkies.Core.Types;
using BrilliantSkies.Ftd.Planets.Instances;
using BrilliantSkies.PlayerProfiles;
using BrilliantSkies.Ui.Special.InfoStore;
using NetInfrastructure;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;

namespace AdventurePatch
{
    /// <summary>
    /// Holds the receiving end of AdventurePatch's networked RPCs.
    /// Methods are matched by name hash on the shared mod identity, so:
    ///  - prefix every method with "AP_" and never rename shipped methods,
    ///  - parameter types must be natively serializable (string, float, int, bool, byte[], MessageInfo, ...).
    /// Players WITHOUT the mod have neither the identity nor these methods; the engine then logs
    /// "Could not find NetworkIdentity/method" at info level and drops the message. Nothing breaks.
    /// </summary>
    public class AP_RpcListener
    {
        [NetworkMethod]
        public void AP_Client_ReceiveSettings(string settingsJson, MessageInfo info)
        {
            AP_SyncRpc.ApplySettingsFromHost(settingsJson, info);
        }

        [NetworkMethod]
        public void AP_Client_ReceiveGameConstants(string constantsJson, MessageInfo info)
        {
            AP_SyncRpc.ApplyGameConstantsFromHost(constantsJson, info);
        }

        [NetworkMethod]
        public void AP_Client_SyncWarpDifficulty(float difficulty, MessageInfo info)
        {
            AP_SyncRpc.ApplyWarpDifficultyFromHost(difficulty, info);
        }

        [NetworkMethod]
        public void AP_Server_Announce(string modVersion, MessageInfo info)
        {
            AP_SyncRpc.HandleClientAnnounce(modVersion, info);
        }

        [NetworkMethod]
        public void AP_Server_ChangeSettings(string settingsDiffJson, MessageInfo info)
        {
            AP_SyncRpc.HandleClientSettingsChange(settingsDiffJson, info);
        }

        [NetworkMethod]
        public void AP_Client_ReceivePlayerStatus(string rosterJson, MessageInfo info)
        {
            AP_SyncRpc.ApplyRosterFromHost(rosterJson, info);
        }

        [NetworkMethod]
        public void AP_Client_DoWaveRepair(string constructIdsJson, MessageInfo info)
        {
            AP_SyncRpc.ApplyWaveRepairFromHost(constructIdsJson, info);
        }

        [NetworkMethod]
        public void AP_Client_DoWaveReload(string constructIdsJson, MessageInfo info)
        {
            AP_SyncRpc.ApplyWaveReloadFromHost(constructIdsJson, info);
        }

        [NetworkMethod]
        public void AP_Server_RequestWaveRepair(MessageInfo info)
        {
            AP_SyncRpc.HandleClientWaveRepairRequest(info);
        }

        [NetworkMethod]
        public void AP_Client_ReceiveNotification(int hash, string message, float duration, MessageInfo info)
        {
            AP_SyncRpc.ApplyNotificationFromHost(hash, message, duration);
        }

        [NetworkMethod]
        public void AP_Client_ReceiveWaveProgress(bool active, int percentComplete, int waveNumber, string detail, MessageInfo info)
        {
            AP_SyncRpc.ApplyWaveProgressFromHost(active, percentComplete, waveNumber, detail);
        }

        [NetworkMethod]
        public void AP_Client_ReceivePreDefeat(bool active, float difficulty, bool isEscalation, string note, MessageInfo info)
        {
            AP_SyncRpc.ApplyPreDefeatFromHost(active, difficulty, isEscalation, note);
        }

        [NetworkMethod]
        public void AP_Server_RequestActivation(string action, MessageInfo info)
        {
            AP_SyncRpc.HandleClientActivationRequest(action, info);
        }

        [NetworkMethod]
        public void AP_Server_RequestLoadCraft(string blueprintJson, string craftName, MessageInfo info)
        {
            AP_SyncRpc.HandleClientLoadCraftRequest(blueprintJson, craftName, info);
        }

        [NetworkMethod]
        public void AP_Client_ApplyActivation(string action, string payloadJson, MessageInfo info)
        {
            AP_SyncRpc.ApplyActivationFromHost(action, payloadJson, info);
        }
    }

    /// <summary>Action identifiers used by the activation-button sync channel.</summary>
    public static class AP_Activation
    {
        public const string WaveStart = "wave_start";
        public const string WaveStop = "wave_stop";
        public const string WaveRepair = "wave_repair";
        public const string PreDefeatTryAgain = "predefeat_try_again";
        public const string PreDefeatAbandon = "predefeat_abandon";
        public const string FreeRepairAll = "free_repair_all";
        public const string DestroyAllEnemies = "destroy_all_enemies";
        public const string SpawnEnemy = "spawn_enemy";
        public const string SpawnResourceZone = "spawn_resource_zone";
        public const string PortalBlue = "portal_blue";
        public const string PortalGreen = "portal_green";
        public const string PortalRed = "portal_red";
    }

    /// <summary>Optional payload for activation actions that need to tell clients which constructs changed.</summary>
    public class AP_ActivationPayload
    {
        public List<uint> Repaired { get; set; } = new List<uint>();
        public List<uint> Reloaded { get; set; } = new List<uint>();
    }

    /// <summary>One entry of the multiplayer status roster, broadcast by the host to modded players.</summary>
    public class AP_PlayerStatus
    {
        public uint UniqueId { get; set; }
        public string Name { get; set; } = "unknown";
        public bool HasMod { get; set; }
        public string Version { get; set; } = "";
        public bool IsHost { get; set; }
    }

    /// <summary>
    /// Syncs mod settings and game constants from the host to other players.
    ///
    /// How it works:
    ///  - The mod registers a private network identity (unique id 915, vanilla FtD occupies 0 and 50-55)
    ///    and monitors <see cref="AP_RpcListener"/> on it, giving us [NetworkMethod] receivers.
    ///  - The host pushes settings/constants via RPCMimic("...", RPCMimicMode.Others, payload).
    ///  - Modded clients apply the payload; vanilla clients silently drop it (missing identity/method),
    ///    so mixed lobbies stay compliant.
    ///  - Clients announce themselves to the host via RPCMimicMode.Server, which lets the host push
    ///    targeted to just-modded players and track how many players run the mod.
    /// </summary>
    public static class AP_SyncRpc
    {
        // Vanilla FtD unique identities: 0 = InstantComs, 50-55 = grenades/ocean/game timer/environment.
        // Any other id below 1000 is fair game for mods; change it and both ends must agree.
        private const uint ModIdentityId = 915u;

        /// <summary>The mod version of this machine, as reported to other players.</summary>
        public static readonly string LocalModVersion = global::AdventurePatch.AdventurePatch.ModVersion.ToString();

        private static readonly AP_RpcListener Listener = new AP_RpcListener();
        private static INetworkIdentity _identity;
        private static bool _listenerMonitored;
        private static bool _playerConnectedHooked;

        // Connection unique id -> mod version announced by that player.
        private static readonly Dictionary<uint, string> ModdedVersions = new Dictionary<uint, string>();

        // Client-side copy of the host's player status roster (for the settings ribbon).
        private static List<AP_PlayerStatus> _lastReceivedRoster;
        private static string _lastRosterJson;
        private static int _rosterTicks;

        // Client-side backup of the local settings, restored when the multiplayer session ends.
        private static AdventureSaveData _localSettingsBackup;
        private static bool _hasLocalSettingsBackup;

        // Live change detection. Host: last settings pushed to clients. Client: last settings
        // received from the host (or local baseline before the first push arrives).
        private static string _lastPushedSettingsJson;
        private static string _lastSyncedSettingsJson;
        private static bool _receivedHostSettings;
        private static float _syncCheckTimer;
        private const float SyncCheckInterval = 1f;

        public static bool IsRegistered => _identity != null && _listenerMonitored;
        public static int ModdedPlayerCount => ModdedVersions.Count;

        static AP_SyncRpc()
        {
            // Fires whenever this machine becomes server/client/disconnected. NetSys.System is
            // configured during game boot, before any status change, so registration there is safe.
            NetSys.Status.OnStatusChange.RegWithEvent(OnNetworkStatusChanged);
            // Periodically checks whether the local settings changed and syncs them to the other
            // players (host pushes automatically, clients request changes).
            GameEvents.UpdateEvent.RegWithEvent(OnUpdate);
        }

        private static void OnUpdate(ITimeStep dt)
        {
            if (!Net.IsConnected || !IsRegistered) return;
            _syncCheckTimer += dt.DeltaTime;
            if (_syncCheckTimer < SyncCheckInterval) return;
            _syncCheckTimer = 0f;
            if (Net.IsServer)
            {
                HostCheckSettingsChanged();
                // Slow refresh of the status roster so late joiners and missed events converge.
                _rosterTicks++;
                if (_rosterTicks >= 10)
                {
                    _rosterTicks = 0;
                    BroadcastRoster();
                }
            }
            else if (Net.IsClient) ClientCheckSettingsChanged();
        }

        private static void OnNetworkStatusChanged(NetStatus status)
        {
            if (status == NetStatus.Disconnected)
            {
                RestoreLocalSettings();
                WaveProgressBar.Clear();
                ModdedVersions.Clear();
                _lastPushedSettingsJson = null;
                _lastSyncedSettingsJson = null;
                _receivedHostSettings = false;
                _lastReceivedRoster = null;
                _lastRosterJson = null;
                return;
            }

            EnsureRegistered();

            if (status == NetStatus.Client)
            {
                // Tell the host we run the mod. Vanilla hosts drop this message harmlessly;
                // modded hosts answer with the current settings.
                AnnounceToHost();
            }
            else if (status == NetStatus.Server)
            {
                HookPlayerConnected();
            }
        }

        /// <summary>Creates the mod's network identity and registers the RPC receivers. Safe to call repeatedly.</summary>
        public static void EnsureRegistered()
        {
            if (_listenerMonitored) return;
            try
            {
                if (NetSys.System == null)
                {
                    // Networking not configured yet; retried on the next status change / call.
                    return;
                }
                _identity = NetSys.System.NetworkIdentities.MakeOrGetUniqueIdentity(ModIdentityId);
                if (_identity == null) return;
                _identity.MonitorThis(Listener);
                _listenerMonitored = true;
                AdvLogger.LogInfo($"[AdventurePatch] RPC identity {ModIdentityId} registered");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to register RPC identity: {ex.Message}");
            }
        }

        private static void HookPlayerConnected()
        {
            if (_playerConnectedHooked) return;
            try
            {
                var collection = NetSys.GetConnections<ClientData>()?.ConnectionData;
                if (collection == null) return;
                collection.OnPlayerConnectedEvent.RegWithEvent(OnPlayerConnected);
                collection.OnPlayerDisconnectedEvent.RegWithEvent(OnPlayerDisconnected);
                _playerConnectedHooked = true;
                AdvLogger.LogInfo("[AdventurePatch] Host: watching for joining players to sync settings");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to hook player connections: {ex.Message}");
            }
        }

        private static void OnPlayerConnected(IConnectionData connection)
        {
            // Broadcast to everyone: modded clients apply, vanilla clients drop the message.
            // Modded clients additionally announce themselves, which triggers a targeted re-push.
            SendSettingsToClients();
            BroadcastRoster();
        }

        private static void OnPlayerDisconnected(IConnectionData connection)
        {
            // Keep the modded-player bookkeeping accurate across leaves and rejoins.
            if (connection != null && ModdedVersions.Remove(connection.UniqueId))
            {
                AdvLogger.LogInfo($"[AdventurePatch] A modded player left ({ModdedVersions.Count} modded players remaining)");
            }
            BroadcastRoster();
        }

        private static void AnnounceToHost()
        {
            try
            {
                EnsureRegistered();
                if (!IsRegistered || !Net.IsClient) return;
                _identity.RPCMimic(nameof(AP_RpcListener.AP_Server_Announce), RPCMimicMode.Server, LocalModVersion);
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to announce to host: {ex.Message}");
            }
        }

        // ---- Sending (host side) ----

        /// <summary>Host: broadcast the current mod settings to all clients. Modded clients apply them.</summary>
        public static void SendSettingsToClients()
        {
            try
            {
                if (!Net.IsServer) return;
                EnsureRegistered();
                if (!IsRegistered) return;
                var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
                if (config == null) return;
                string json = JsonConvert.SerializeObject(AdventureSaveData.FromConfig(config), Formatting.None);
                _identity.RPCMimic(nameof(AP_RpcListener.AP_Client_ReceiveSettings), RPCMimicMode.Others, json);
                _lastPushedSettingsJson = json;
                AdvLogger.LogInfo("[AdventurePatch] Settings sent to other players");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to send settings: {ex.Message}");
            }
        }

        // Host side of the periodic check: push whenever the local settings changed.
        private static void HostCheckSettingsChanged()
        {
            try
            {
                var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
                if (config == null) return;
                string currentJson = JsonConvert.SerializeObject(AdventureSaveData.FromConfig(config), Formatting.None);
                if (currentJson == _lastPushedSettingsJson) return;
                SendSettingsToClients();
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Host settings check failed: {ex.Message}");
            }
        }

        // Client side of the periodic check: forward local changes to the host (if the child lock
        // is off) or revert them (if the host has locked settings changes).
        private static void ClientCheckSettingsChanged()
        {
            try
            {
                var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
                if (config == null) return;

                // Without a host push there is nothing to sync against (e.g. vanilla host): stand alone.
                if (!_receivedHostSettings || _lastSyncedSettingsJson == null) return;

                string currentJson = JsonConvert.SerializeObject(AdventureSaveData.FromConfig(config), Formatting.None);
                if (currentJson == _lastSyncedSettingsJson) return;

                if (!HostAllowsClientChanges(_lastSyncedSettingsJson))
                {
                    // Child lock: revert the local edit back to the host's last synced settings.
                    var snapshot = JsonConvert.DeserializeObject<AdventureSaveData>(_lastSyncedSettingsJson);
                    if (snapshot != null)
                    {
                        snapshot.CurrentWaveNumber = SpawnWaveMode.getWaveCount();
                        snapshot.ApplyToConfig(config);
                        AdventureModeProgression_RunAdventureMode_Patch.updateSettings();
                        EnemyDropManager.ApplyEnemyDropSettings();
                        InfoStore.Add("AdventurePatchChildLock".GetHashCode(), "The host has locked settings changes");
                    }
                    return;
                }

                string diffJson = ComputeSettingsDiff(_lastSyncedSettingsJson, currentJson);
                if (diffJson == null) return;
                // Update the baseline so the diff is sent exactly once; the host's re-broadcast confirms it.
                _lastSyncedSettingsJson = currentJson;
                _identity.RPCMimic(nameof(AP_RpcListener.AP_Server_ChangeSettings), RPCMimicMode.Server, diffJson);
                AdvLogger.LogInfo("[AdventurePatch] Sent settings changes to the host");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Client settings check failed: {ex.Message}");
            }
        }

        private static bool HostAllowsClientChanges(string syncedSettingsJson)
        {
            try
            {
                var synced = JsonConvert.DeserializeObject<AdventureSaveData>(syncedSettingsJson);
                return synced != null && !synced.childLock;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Compares two settings snapshots and returns only the changed fields as JSON, or null if identical.</summary>
        private static string ComputeSettingsDiff(string oldJson, string newJson)
        {
            JObject oldObject = JObject.Parse(oldJson);
            JObject newObject = JObject.Parse(newJson);
            JObject diff = new JObject();
            foreach (JProperty property in newObject.Properties())
            {
                JToken oldValue;
                if (!oldObject.TryGetValue(property.Name, out oldValue) || !JToken.DeepEquals(oldValue, property.Value))
                {
                    diff[property.Name] = property.Value;
                }
            }
            return diff.Count == 0 ? null : diff.ToString(Formatting.None);
        }

        /// <summary>Host: broadcast the current GameConstants values to all clients. Modded clients apply them.</summary>
        public static void SendGameConstantsToClients()
        {
            try
            {
                if (!Net.IsServer) return;
                EnsureRegistered();
                if (!IsRegistered) return;
                Dictionary<string, float> constants = CollectGameConstants();
                if (constants.Count == 0) return;
                string json = JsonConvert.SerializeObject(constants, Formatting.None);
                _identity.RPCMimic(nameof(AP_RpcListener.AP_Client_ReceiveGameConstants), RPCMimicMode.Others, json);
                AdvLogger.LogInfo($"[AdventurePatch] {constants.Count} game constants sent to other players");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to send game constants: {ex.Message}");
            }
        }

        /// <summary>
        /// Host: tell modded clients the exact warp plane difficulty. This corrects the drift that vanilla's
        /// Client_ChangeWarpPlane (+5 step) causes when the configurable auto-increase amount differs from 5.
        /// </summary>
        public static void SyncWarpDifficultyToClients()
        {
            try
            {
                if (!Net.IsServer || !Net.IsConnected) return;
                EnsureRegistered();
                if (!IsRegistered) return;
                var adventure = InstanceSpecification.i?.Adventure;
                if (adventure == null) return;
                _identity.RPCMimic(nameof(AP_RpcListener.AP_Client_SyncWarpDifficulty), RPCMimicMode.Others,
                    adventure.WarpPlaneDifficulty);
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to sync warp difficulty: {ex.Message}");
            }
        }

        private static void SendSettingsToSpecificPlayer(IConnectionData player)
        {
            try
            {
                if (!Net.IsServer || !IsRegistered || player == null) return;
                var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
                if (config == null) return;
                string json = JsonConvert.SerializeObject(AdventureSaveData.FromConfig(config), Formatting.None);
                NetSys.System.SendMessageFromHostToOnePlayer(_identity,
                    nameof(AP_RpcListener.AP_Client_ReceiveSettings), player, json);
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to send settings to a player: {ex.Message}");
            }
        }

        /// <summary>Enumerates the other players currently connected to this host (never the host itself).</summary>
        private static IEnumerable<IConnectionData> GetOtherPlayers()
        {
            var collection = NetSys.GetConnections<ClientData>()?.ConnectionData;
            if (collection == null) yield break;
            foreach (var connection in collection.EnumerateActiveConnections())
            {
                if (connection == null || connection.IsMine) continue;
                yield return connection;
            }
        }

        /// <summary>
        /// True when there are no other connected players, or every other player in the session
        /// announced that they run AdventurePatch (and can therefore apply the wave repair and
        /// settings sync).
        /// </summary>
        public static bool AllOtherPlayersHaveMod()
        {
            try
            {
                if (!Net.IsConnected) return true;
                if (Net.IsClient)
                {
                    // Client: use the host's player roster. Without a roster yet, a received host
                    // settings push means the host at least runs the mod.
                    if (_lastReceivedRoster != null)
                    {
                        uint selfId;
                        bool hasSelf = TryGetSelfUniqueId(out selfId);
                        foreach (AP_PlayerStatus player in _lastReceivedRoster)
                        {
                            if (player == null) continue;
                            if (hasSelf && player.UniqueId == selfId) continue;
                            if (!player.HasMod) return false;
                        }
                        return true;
                    }
                    return _receivedHostSettings;
                }
                if (NetSys.GetConnections<ClientData>()?.ConnectionData == null) return false;
                foreach (var connection in GetOtherPlayers())
                {
                    if (!ModdedVersions.ContainsKey(connection.UniqueId)) return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to check whether all players run the mod: {ex.Message}");
                return false;
            }
        }

        // ---- Activation buttons ----
        // Any button/key that changes shared game state goes through TriggerActivation:
        //  - host/single-player executes the action locally and broadcasts it to modded clients,
        //  - a client asks the host to run it, and the host broadcasts the result to all clients
        //    (including the requester).
        // Actions whose effects are already replicated by the game (portals, resource zones, enemy
        // spawns/destruction) still send the activation for bookkeeping, while repair actions carry
        // the affected construct ids so every copy is repaired/reloaded identically.

        /// <summary>Entry point for all activation buttons and keybinds.</summary>
        public static void TriggerActivation(string action)
        {
            if (string.IsNullOrEmpty(action)) return;
            if (Net.IsClient)
            {
                SendActivationRequestToHost(action);
                return;
            }
            ExecuteHostActivation(action);
        }

        private static void SendActivationRequestToHost(string action)
        {
            try
            {
                if (!Net.IsClient) return;
                EnsureRegistered();
                if (!IsRegistered) return;
                _identity.RPCMimic(nameof(AP_RpcListener.AP_Server_RequestActivation), RPCMimicMode.Server, action);
                AdvLogger.LogInfo($"[AdventurePatch] Requested activation '{action}' from host");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to request activation '{action}': {ex.Message}");
            }
        }

        internal static void HandleClientActivationRequest(string action, MessageInfo info)
        {
            if (!Net.IsServer) return;
            try
            {
                var sender = info?.Sender;
                if (sender != null && !ModdedVersions.ContainsKey(sender.UniqueId))
                {
                    // The RPC was matched on our shared mod identity, so the sender definitely runs the mod.
                    ModdedVersions[sender.UniqueId] = "";
                    BroadcastRoster();
                }
                AdvLogger.LogInfo($"[AdventurePatch] Activation '{action}' requested by {sender?.DisplayName ?? "a player"}");
                ExecuteHostActivation(action);
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to handle activation request '{action}': {ex.Message}");
            }
        }

        private static void ExecuteHostActivation(string action)
        {
            if (Net.IsClient) return;
            AdvLogger.LogInfo($"[AdventurePatch] Host executing activation '{action}'");
            string payloadJson = "";
            try
            {
                switch (action)
                {
                    case AP_Activation.WaveRepair:
                        // RunHostWaveRepair broadcasts its own WaveRepair payload with the repaired/reloaded ids.
                        SpawnWaveMode.RunHostWaveRepair();
                        return;
                    case AP_Activation.WaveStop:
                        SpawnWaveMode.StopWaveMode();
                        break;
                    case AP_Activation.WaveStart:
                        SpawnWaveMode.StartWaveLocal();
                        break;
                    case AP_Activation.PreDefeatTryAgain:
                        SpawnWaveMode.HostTryAgainFromPreDefeat();
                        return;
                    case AP_Activation.PreDefeatAbandon:
                        SpawnWaveMode.HostAbandonPreDefeat();
                        return;
                    case AP_Activation.FreeRepairAll:
                        payloadJson = SpawnWaveMode.RunFreeRepairAllPayload();
                        if (payloadJson == null) return;
                        break;
                    case AP_Activation.DestroyAllEnemies:
                        AP_Ui.DestroyAllEnemiesLocal();
                        break;
                    case AP_Activation.SpawnEnemy:
                        AP_Ui.SpawnEnemyLocal();
                        break;
                    case AP_Activation.SpawnResourceZone:
                        AP_Ui.spawnResourceZone();
                        break;
                    case AP_Activation.PortalBlue:
                        AP_Ui.PerformAdventureWarp("alone");
                        break;
                    case AP_Activation.PortalGreen:
                        AP_Ui.PerformAdventureWarp("easier");
                        break;
                    case AP_Activation.PortalRed:
                        AP_Ui.PerformAdventureWarp("harder");
                        break;
                    default:
                        AdvLogger.LogInfo($"[AdventurePatch] Unknown activation '{action}'");
                        return;
                }
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to execute activation '{action}': {ex.Message}");
                return;
            }
            BroadcastActivation(action, payloadJson);
        }

        /// <summary>Host: send an activation to every other player. Modded clients apply it; vanilla clients ignore it.</summary>
        public static void BroadcastActivation(string action, string payloadJson)
        {
            try
            {
                if (!Net.IsServer || string.IsNullOrEmpty(action)) return;
                EnsureRegistered();
                if (!IsRegistered) return;
                _identity.RPCMimic(nameof(AP_RpcListener.AP_Client_ApplyActivation), RPCMimicMode.Others, action, payloadJson ?? "");
                AdvLogger.LogInfo($"[AdventurePatch] Sent activation '{action}' to other players");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to broadcast activation '{action}': {ex.Message}");
            }
        }

        internal static void ApplyActivationFromHost(string action, string payloadJson, MessageInfo info)
        {
            if (Net.IsServer) return;
            try
            {
                AP_ActivationPayload payload = null;
                if (!string.IsNullOrEmpty(payloadJson))
                {
                    try
                    {
                        payload = JsonConvert.DeserializeObject<AP_ActivationPayload>(payloadJson);
                    }
                    catch
                    {
                    }
                }

                switch (action)
                {
                    case AP_Activation.WaveRepair:
                        if (payload != null)
                        {
                            SpawnWaveMode.RepairConstructsByIds(payload.Repaired);
                            SpawnWaveMode.ReloadConstructsByIds(payload.Reloaded);
                        }
                        break;
                    case AP_Activation.FreeRepairAll:
                        if (payload != null)
                        {
                            SpawnWaveMode.RepairConstructsByIds(payload.Repaired);
                        }
                        break;
                    case AP_Activation.WaveStop:
                        SpawnWaveMode.ApplyStopWaveFromHost();
                        break;
                    case AP_Activation.WaveStart:
                        // Clients do not run the wave simulation; host notifications and the progress bar sync it.
                        break;
                    case AP_Activation.PreDefeatTryAgain:
                    case AP_Activation.PreDefeatAbandon:
                        // The host clears the pre-defeat screen through AP_Client_ReceivePreDefeat.
                        break;
                    case AP_Activation.DestroyAllEnemies:
                    case AP_Activation.SpawnEnemy:
                    case AP_Activation.SpawnResourceZone:
                    case AP_Activation.PortalBlue:
                    case AP_Activation.PortalGreen:
                    case AP_Activation.PortalRed:
                        // Authoritative host actions; their effects arrive through the game's own replication.
                        break;
                    default:
                        AdvLogger.LogInfo($"[AdventurePatch] Unknown activation from host: '{action}'");
                        return;
                }
                AdvLogger.LogInfo($"[AdventurePatch] Applied activation '{action}' from host");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to apply activation '{action}' from host: {ex.Message}");
            }
        }

        /// <summary>Client: send the selected blueprint to the host so the host can load and pay for it.</summary>
        public static void RequestLoadCraftFromHost(string blueprintJson, string craftName)
        {
            try
            {
                if (!Net.IsClient) return;
                if (string.IsNullOrEmpty(blueprintJson)) return;
                EnsureRegistered();
                if (!IsRegistered) return;
                _identity.RPCMimic(nameof(AP_RpcListener.AP_Server_RequestLoadCraft), RPCMimicMode.Server, blueprintJson, craftName ?? "");
                AdvLogger.LogInfo($"[AdventurePatch] Sent craft blueprint '{(string.IsNullOrEmpty(craftName) ? "?" : craftName)}' ({blueprintJson.Length} chars) to host");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to send craft blueprint to host: {ex.Message}");
            }
        }

        internal static void HandleClientLoadCraftRequest(string blueprintJson, string craftName, MessageInfo info)
        {
            if (!Net.IsServer) return;
            try
            {
                var sender = info?.Sender;
                if (sender != null && !ModdedVersions.ContainsKey(sender.UniqueId))
                {
                    ModdedVersions[sender.UniqueId] = "";
                    BroadcastRoster();
                }
                AdvLogger.LogInfo($"[AdventurePatch] Craft load '{craftName}' requested by {sender?.DisplayName ?? "a player"} (blueprint data {((blueprintJson != null) ? blueprintJson.Length : 0)} chars)");
                SpawnWaveMode.HostTryLoadCraftFromJson(blueprintJson, craftName);
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to handle craft load request: {ex.Message}");
            }
        }

        /// <summary>Client: ask the host to run the wave repair for everyone.</summary>
        public static void RequestWaveRepairFromHost()
        {
            try
            {
                if (!Net.IsClient) return;
                EnsureRegistered();
                if (!IsRegistered) return;
                _identity.RPCMimic(nameof(AP_RpcListener.AP_Server_RequestWaveRepair), RPCMimicMode.Server);
                AdvLogger.LogInfo("[AdventurePatch] Requested a wave repair from the host");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to request wave repair from host: {ex.Message}");
            }
        }

        /// <summary>Host: tell modded clients which constructs were repaired at wave end so they can repair their copies too.</summary>
        public static void SendWaveRepairToClients(List<uint> repairedConstructIds)
        {
            try
            {
                if (!Net.IsServer || repairedConstructIds == null || repairedConstructIds.Count == 0) return;
                EnsureRegistered();
                if (!IsRegistered) return;
                string json = JsonConvert.SerializeObject(repairedConstructIds, Formatting.None);
                _identity.RPCMimic(nameof(AP_RpcListener.AP_Client_DoWaveRepair), RPCMimicMode.Others, json);
                AdvLogger.LogInfo($"[AdventurePatch] Sent wave repair for {repairedConstructIds.Count} construct(s) to modded clients");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to send wave repair: {ex.Message}");
            }
        }

        /// <summary>Host: tell modded clients which constructs had their weapons reloaded at wave end so they can reload their copies too.</summary>
        public static void SendWaveReloadToClients(List<uint> reloadedConstructIds)
        {
            try
            {
                if (!Net.IsServer || reloadedConstructIds == null || reloadedConstructIds.Count == 0) return;
                EnsureRegistered();
                if (!IsRegistered) return;
                string json = JsonConvert.SerializeObject(reloadedConstructIds, Formatting.None);
                _identity.RPCMimic(nameof(AP_RpcListener.AP_Client_DoWaveReload), RPCMimicMode.Others, json);
                AdvLogger.LogInfo($"[AdventurePatch] Sent weapon reload for {reloadedConstructIds.Count} construct(s) to modded clients");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to send weapon reload: {ex.Message}");
            }
        }

        /// <summary>
        /// Host: deliver a HUD notification to every connected client. Modded clients receive the full
        /// notification (hash, message and real duration) over the mod's own RPC; vanilla clients get
        /// the vanilla HUD info message, which always lasts 4.5 seconds.
        /// </summary>
        public static void SendNotification(int hash, string message, float duration)
        {
            try
            {
                if (!Net.IsServer || string.IsNullOrEmpty(message)) return;
                bool ensured = false;
                INetworkIdentity vanillaIdentity = null;
                foreach (var connection in GetOtherPlayers())
                {
                    if (ModdedVersions.ContainsKey(connection.UniqueId))
                    {
                        if (!ensured)
                        {
                            EnsureRegistered();
                            if (!IsRegistered) return;
                            ensured = true;
                        }
                        NetSys.System.SendMessageFromHostToOnePlayer(_identity,
                            nameof(AP_RpcListener.AP_Client_ReceiveNotification), connection, hash, message, duration);
                    }
                    else
                    {
                        // Vanilla fallback: a client without the mod only understands the vanilla HUD
                        // message (fixed 4.5s duration, message string only).
                        if (vanillaIdentity == null)
                            vanillaIdentity = NetSys.System.NetworkIdentities.MakeOrGetUniqueIdentity(0u);
                        if (vanillaIdentity != null)
                            NetSys.System.SendMessageFromHostToOnePlayer(vanillaIdentity,
                                "Client_SendHUDInfoMessage", connection, message);
                    }
                }
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to send notification: {ex.Message}");
            }
        }

        /// <summary>Host: send the wave progress bar state and label to modded clients.</summary>
        public static void SendWaveProgressToClients(bool active, int percentComplete, int waveNumber, string detail)
        {
            try
            {
                if (!Net.IsServer) return;
                EnsureRegistered();
                if (!IsRegistered) return;
                foreach (var connection in GetOtherPlayers())
                {
                    if (!ModdedVersions.ContainsKey(connection.UniqueId)) continue;
                    NetSys.System.SendMessageFromHostToOnePlayer(_identity,
                        nameof(AP_RpcListener.AP_Client_ReceiveWaveProgress), connection,
                        active, percentComplete, waveNumber, detail ?? "");
                }
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to send wave progress: {ex.Message}");
            }
        }

        /// <summary>Host: show/hide the pre-defeat screen on modded clients.</summary>
        public static void SendPreDefeatToClients(bool active, float difficulty, bool isEscalation, string note)
        {
            try
            {
                if (!Net.IsServer) return;
                EnsureRegistered();
                if (!IsRegistered) return;
                foreach (var connection in GetOtherPlayers())
                {
                    if (!ModdedVersions.ContainsKey(connection.UniqueId)) continue;
                    NetSys.System.SendMessageFromHostToOnePlayer(_identity,
                        nameof(AP_RpcListener.AP_Client_ReceivePreDefeat), connection,
                        active, difficulty, isEscalation, note ?? "");
                }
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to send pre-defeat state: {ex.Message}");
            }
        }

        /// <summary>
        /// Host: send a vanilla HUD notification only to players without the mod. Modded players
        /// receive the HUD progress bar instead, so they are skipped here.
        /// </summary>
        public static void SendNotificationToVanillaClientsOnly(string message)
        {
            try
            {
                if (!Net.IsServer || string.IsNullOrEmpty(message)) return;
                INetworkIdentity vanillaIdentity = null;
                foreach (var connection in GetOtherPlayers())
                {
                    if (ModdedVersions.ContainsKey(connection.UniqueId)) continue;
                    if (vanillaIdentity == null)
                        vanillaIdentity = NetSys.System.NetworkIdentities.MakeOrGetUniqueIdentity(0u);
                    if (vanillaIdentity != null)
                        NetSys.System.SendMessageFromHostToOnePlayer(vanillaIdentity,
                            "Client_SendHUDInfoMessage", connection, message);
                }
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to send vanilla-only notification: {ex.Message}");
            }
        }

        // ---- Player status ribbon ----

        /// <summary>Text for the status ribbon at the top of the mod options screen.</summary>
        public static string GetRibbonText()
        {
            try
            {
                string prefix = $"AdventurePatch {LocalModVersion}";
                if (!Net.IsConnected) return $"{prefix} | single player session";
                if (Net.IsServer) return RenderRoster(BuildRoster());
                if (_lastReceivedRoster != null) return RenderRoster(_lastReceivedRoster);
                return $"{prefix} | connected, waiting for session info";
            }
            catch
            {
                return $"AdventurePatch {LocalModVersion}";
            }
        }

        private static List<AP_PlayerStatus> BuildRoster()
        {
            List<AP_PlayerStatus> roster = new List<AP_PlayerStatus>();
            var collection = NetSys.GetConnections<ClientData>()?.ConnectionData;
            if (collection == null) return roster;

            var self = collection.MyNetworkPlayer;
            if (self != null)
            {
                roster.Add(new AP_PlayerStatus
                {
                    UniqueId = self.UniqueId,
                    Name = self.DisplayName,
                    HasMod = true,
                    Version = LocalModVersion,
                    IsHost = true
                });
            }
            foreach (var connection in GetOtherPlayers())
            {
                string version;
                bool hasMod = ModdedVersions.TryGetValue(connection.UniqueId, out version);
                roster.Add(new AP_PlayerStatus
                {
                    UniqueId = connection.UniqueId,
                    Name = connection.DisplayName,
                    HasMod = hasMod,
                    Version = version ?? ""
                });
            }
            return roster;
        }

        private static string RenderRoster(List<AP_PlayerStatus> roster)
        {
            StringBuilder ribbon = new StringBuilder();
            ribbon.Append($"AdventurePatch {LocalModVersion}");
            uint selfId;
            bool hasSelf = TryGetSelfUniqueId(out selfId);
            int others = 0, withMod = 0, sameVersion = 0;
            foreach (AP_PlayerStatus player in roster)
            {
                if (hasSelf && player.UniqueId == selfId) continue;
                others++;
                ribbon.Append(" | ").Append(player.Name);
                if (player.IsHost) ribbon.Append(" (host)");
                ribbon.Append(": ");
                if (player.HasMod)
                {
                    withMod++;
                    bool sameVersionAsLocal = player.Version == LocalModVersion;
                    if (sameVersionAsLocal) sameVersion++;
                    ribbon.Append("mod ").Append(player.Version);
                    if (!sameVersionAsLocal) ribbon.Append(" (different version)");
                }
                else
                {
                    ribbon.Append("no mod");
                }
            }
            if (others > 0)
            {
                ribbon.Append($" || {withMod}/{others} with the mod, {sameVersion} matching version");
            }
            else
            {
                ribbon.Append(" | no other players");
            }
            return ribbon.ToString();
        }

        private static bool TryGetSelfUniqueId(out uint uniqueId)
        {
            uniqueId = 0;
            var self = NetSys.GetConnections<ClientData>()?.ConnectionData?.MyNetworkPlayer;
            if (self == null) return false;
            uniqueId = self.UniqueId;
            return true;
        }

        private static void BroadcastRoster()
        {
            try
            {
                if (!Net.IsServer || !IsRegistered) return;
                string json = JsonConvert.SerializeObject(BuildRoster(), Formatting.None);
                if (json == _lastRosterJson) return;
                _lastRosterJson = json;
                _identity.RPCMimic(nameof(AP_RpcListener.AP_Client_ReceivePlayerStatus), RPCMimicMode.Others, json);
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to broadcast player status: {ex.Message}");
            }
        }

        // ---- Receiving ----

        internal static void HandleClientAnnounce(string modVersion, MessageInfo info)
        {
            if (!Net.IsServer) return;
            var sender = info?.Sender;
            if (sender == null) return;
            bool isNew = !ModdedVersions.ContainsKey(sender.UniqueId);
            ModdedVersions[sender.UniqueId] = modVersion;
            if (isNew)
            {
                AdvLogger.LogInfo($"[AdventurePatch] A player announced AdventurePatch {modVersion} ({ModdedVersions.Count} modded players total)");
            }
            // Their listener definitely exists now, so a targeted push cannot be dropped.
            SendSettingsToSpecificPlayer(sender);
            BroadcastRoster();
        }

        internal static void ApplyRosterFromHost(string rosterJson, MessageInfo info)
        {
            if (Net.IsServer) return;
            try
            {
                _lastReceivedRoster = JsonConvert.DeserializeObject<List<AP_PlayerStatus>>(rosterJson);
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to read the player status roster: {ex.Message}");
            }
        }

        internal static void ApplyWaveRepairFromHost(string constructIdsJson, MessageInfo info)
        {
            if (Net.IsServer) return;
            try
            {
                List<uint> ids = JsonConvert.DeserializeObject<List<uint>>(constructIdsJson);
                if (ids == null || ids.Count == 0) return;
                SpawnWaveMode.RepairConstructsByIds(ids);
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to apply wave repair from host: {ex.Message}");
            }
        }

        internal static void ApplyWaveReloadFromHost(string constructIdsJson, MessageInfo info)
        {
            if (Net.IsServer) return;
            try
            {
                List<uint> ids = JsonConvert.DeserializeObject<List<uint>>(constructIdsJson);
                if (ids == null || ids.Count == 0) return;
                SpawnWaveMode.ReloadConstructsByIds(ids);
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to apply weapon reload from host: {ex.Message}");
            }
        }

        internal static void ApplyNotificationFromHost(int hash, string message, float duration)
        {
            if (Net.IsServer) return;
            try
            {
                if (string.IsNullOrEmpty(message)) return;
                NetworkedInfoStore.Show(hash, message, duration);
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to apply notification from host: {ex.Message}");
            }
        }

        internal static void ApplyWaveProgressFromHost(bool active, int percentComplete, int waveNumber, string detail)
        {
            if (Net.IsServer) return;
            WaveProgressBar.ApplyFromHost(active, percentComplete, waveNumber, detail);
        }

        internal static void ApplyPreDefeatFromHost(bool active, float difficulty, bool isEscalation, string note)
        {
            if (Net.IsServer) return;
            if (active) WavePreDefeatScreen.Show(difficulty, isEscalation, note);
            else WavePreDefeatScreen.Clear();
        }

        internal static void HandleClientWaveRepairRequest(MessageInfo info)
        {
            if (!Net.IsServer) return;
            try
            {
                var sender = info?.Sender;
                if (sender != null && !ModdedVersions.ContainsKey(sender.UniqueId))
                {
                    // The RPC was matched on our shared mod identity, so the sender definitely runs the
                    // mod even if their announce has not been processed yet.
                    ModdedVersions[sender.UniqueId] = "";
                    BroadcastRoster();
                }
                AdvLogger.LogInfo($"[AdventurePatch] Wave repair requested by {sender?.DisplayName ?? "a player"}");
                SpawnWaveMode.RunHostWaveRepair();
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to handle a wave repair request: {ex.Message}");
            }
        }

        internal static void HandleClientSettingsChange(string settingsDiffJson, MessageInfo info)
        {
            if (!Net.IsServer) return;
            var sender = info?.Sender;
            var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
            if (sender == null || config == null) return;
            try
            {
                if (config.childLock)
                {
                    // Child lock is active: reject the change and push the current settings back
                    // so the requesting client reverts to the host's state.
                    AdvLogger.LogInfo("[AdventurePatch] Rejected a settings change from a player (child lock active)");
                    SendSettingsToSpecificPlayer(sender);
                    return;
                }

                JObject diff = JObject.Parse(settingsDiffJson);
                // Start from the host's current settings so nothing the client did not explicitly
                // change (including host-side runtime values) is overwritten.
                AdventureSaveData merged = AdventureSaveData.FromConfig(config);
                int applied = 0;
                foreach (JProperty property in diff.Properties())
                {
                    // Game state and the child lock itself are host-only and never changeable by clients.
                    if (property.Name == nameof(AdventureSaveData.CurrentWaveNumber)) continue;
                    if (property.Name == nameof(AdventureSaveData.childLock)) continue;
                    PropertyInfo target = typeof(AdventureSaveData).GetProperty(property.Name);
                    if (target == null || !target.CanWrite) continue;
                    object value = property.Value.ToObject(target.PropertyType);
                    target.SetValue(merged, value);
                    applied++;
                }
                if (applied == 0) return;

                merged.CurrentWaveNumber = SpawnWaveMode.getWaveCount();
                merged.ApplyToConfig(config);
                AdventureModeProgression_RunAdventureMode_Patch.updateSettings();
                EnemyDropManager.ApplyEnemyDropSettings();
                AdvLogger.LogInfo($"[AdventurePatch] Applied {applied} settings change(s) requested by a player");
                SendSettingsToClients();
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to apply a player's settings change: {ex.Message}");
                SendSettingsToSpecificPlayer(sender);
            }
        }

        internal static void ApplySettingsFromHost(string settingsJson, MessageInfo info)
        {
            if (Net.IsServer) return; // only clients apply host settings
            try
            {
                var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
                if (config == null) return;

                string currentJson = JsonConvert.SerializeObject(AdventureSaveData.FromConfig(config), Formatting.None);
                bool changed = currentJson != settingsJson;

                if (changed)
                {
                    var data = JsonConvert.DeserializeObject<AdventureSaveData>(settingsJson);
                    if (data == null) return;

                    if (!_hasLocalSettingsBackup)
                    {
                        _localSettingsBackup = AdventureSaveData.FromConfig(config);
                        _hasLocalSettingsBackup = true;
                    }

                    data.ApplyToConfig(config);
                    AdventureModeProgression_RunAdventureMode_Patch.updateSettings();
                    EnemyDropManager.ApplyEnemyDropSettings();
                    AP_Ui.Instance?.TriggerScreenRebuild();
                    InfoStore.Add("AdventurePatchSynced".GetHashCode(), "AdventurePatch: host settings applied");
                    AdvLogger.LogInfo("[AdventurePatch] Applied settings received from host");
                }

                // Always remember the host state, even when nothing changed: this is the baseline
                // for detecting local edits (and for the child lock revert).
                _lastSyncedSettingsJson = settingsJson;
                _receivedHostSettings = true;
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to apply synced settings: {ex.Message}");
            }
        }

        internal static void ApplyGameConstantsFromHost(string constantsJson, MessageInfo info)
        {
            if (Net.IsServer) return;
            try
            {
                var constants = JsonConvert.DeserializeObject<Dictionary<string, float>>(constantsJson);
                if (constants == null) return;
                int applied = 0;
                foreach (FieldInfo field in GetSyncableConstantFields())
                {
                    if (constants.TryGetValue(field.Name, out float value))
                    {
                        field.SetValue(null, value);
                        applied++;
                    }
                }
                AdvLogger.LogInfo($"[AdventurePatch] Applied {applied} game constants received from host");
                InfoStore.Add("AdventurePatch: host game constants applied".GetHashCode(), "AdventurePatch: host game constants applied");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to apply synced game constants: {ex.Message}");
            }
        }

        internal static void ApplyWarpDifficultyFromHost(float difficulty, MessageInfo info)
        {
            if (Net.IsServer) return;
            try
            {
                var adventure = InstanceSpecification.i?.Adventure;
                if (adventure == null) return;
                adventure.WarpPlaneDifficulty = difficulty;
                AdvLogger.LogInfo($"[AdventurePatch] Warp plane difficulty synced from host: {difficulty}");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to apply synced warp difficulty: {ex.Message}");
            }
        }

        private static void RestoreLocalSettings()
        {
            if (!_hasLocalSettingsBackup || _localSettingsBackup == null) return;
            try
            {
                var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
                if (config != null)
                {
                    _localSettingsBackup.ApplyToConfig(config);
                    AdventureModeProgression_RunAdventureMode_Patch.updateSettings();
                    EnemyDropManager.ApplyEnemyDropSettings();
                    AdvLogger.LogInfo("[AdventurePatch] Restored local settings after multiplayer session");
                }
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to restore local settings: {ex.Message}");
            }
            finally
            {
                _hasLocalSettingsBackup = false;
                _localSettingsBackup = null;
            }
        }

        // ---- Game constants helpers ----

        private static Dictionary<string, float> CollectGameConstants()
        {
            Dictionary<string, float> constants = new Dictionary<string, float>();
            foreach (FieldInfo field in GetSyncableConstantFields())
            {
                constants[field.Name] = (float)field.GetValue(null);
            }
            return constants;
        }

        private static IEnumerable<FieldInfo> GetSyncableConstantFields()
        {
            // Only public static mutable float fields of GameConstants; const/readonly and
            // properties are skipped on purpose (they cannot be written via reflection).
            return typeof(GameConstants)
                .GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(f => f.FieldType == typeof(float) && !f.IsLiteral && !f.IsInitOnly);
        }
    }
}
