using Assets.Scripts.Persistence;
using BrilliantSkies.Core;
using BrilliantSkies.Core.Logger;
using BrilliantSkies.Ftd.Modes.MainMenu.Ui;
using BrilliantSkies.Ftd.Persistence.PlanetFileSaving;
using BrilliantSkies.Ftd.Planets;
using BrilliantSkies.Ftd.Planets.Instances;
using BrilliantSkies.PlayerProfiles;
using BrilliantSkies.Ui.Special.PopUps;
using HarmonyLib;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace AdventurePatch
{
    public class HeaderInfo
    {
        public int Id { get; set; }
    }

    public class AdventureSaveData
    {
        // Mirror all properties from AP_MConfig.InternalData
        public int AdventureBellDelay { get; set; } = 60;
        public bool EnemySpawnDistancePatch { get; set; } = true;
        public float SpawnBonusDistance { get; set; } = 500f;
        public float MinimumSpawnrange { get; set; } = 2000f;
        public bool ResourceZoneDiffScaling { get; set; } = true;
        public int ResourceZoneClampedDrainTime { get; set; } = 900;
        public int ResourceZoneBaseMaterial { get; set; } = 30000;
        public float BonusMaterialPerDifficultyLevel { get; set; } = 500f;
        public bool SpawnFortress { get; set; } = false;
        public bool IgnoreAltitude { get; set; } = true;
        public bool BlockRandomSpawns { get; set; } = false;
        public bool OverrideSpawnDifficulty { get; set; } = false;
        public int SpawnDifficulty { get; set; } = 0;
        public bool AllowSandboxing { get; set; } = false;
        public bool ForceEnemySpawns { get; set; } = false;
        public uint EnemySpawnDelay { get; set; } = 60;
        public uint MaxEnemyVolume { get; set; } = 30000;
        public uint MaxEnemyCount { get; set; } = 30;
        public bool EnableCustomEncounters { get; set; } = false;
        public uint CustomEncounterSpawnChance { get; set; } = 20;
        public bool IgnoreHeartstone { get; set; } = true;
        public bool enemyMiscSettingsEnabled { get; set; } = true;
        public bool AllowFreeze { get; set; } = true;
        public bool PreventDamage { get; set; } = true;
        public bool AllowEnemySpawnUI { get; set; } = false;
        public float EnemyDropPercentage { get; set; } = 10f;
        public float SpawnDelay { get; set; } = 2f;
        public float GracePeriod { get; set; } = 600f;
        public float SpawnTimeout { get; set; } = 600f;
        public bool AdjustWincon { get; set; } = true;
        public bool MaterialScaling { get; set; } = false;
        public int ScalingOffset { get; set; } = -5;

        // Wave mode settings
        public bool waveMode { get; set; } = false;
        public bool challengeMode { get; set; } = false;
        public float waveDuration { get; set; } = 360f;
        public float waveNextWaveDelay { get; set; } = 1200f;
        public float waveRangeWidthReduction { get; set; } = 0.04f;
        public string waveDifficultyPreset { get; set; } = "medium";
        public bool waveKillQuota { get; set; } = false;
        public bool waveEscalationMode { get; set; } = false;
        public int waveDifficultyIncreasePerWave { get; set; } = 5;
        public int waveEnemyQuota { get; set; } = 10;
        public float killQuotaCostReduction { get; set; } = 6f;
        public float killQuotaKillRepairPercent { get; set; } = 10f;
        public int difficultyLevel { get; set; } = 5;
        public bool autoIncreaseDifficulty { get; set; } = false;
        public float autoIncreaseTime { get; set; } = 30f;
        public int autoIncreaseAmount { get; set; } = 5;
        public bool childLock { get; set; } = true;
        public bool disableTeleportLimits { get; set; } = false;
        public int bonusStartingMaterial { get; set; } = 0;
        public string waveStartingCraft { get; set; } = "";
        public float adventureStartingDifficulty { get; set; } = 1f;
        public bool spawnDangerousEnemiesFar { get; set; } = true;
        public bool showDebugPanel { get; set; } = false;
        public List<string> usedBossDesigns { get; set; } = new List<string>();

        // Wave runtime state - just the current wave number
        public int CurrentWaveNumber { get; set; } = 0;

        private static readonly PropertyInfo[] SaveProperties =
            typeof(AdventureSaveData).GetProperties(BindingFlags.Public | BindingFlags.Instance);

        private static readonly Dictionary<string, PropertyInfo> ConfigProperties =
            typeof(AP_MConfig).GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanRead && p.CanWrite)
                .ToDictionary(p => p.Name);

        /// <summary>Persists the current adventure's mod data immediately (used when the boss blacklist changes).</summary>
        public static void SaveCurrentModData(AP_MConfig config)
        {
            try
            {
                var instance = InstanceSpecification.i;
                var planetFile = Planet.i?.File;
                if (instance == null || planetFile == null || config == null) return;
                if (instance.Header == null || !instance.Header.IsAdventure) return;
                int slot = instance.Header.Id != null ? instance.Header.Id.Id : 0;
                AdventureSaveManager.SaveModData(planetFile, slot, slot, config);
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to save current mod data: {ex.Message}");
            }
        }

        // Convert from AP_MConfig to save data (mirrors all matching properties automatically)
        public static AdventureSaveData FromConfig(AP_MConfig config)
        {
            AdventureSaveData data = new AdventureSaveData();
            data.CopyConfigValues(config);
            data.CurrentWaveNumber = SpawnWaveMode.getWaveCount();
            return data;
        }

        private void CopyConfigValues(AP_MConfig config)
        {
            if (config == null) return;
            foreach (PropertyInfo saveProp in SaveProperties)
            {
                if (!saveProp.CanWrite || saveProp.Name == nameof(CurrentWaveNumber)) continue;
                PropertyInfo configProp;
                if (!ConfigProperties.TryGetValue(saveProp.Name, out configProp)) continue;
                if (configProp.PropertyType != saveProp.PropertyType) continue;
                saveProp.SetValue(this, configProp.GetValue(config));
            }
        }

        public void ApplyToConfig(AP_MConfig config)
        {
            if (config == null) return;
            foreach (PropertyInfo saveProp in SaveProperties)
            {
                if (!saveProp.CanRead || saveProp.Name == nameof(CurrentWaveNumber)) continue;
                PropertyInfo configProp;
                if (!ConfigProperties.TryGetValue(saveProp.Name, out configProp)) continue;
                if (configProp.PropertyType != saveProp.PropertyType) continue;
                configProp.SetValue(config, saveProp.GetValue(this));
            }
            AdvLogger.LogInfo("Restored settings, trying to restore wave number now.");
            SpawnWaveMode.setWaveCount(this.CurrentWaveNumber);
        }
    }

    // Helper class for save/load operations
    public static class AdventureSaveManager
    {
        private static AdventureSaveData _backupSettings;
        private static bool _hasBackup = false;

        // Save current config to file
        public static void SaveModData(PlanetFile planetFile, int slot, int adventureId, AP_MConfig config)
        {
            try
            {
                string saveFolder = planetFile.GetSaveSlotFolder(slot, SaveFileType.Adventure).FullName;
                string modDataFolder = Path.Combine(saveFolder, "ModData");

                if (!Directory.Exists(modDataFolder))
                {
                    Directory.CreateDirectory(modDataFolder);
                }

                var saveData = AdventureSaveData.FromConfig(config);
                string json = JsonConvert.SerializeObject(saveData, Formatting.Indented);
                string savePath = Path.Combine(modDataFolder, $"AdventurePatch_{adventureId}.json");

                File.WriteAllText(savePath, json, Encoding.UTF8);
                AdvLogger.LogInfo($"[AdventurePatch] Saved mod settings for adventure {adventureId}");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to save: {ex.Message}");
            }
        }

        // Load settings from file if they exist
        public static void LoadModDataIfExists(PlanetFile planetFile, int slot, int adventureId, AP_MConfig config)
        {
            try
            {
                string saveFolder = planetFile.GetSaveSlotFolder(slot, SaveFileType.Adventure).FullName;
                string modDataPath = Path.Combine(saveFolder, "ModData", $"AdventurePatch_{adventureId}.json");

                if (File.Exists(modDataPath))
                {
                    // Backup current settings before loading
                    _backupSettings = AdventureSaveData.FromConfig(config);
                    _hasBackup = true;

                    // Load and apply saved settings
                    string json = File.ReadAllText(modDataPath, Encoding.UTF8);
                    var saveData = JsonConvert.DeserializeObject<AdventureSaveData>(json);

                    if (saveData != null)
                    {
                        // Loading a save that was written during wave mode: remember the current
                        // (pre-load) settings first, so leaving wave mode later restores the user's
                        // own values instead of the wave-mode overrides stored in the save.
                        if (saveData.waveMode) SpawnWaveMode.SnapshotWaveSettingsIfNeeded();

                        saveData.ApplyToConfig(config);
                        AdvLogger.LogInfo($"[AdventurePatch] Loaded settings for adventure {adventureId}");

                        // The host's settings just changed to this adventure's values; pass them on to
                        // modded clients so everyone plays with the same configuration.
                        if (Net.IsServer)
                        {
                            AP_SyncRpc.SendSettingsToClients();
                        }

                        // Notify user that settings were loaded
                        //GuiPopUp.Instance.Add(new PopupInfo(
                        //    "AdventurePatch Settings Loaded",
                        //    "Mod settings have been loaded for this adventure."
                        //));
                    }
                }
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to load: {ex.Message}");
            }
        }

        // Restore backup settings (call when returning to main menu)
        public static void RestoreBackupSettings(AP_MConfig config)
        {
            if (_hasBackup && _backupSettings != null)
            {
                _backupSettings.ApplyToConfig(config);
                _hasBackup = false;
                _backupSettings = null;
                AdvLogger.LogInfo("[AdventurePatch] Restored backup settings on main menu return");
            }
        }
    }

    // Save patch - works when player manually saves
    [HarmonyPatch(typeof(BrilliantSkies.Ftd.Modes.MainMenu.Ui.MainMenu))]
    [HarmonyPatch("SaveAdventure")]
    public class SaveAdventurePatch
    {
        static void Postfix()
        {
            try
            {
                var instance = InstanceSpecification.i;
                if (instance == null || !instance.Header.IsAdventure) return;

                int slot = instance.Header.Id.Id;
                int adventureId = instance.Header.Id.Id;

                var planetFile = Planet.i?.File;
                if (planetFile == null) return;

                var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
                if (config == null) return;

                AdventureSaveManager.SaveModData(planetFile, slot, adventureId, config);
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Save failed: {ex.Message}");
            }
        }
    }

    // Patch TryOpenSaveSlot: the game loads adventures directly through it (LoadGameOptions calls
    // TryOpenSaveSlot rather than the OpenSaveSlot wrapper, so patching OpenSaveSlot never fired).
    [HarmonyPatch(typeof(PlanetFileSaveLoad))]
    [HarmonyPatch("TryOpenSaveSlot")]
    public class LoadAdventurePatch
    {
        static void Postfix(PlanetFile file, int i, SaveFileType type, ref bool __result)
        {
            try
            {
                if (type != SaveFileType.Adventure || !__result) return;

                // After successful load, the instance should be available
                var instance = InstanceSpecification.i;
                if (instance == null || !instance.Header.IsAdventure) return;

                int adventureId = instance.Header.Id.Id;
                var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
                if (config == null) return;

                // Load settings for this adventure - use 'i' as the slot number
                AdventureSaveManager.LoadModDataIfExists(file, i, adventureId, config);
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Load check failed: {ex.Message}");
            }
        }
    }

    // Patch the ReturnToMainMenu method to restore backup settings
    [HarmonyPatch(typeof(BrilliantSkies.Ftd.Modes.MainMenu.Ui.MainMenu))]
    [HarmonyPatch("ReturnToMainMenu")]
    public class ReturnToMainMenuPatch
    {
        static void Prefix()
        {
            try
            {
                var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
                if (config != null)
                {
                    if (config.waveMode) SpawnWaveMode.StopWaveMode();
                    SpawnWaveMode.DiscardWaveSettingsSnapshot();
                    AdventureSaveManager.RestoreBackupSettings(config);
                }
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Backup restore failed: {ex.Message}");
            }
        }
    }

    // Also patch ReturnToMainMenuAsClient and ReturnToMultiplayerLobby for completeness
    [HarmonyPatch(typeof(BrilliantSkies.Ftd.Modes.MainMenu.Ui.MainMenu))]
    [HarmonyPatch("ReturnToMainMenuAsClient")]
    public class ReturnToMainMenuAsClientPatch
    {
        static void Prefix()
        {
            try
            {
                var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
                if (config != null)
                {
                    AdventureSaveManager.RestoreBackupSettings(config);
                }
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Backup restore failed: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(BrilliantSkies.Ftd.Modes.MainMenu.Ui.MainMenu))]
    [HarmonyPatch("ReturnToMultiplayerLobby")]
    public class ReturnToMultiplayerLobbyPatch
    {
        static void Prefix()
        {
            try
            {
                var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
                if (config != null)
                {
                    AdventureSaveManager.RestoreBackupSettings(config);
                }
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Backup restore failed: {ex.Message}");
            }
        }
    }
}
