using BrilliantSkies.Core;
using BrilliantSkies.Core.Id;
using BrilliantSkies.Core.Logger;
using BrilliantSkies.Core.Networking;
using BrilliantSkies.Core.Timing;
using BrilliantSkies.Ftd.Constructs;
using BrilliantSkies.Ftd.Constructs.Modules.All.FireDamage;
using BrilliantSkies.Ftd.Constructs.Modules.Main.Storage;
using BrilliantSkies.Ftd.Multiplayer.NetworkCommunication;
using BrilliantSkies.Ftd.Planets;
using BrilliantSkies.Ftd.Planets.Factions.Designs;
using BrilliantSkies.Ftd.Planets.Instances;
using BrilliantSkies.Ftd.Planets.Instances.Adventure;
using BrilliantSkies.Ftd.Planets.Instances.Factions;
using BrilliantSkies.PlayerProfiles;
using BrilliantSkies.Ui.Special.InfoStore;
using NetInfrastructure;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.Contracts;
using System.IO;
using System.Reflection;
using UnityEngine;
using Random = System.Random;

namespace AdventurePatch
{
    public class SpawnWaveMode : MonoBehaviour
    {
        private static SpawnWaveMode _instance;

   
        private static float waveDuration = 120f;
        private static int maxConcurrentEnemies = 10;
        private static float difficultyFromCost = 0;
        private static float spawnDelay = 20f;
        private static int enemiesKilled = 0;
        private static int enemiesToSpawn = 20;
        private static int enemiesSpawnedThisWave = 0;
        // Kill quota mode wave plan: the enemies for the wave are predetermined at wave start.
        // Holds the remaining (not yet spawned) entries.
        private static List<AdventurePatchUtils.WavePlanEntry> plannedSpawnList;
        // Kill quota win condition is based on the wave's total enemy material budget: the budget is
        // the sum of the planned enemies' costs, computed at wave start. The round is won once the
        // material cost of destroyed enemy craft reaches the required share of that budget.
        private static float waveEnemyBudget = 0f;
        private static float destroyedEnemyCost = 0f;
        private static float requiredDestroyedCost = 0f;
        private static float waveKillFraction = 0.5f;
        // Material cost of each tracked enemy craft, captured when the craft is first tracked.
        private static readonly Dictionary<MainConstruct, float> enemyCraftCosts = new Dictionary<MainConstruct, float>();
        // false = Survive X seconds (hack and slay), true = kill quota mode.
        // Captured from the config when a wave starts so mid-wave changes apply to the next wave.
        private static bool killQuotaMode = false;
        private const float QuotaNotificationInterval = 60f;
        // Out-of-combat timeout: starts after the last enemy of the wave has been spawned and only
        // progresses while no damage is being dealt to any construct.
        private const float QuotaModeNoCombatLimitSeconds = 300f;
        private static float lastQuotaNotificationTime;
        // Set from Block.ApplyDamage (may run on other threads); consumed on the main thread in Update.
        private static volatile bool _combatDamageSeen;
        private static float lastCombatTime;
        // Largest spawn distance used by an enemy spawn in the current wave (for the "too far away" check).
        private static float maxWaveSpawnRange;
        private static int currentWave = 0;
        private static bool isWaveActive = false;
        private static int difficultyLevel = -1;
        public static bool detectedSubmarine = false;
        public static List<string> encounteredEnemies = new List<string>();
        private static float difficultyFactor = 1f;
        private static float waveCompletion = 0f;
        private static float timeInWave = 0f;
        private static float lowRangeMin = 0.25f;
        private static float highRangeMin = 0.15f;
        private static float rangeWidth = 0.2f;
        private static int baseDelay = 12;
        private static int bonusTimePerEnemy = 12;
        private static float doubleSpawnChance = 0f;
        private static WaveType waveType = WaveType.Normal;
        public static ObjectId factionToSpawn = null;
        public int lastMessageTime = -1;
        private static float playerTeamCost;
        private static float effectivePlayerTeamCost;
        private static float minCost;
        private static float maxCost;
        private static string debugRangesText = "";
        private static float lastSpawnedEnemyCost = 0f;
        public static string DebugRangesText => debugRangesText;
        public static float LastSpawnedEnemyCost => lastSpawnedEnemyCost;
        public static float RangeMinCost => minCost;
        public static float RangeMaxCost => maxCost;
        public static float PlayerCraftCost => playerTeamCost;
        public static float EffectivePlayerCraftCost => effectivePlayerTeamCost;
        public static string WaveTypeName => waveType.ToString();

        public static void NotifyEnemySpawnedCost(float cost)
        {
            lastSpawnedEnemyCost = cost;
        }
        private static List<MainConstruct> activeEnemies = new List<MainConstruct>();
        private Coroutine waveCoroutine;
        private static float waveStartTime;
        public static List<int> lastSpawnSegments;

        // Wave mode temporarily overrides several persistent settings (spawn caps, distances,
        // resource zone values, ...). The values from before the first wave are snapshotted here
        // and restored automatically once wave mode is turned off, so nothing leaks into normal
        // gameplay (where e.g. a lowered MaxEnemyCount would silently block natural spawns).
        private class WaveSettingsSnapshot
        {
            public bool ForceEnemySpawns;
            public bool MaterialScaling;
            public bool EnemySpawnDistancePatch;
            public bool OverrideSpawnDifficulty;
            public bool EnableCustomEncounters;
            public bool ResourceZoneDiffScaling;
            public float MinimumSpawnrange;
            public float BonusMaterialPerDifficultyLevel;
            public uint MaxEnemyCount;
            public int ResourceZoneBaseMaterial;
            public int ResourceZoneClampedDrainTime;
        }
        private static WaveSettingsSnapshot _preWaveSettings;

        public static void SnapshotWaveSettingsIfNeeded()
        {
            if (_preWaveSettings != null) return;
            var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
            if (config == null) return;
            _preWaveSettings = new WaveSettingsSnapshot
            {
                ForceEnemySpawns = config.ForceEnemySpawns,
                MaterialScaling = config.MaterialScaling,
                EnemySpawnDistancePatch = config.EnemySpawnDistancePatch,
                OverrideSpawnDifficulty = config.OverrideSpawnDifficulty,
                EnableCustomEncounters = config.EnableCustomEncounters,
                ResourceZoneDiffScaling = config.ResourceZoneDiffScaling,
                MinimumSpawnrange = config.MinimumSpawnrange,
                BonusMaterialPerDifficultyLevel = config.BonusMaterialPerDifficultyLevel,
                MaxEnemyCount = config.MaxEnemyCount,
                ResourceZoneBaseMaterial = config.ResourceZoneBaseMaterial,
                ResourceZoneClampedDrainTime = config.ResourceZoneClampedDrainTime
            };
        }

        /// <summary>Restores the settings wave mode overwrote, once wave mode is no longer active. Cheap no-op otherwise.</summary>
        public static void RestoreWaveSettingsIfExited()
        {
            if (_preWaveSettings == null) return;
            var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
            if (config == null || config.waveMode) return;
            try
            {
                config.ForceEnemySpawns = _preWaveSettings.ForceEnemySpawns;
                config.MaterialScaling = _preWaveSettings.MaterialScaling;
                config.EnemySpawnDistancePatch = _preWaveSettings.EnemySpawnDistancePatch;
                config.OverrideSpawnDifficulty = _preWaveSettings.OverrideSpawnDifficulty;
                config.EnableCustomEncounters = _preWaveSettings.EnableCustomEncounters;
                config.ResourceZoneDiffScaling = _preWaveSettings.ResourceZoneDiffScaling;
                config.MinimumSpawnrange = _preWaveSettings.MinimumSpawnrange;
                config.BonusMaterialPerDifficultyLevel = _preWaveSettings.BonusMaterialPerDifficultyLevel;
                config.MaxEnemyCount = _preWaveSettings.MaxEnemyCount;
                config.ResourceZoneBaseMaterial = _preWaveSettings.ResourceZoneBaseMaterial;
                config.ResourceZoneClampedDrainTime = _preWaveSettings.ResourceZoneClampedDrainTime;
                AdvLogger.LogInfo("[AdventurePatch Wavemode] Wave mode ended: restored the settings it overwrote.");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Failed to restore wave mode settings: {ex.Message}");
            }
            _preWaveSettings = null;
        }

        /// <summary>Forgets the snapshot without restoring (used when leaving a game, so stale values never carry into the next one).</summary>
        public static void DiscardWaveSettingsSnapshot()
        {
            _preWaveSettings = null;
        }
        public enum WaveType
        {
            Normal,
            LargeEnemies,
            SmallEnemies
        }
        public delegate void WaveEventHandler(int waveNumber);
        public static event WaveEventHandler OnWaveStart;
        public static event WaveEventHandler OnWaveComplete;

        // Properties
        public static bool IsWaveActive => _instance != null && isWaveActive;
        public static int CurrentWave => _instance != null ? currentWave : 0;
        public static int EnemiesRemaining => _instance != null ? enemiesToSpawn - enemiesKilled : 0;
        public static float WaveTimeRemaining => _instance != null && isWaveActive ?
            waveDuration - (Time.time - waveStartTime) : 0f;
        /// <summary>Time left until the spawn timer allows the next spawn, or -1 when no spawn is pending.</summary>
        public static float NextSpawnCountdown
        {
            get
            {
                if (!IsWaveActive) return -1f;
                if (AllWaveEnemiesSpawned) return -1f;
                return Mathf.Max(0f, spawnDelay - (Time.time - lastEnemySpawn));
            }
        }
        public static bool AllWaveEnemiesSpawned => IsWaveActive && killQuotaMode
            && (enemiesSpawnedThisWave >= enemiesToSpawn || (plannedSpawnList != null && plannedSpawnList.Count == 0));
        public static bool SpawnBlockedByEnemyCap => IsWaveActive && AdventurePatchUtils.GetEnemyCount() >= maxConcurrentEnemies;
        public static float lastEnemySpawn;
        
        public static SpawnWaveMode Instance
        {
            get
            {
                if (_instance == null)
                {
                    GameObject go = new GameObject("SpawnWaveMode");
                    _instance = go.AddComponent<SpawnWaveMode>();
                    DontDestroyOnLoad(go);
                }
                return _instance;
            }
        }

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }
            _instance = this;
        }

        private void OnDestroy()
        {
            CleanupWave();
        }

        /// <summary>Difficulty factor from the Danger Level: 1 = easiest (1.20), 5 = even (1.00), 10 = hardest (0.75).</summary>
        public static float DifficultyFactorForLevel(int level)
        {
            return 1f + ((5 - level) * 0.05f);
        }

        /// <summary>
        /// Smooth fit for the seconds of wave duration per scheduled enemy based on the effective team
        /// cost (team cost adjusted by the Difficulty Factor). Anchors: 18s baseline (lower bound),
        /// ~30s at 200k, 45s at 400k, 60s at 800k+, smoothly interpolated with a monotone cubic.
        /// </summary>
        public static float SecondsPerEnemy(float effectiveTeamCost)
        {
            const float x0 = 0f, x1 = 200000f, x2 = 400000f, x3 = 800000f;
            const float y0 = 18f, y1 = 30f, y2 = 45f, y3 = 60f;
            if (effectiveTeamCost <= x0) return y0;
            if (effectiveTeamCost >= x3) return y3;

            // Monotone cubic Hermite (PCHIP) slopes; flat ends for the lower bound and the 800k+ cap.
            float d1 = (y1 - y0) / (x1 - x0);
            float d2 = (y2 - y1) / (x2 - x1);
            float d3 = (y3 - y2) / (x3 - x2);
            float m1 = 2f * d1 * d2 / (d1 + d2);
            float h2 = x2 - x1;
            float h3 = x3 - x2;
            float w1 = 2f * h3 + h2;
            float w2 = h3 + 2f * h2;
            float m2 = (w1 + w2) / (w1 / d2 + w2 / d3);

            if (effectiveTeamCost < x1) return Hermite(effectiveTeamCost, x0, y0, x1, y1, 0f, m1);
            if (effectiveTeamCost < x2) return Hermite(effectiveTeamCost, x1, y1, x2, y2, m1, m2);
            return Hermite(effectiveTeamCost, x2, y2, x3, y3, m2, 0f);
        }

        private static float Hermite(float x, float xA, float yA, float xB, float yB, float mA, float mB)
        {
            float h = xB - xA;
            float t = Mathf.Clamp01((x - xA) / h);
            float t2 = t * t;
            float t3 = t2 * t;
            float h00 = 2f * t3 - 3f * t2 + 1f;
            float h10 = t3 - 2f * t2 + t;
            float h01 = -2f * t3 + 3f * t2;
            float h11 = t3 - t2;
            return h00 * yA + h10 * h * mA + h01 * yB + h11 * h * mB;
        }

        /// <summary>
        /// Number of enemies scheduled for a kill quota wave: always 5, plus one per
        /// SecondsPerEnemy(teamCost) of wave duration. The Danger Level is intentionally NOT applied
        /// here: quota mode uses the same enemy cost range scaling as survive mode (1 / difficultyFactor),
        /// so applying the factor to the count as well would make level 10 harder than survive mode.
        /// </summary>
        public static int ComputeQuotaCount(float duration, float teamCost)
        {
            float secondsPerEnemy = SecondsPerEnemy(teamCost);
            int extra = Mathf.Max(0, Mathf.RoundToInt(duration / secondsPerEnemy));
            return 5 + extra;
        }

        /// <summary>
        /// Share of the wave's total enemy material budget that has to be destroyed before the round is
        /// won. Higher difficulty forces a higher percentage: 50% at Danger Level 1 up to 90% at Danger Level 10.
        /// </summary>
        public static float KillFractionForDifficulty(int dangerLevel)
        {
            float t = Mathf.Clamp01((Mathf.Clamp(dangerLevel, 1, 10) - 1) / 9f);
            return Mathf.Lerp(0.5f, 0.9f, t);
        }

        /// <summary>Called from the Block.ApplyDamage hook whenever any block takes damage (thread-safe).</summary>
        public static void NotifyCombatDamage()
        {
            _combatDamageSeen = true;
        }

        /// <summary>Records the spawn distance used for an enemy spawn in the current wave.</summary>
        public static void NotifyEnemySpawnRange(float range)
        {
            if (range > maxWaveSpawnRange) maxWaveSpawnRange = range;
        }

        private void Update()
        {
            if (!isWaveActive) return;

            // Any block damage (any team, any damage type) counts as combat and resets the
            // out-of-combat timeout.
            if (_combatDamageSeen)
            {
                _combatDamageSeen = false;
                lastCombatTime = Time.time;
            }

            List<MainConstruct> deadEnemies = new List<MainConstruct>();
            foreach (var enemy in activeEnemies)
            {
                if (enemy == null) continue;
               
                bool stillExists = false;
                // Check if this enemy is still in the global constructs list
                for (int i = 0; i < StaticConstructablesManager.Constructables.Count; i++)
                {
                    var construct = StaticConstructablesManager.Constructables[i];
                    if (construct == enemy)
                    {
                        stillExists = true;
                        break;
                    }
                }

                if (!stillExists)
                {
                    deadEnemies.Add(enemy);
                }
            }
            // Pick up enemies that appeared after TrackNewestEnemy ran (e.g. async spawn requests
            // in multiplayer), so their destruction is counted as a kill.
            for (int i = 0; i < StaticConstructablesManager.Constructables.Count; i++)
            {
                var construct = StaticConstructablesManager.Constructables[i];
                if (construct != null && construct.GetTeam() != GAME_STATE.MyTeam && !activeEnemies.Contains(construct))
                {
                    TrackEnemy(construct);
                }
            }
            if (!killQuotaMode)
            {
                int waveremain = (int)WaveTimeRemaining;
                int displayTime = (waveremain / 10) * 10 + 10;
                waveCompletion = Mathf.Clamp01((Time.time - waveStartTime) / Mathf.Max(1f, waveDuration));
                if ((waveremain < 30) && (waveremain % 5 == 0) && (lastMessageTime != displayTime))
                {
                    NetworkedInfoStore.Add($"Remaining Wave Time: {displayTime }s",5);
                    lastMessageTime = displayTime;
                } else if (waveremain % 10 == 0 && (lastMessageTime != displayTime))
                {
                    NetworkedInfoStore.Add($"Remaining Wave Time: {displayTime}s",10);
                    lastMessageTime = displayTime;
                }
            }
            else
            {
                waveCompletion = requiredDestroyedCost > 0f ? Mathf.Clamp01(destroyedEnemyCost / requiredDestroyedCost) : 0f;
                // Modded players see the HUD progress bar instead of the notification; vanilla players
                // get the text notification at most once per minute, or immediately on a kill (below).
                if (Time.time - lastQuotaNotificationTime >= QuotaNotificationInterval)
                {
                    lastQuotaNotificationTime = Time.time;
                    NotifyVanillaProgress();
                }
            }
            

            foreach (var deadEnemy in deadEnemies)
            {
                activeEnemies.Remove(deadEnemy);
                float killedCost;
                if (enemyCraftCosts.TryGetValue(deadEnemy, out killedCost))
                {
                    enemyCraftCosts.Remove(deadEnemy);
                    destroyedEnemyCost += killedCost;
                }
                enemiesKilled++;
                lastCombatTime = Time.time;
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Enemy destroyed! {deadEnemy.GetName()} (cost {killedCost:F0}, destroyed budget {destroyedEnemyCost:F0}/{waveEnemyBudget:F0})");
            }
            if (killQuotaMode && deadEnemies.Count > 0)
            {
                // A destroyed enemy triggers the progress notification immediately.
                lastQuotaNotificationTime = Time.time;
                NotifyVanillaProgress();
            }
            if (killQuotaMode)
            {
                // Update (and on the server broadcast) the HUD progress bar state.
                WaveProgressBar.SetHostState(true, GetWinProgressPercent(), currentWave);
            }
            if (!killQuotaMode && enemiesKilled % 5 == 0 && enemiesKilled > 0)
            {
                NetworkedInfoStore.Add($"{enemiesKilled} enemies defeated! Waveprogress: {(int)(waveCompletion*100)}%", 2f);
            }
            checkSubmarine();
            int enemyCount = AdventurePatchUtils.GetEnemyCount();
            float t = Mathf.Clamp01(difficultyFromCost / 100f);
            float difficultyMultiplier = Mathf.Lerp(1f, 2f, t);
            if (enemyCount == 0)
            {
                spawnDelay = 5;
            } else
            {
                spawnDelay = (baseDelay + bonusTimePerEnemy * enemyCount * (float)Math.Sqrt(enemyCount)) * difficultyMultiplier * (float)Math.Sqrt(difficultyFactor);
            }

            timeInWave = (int)(Time.time - waveStartTime);
            if (killQuotaMode)
            {
                // The round is won once the material cost of destroyed enemy craft reaches the required
                // share of the wave's total enemy budget (50% at Danger Level 1 up to 90% at level 10).
                // Unspawned entries of the predetermined wave plan are cut when the round ends.
                if (requiredDestroyedCost > 0f && destroyedEnemyCost >= requiredDestroyedCost)
                {
                    CompleteWave();
                }
                else if (enemiesSpawnedThisWave >= enemiesToSpawn && enemyCount == 0 && Time.time - lastEnemySpawn > 5f)
                {
                    // Fallback: everything spawned and destroyed (the short delay after the last spawn
                    // gives async spawn requests time to appear before an empty field counts).
                    CompleteWave();
                }
                else if (enemiesSpawnedThisWave >= enemiesToSpawn
                         && Time.time - Mathf.Max(lastEnemySpawn, lastCombatTime) >= QuotaModeNoCombatLimitSeconds)
                {
                    // Out-of-combat timeout: starts after the last enemy of the wave was spawned and only
                    // progresses while no damage is being dealt to any construct.
                    NetworkedInfoStore.Add($"Round ended: no combat for {QuotaModeNoCombatLimitSeconds / 60f:0} minutes after the last spawn.", 5f);
                    AdvLogger.LogInfo($"[AdventurePatch Wavemode] Quota wave {currentWave} ended: no combat for {QuotaModeNoCombatLimitSeconds}s after the last spawn.");
                    CompleteWave();
                }
                else if (AreAllEnemiesTooFarFromPlayer())
                {
                    NetworkedInfoStore.Add("Round ended: enemies moved too far away.", 5f);
                    AdvLogger.LogInfo($"[AdventurePatch Wavemode] Quota wave {currentWave} ended because all enemies are further than 2x spawn range away.");
                    CompleteWave();
                }
            }
            else if (timeInWave >= waveDuration)
            {
                CompleteWave();
            }
        }

        /// <summary>True when there is at least one living enemy and every living enemy is further than 2x the spawn range from the player.</summary>
        private static bool AreAllEnemiesTooFarFromPlayer()
        {
            try
            {
                // Only judge enemy positions once the whole wave has spawned in; before that later spawns are still pending.
                if (enemiesSpawnedThisWave < enemiesToSpawn) return false;
                // Give async spawn requests time to appear and settle before judging distances.
                if (Time.time - lastEnemySpawn < 5f) return false;
                var adventure = InstanceSpecification.i?.Adventure;
                if (adventure == null || adventure.PrimaryForce == null) return false;
                var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
                if (config == null || config.MinimumSpawnrange <= 0f) return false;
                // Use the largest spawn distance actually used this wave so far from the player (a design's
                // engagement range or the fast-craft shift can exceed the configured minimum spawn range).
                float spawnRange = Mathf.Max(maxWaveSpawnRange, config.MinimumSpawnrange);
                float maxDistance = spawnRange * 2f;
                Vector3 playerPosition = adventure.PrimaryForcePosition;
                bool anyEnemy = false;
                for (int i = 0; i < activeEnemies.Count; i++)
                {
                    var enemy = activeEnemies[i];
                    if (enemy == null || enemy.Destroyed) continue;
                    if (enemy.State == enumConstructableState.scrapping) continue;
                    anyEnemy = true;
                    if (Vector3.Distance(enemy.MainThreadPosition, playerPosition) <= maxDistance)
                    {
                        return false;
                    }
                }
                return anyEnemy;
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Enemy distance check failed: {ex.Message}");
                return false;
            }
        }

        // Public API
        public static void StartWaveMode()
        {
            try { 
            
                if (!ProfileManager.Instance.GetModule<AP_MConfig>().waveMode) { return; }
                if (!Net.IsClient) Instance.StartWave();
            } catch
            {
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Unable to start Wavemode");
            }
        }

        public static void StopWaveMode()
        {
            if (_instance != null)
                _instance.StopWave();
        }

        public static void setWaveCount(int waveCount) {
            currentWave = waveCount;
            AdvLogger.LogInfo($"[AdventurePatch Wavemode] Wave count set to: {currentWave}");
        } 
        public static int getWaveCount() {
            AdvLogger.LogInfo("[AdventurePatch Wavemode] Retrieving wave count");
            return currentWave; 
        }
        public static float getDifficultyFactor()
        {
            return difficultyFactor;
        }
        public static void ForceNextWave()
        {
            if (_instance != null && isWaveActive)
                _instance.CompleteWave();
        }
        private void StartWave()
        {
            // Remember the user's settings before wave mode overwrites them (restored when the mode is turned off).
            SnapshotWaveSettingsIfNeeded();

            if (Net.IsClient) return;
            factionToSpawn = null; //clear faction
            detectedSubmarine = false;

            // Create a descriptive quicksave name
            string adventureName = GetAdventureDisplayName();
            string quicksaveName = $"{adventureName}_Wave{currentWave + 1}";
            AdventureQuickSaveSystem.QuickSave(quicksaveName);

            updateSettings();
            if (isWaveActive) return;
            var config = ProfileManager.Instance.GetModule<AP_MConfig>();
            currentWave++;
            enemiesKilled = 0;
            enemiesSpawnedThisWave = 0;
            plannedSpawnList = null;
            waveEnemyBudget = 0f;
            destroyedEnemyCost = 0f;
            requiredDestroyedCost = 0f;
            waveKillFraction = 0.5f;
            enemyCraftCosts.Clear();
            killQuotaMode = config.waveKillQuota;
            activeEnemies.Clear();
            isWaveActive = true;
            waveStartTime = Time.time;
            lastQuotaNotificationTime = Time.time;
            _combatDamageSeen = false;
            lastCombatTime = Time.time;
            maxWaveSpawnRange = 0f;
            chooseWaveEncounter();

            if (killQuotaMode)
            {
                // Quota mode uses the same 1/difficultyFactor enemy cost range scaling as survive mode;
                // the quota count itself depends only on duration and absolute team cost, so level 10
                // is no harder than survive mode level 10.
                float effectiveTeamCost = effectivePlayerTeamCost;
                int quotaRequest = ComputeQuotaCount(waveDuration, effectiveTeamCost);
                plannedSpawnList = AdventurePatchUtils.BuildWaveSpawnPlan(minCost, maxCost, quotaRequest, out int candidateCount);
                if (plannedSpawnList.Count > 0)
                {
                    // The plan is filled to the quota; if the candidate pool is narrower than the
                    // quota it repeats picks instead of shrinking the wave.
                    enemiesToSpawn = plannedSpawnList.Count;
                    // Total budget for the enemies in this wave (cost of every enemy to be spawned),
                    // calculated once at wave start.
                    for (int i = 0; i < plannedSpawnList.Count; i++)
                    {
                        waveEnemyBudget += plannedSpawnList[i].Cost;
                    }
                }
                else
                {
                    // No eligible candidates: fall back to live selection for this wave.
                    plannedSpawnList = null;
                    enemiesToSpawn = quotaRequest;
                    AdvLogger.LogInfo("[AdventurePatch Wavemode] No candidate craft for the wave plan; falling back to live enemy selection.");
                }
                waveKillFraction = KillFractionForDifficulty(config.difficultyLevel);
                requiredDestroyedCost = waveEnemyBudget * waveKillFraction;
                WaveProgressBar.SetHostState(true, 0, currentWave);
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Kill Quota plan: {enemiesToSpawn} scheduled ({candidateCount} candidates, requested {quotaRequest}, team cost {playerTeamCost:F0}, effective {effectiveTeamCost:F0}, {SecondsPerEnemy(effectiveTeamCost):F1}s/enemy), enemy budget {waveEnemyBudget:F0} materials, need {waveKillFraction * 100f:F0}% ({requiredDestroyedCost:F0} materials) destroyed.");
            }
            else
            {
                enemiesToSpawn = 20;
                WaveProgressBar.SetHostState(false, 0, currentWave);
            }
            
            ProfileManager.Instance.GetModule<AP_MConfig>().MaxEnemyCount = (uint)maxConcurrentEnemies;
            if (waveCoroutine != null) StopCoroutine(waveCoroutine);
            waveCoroutine = StartCoroutine(WaveCoroutine());
            OnWaveStart?.Invoke(currentWave);
            if (killQuotaMode)
            {
                int requiredPercent = Mathf.RoundToInt(waveKillFraction * 100f);
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Wave {currentWave} started! Wave mode: Kill Quota mode. {enemiesToSpawn} enemies scheduled, budget {waveEnemyBudget:F0} materials, destroy {requiredPercent}% ({requiredDestroyedCost:F0} materials).");
                NetworkedInfoStore.Add($"Wave {currentWave} Started! Destroy {requiredPercent}% of the enemy forces ({enemiesToSpawn} enemies).", 5f);
            }
            else
            {
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Wave {currentWave} started! Wave mode: Survive {waveDuration}s (hack and slay). Spawn {enemiesToSpawn} enemies over {waveDuration}s");
                NetworkedInfoStore.Add($"Wave {currentWave} Started! Defeat enemies and survive {waveDuration}s", 5f);
            }
        }
        private static void setWaveType() {
            if (waveType == WaveType.Normal)
            {
                lowRangeMin = 0.2f;
                highRangeMin = 0.14f;
                rangeWidth = 0.38f;
                baseDelay = 12;
                bonusTimePerEnemy = 12;
                maxConcurrentEnemies = 10;
            }
            else if (waveType == WaveType.SmallEnemies)
            {
                lowRangeMin = 0.1f;
                highRangeMin = 0.07f;
                rangeWidth = 0.28f;
                baseDelay = 8;
                bonusTimePerEnemy = 6;
                maxConcurrentEnemies = 15;
            } 
            else if (waveType == WaveType.LargeEnemies)
            {
                lowRangeMin = 0.28f;
                highRangeMin = 0.2f;
                rangeWidth = 0.42f;
                baseDelay = 24;
                bonusTimePerEnemy = 24;
                maxConcurrentEnemies = 5;
            }
        }
        private static bool IsPrimeWave(int waveNumber)
        {
            if (waveNumber < 2) return false;
            if (waveNumber % 2 == 0) return waveNumber == 2;
            for (int d = 3; d * d <= waveNumber; d += 2)
            {
                if (waveNumber % d == 0) return false;
            }
            return true;
        }

        /// <summary>
        /// Wave type schedule: prime waves use the fewer/larger-enemy preset (takes precedence, so
        /// wave 2 is a large-enemy wave), other odd waves the small-enemy swarm preset, even waves normal.
        /// </summary>
        private static WaveType DetermineWaveType(int waveNumber)
        {
            if (IsPrimeWave(waveNumber)) return WaveType.LargeEnemies;
            if (waveNumber % 2 != 0) return WaveType.SmallEnemies;
            return WaveType.Normal;
        }

        private static void chooseWaveEncounter()
        {
            effectivePlayerTeamCost = AdventurePatchUtils.CalculatePlayerTeamCost(out int playerCraftCount, out float rawCost);
            playerTeamCost = rawCost;
            waveType = DetermineWaveType(currentWave);
            AdvLogger.LogInfo($"[AdventurePatch Wavemode] Selected wave type: {waveType} (wave {currentWave}), player craft cost: {playerTeamCost:F0} from {playerCraftCount} craft, effective: {effectivePlayerTeamCost:F0}");
            NetworkedInfoStore.Add("Chose wave type: " + waveType);
            setWaveType();
            CalculateRanges();
        }
        private static void CalculateRanges()
        {
            float scaleCost = effectivePlayerTeamCost;
            float difficulty = AdventurePatchUtils.CalculateDifficulty(scaleCost);
            difficultyFromCost = difficulty;
            float costFraction = Mathf.Clamp01(scaleCost / 75000);
            float difficultyFraction  = Mathf.Clamp01(difficulty / 100);
            float doubleSpawnFraction = Mathf.Clamp01(difficulty / 40);

            doubleSpawnChance = Mathf.Lerp(0.6f,1f,doubleSpawnFraction);
            float lowCostFactor = Mathf.Lerp(1.4f, 1f, costFraction);

            float planetFactor = 1f;

            if (Planet.i.File.Header.Name.ToString().ToLower() == "adventure randomizer".ToLower()) 
            {
                AdvLogger.LogInfo("Detected adventure randomiser planet successfully!");
                planetFactor = 0.8f;
            }
            float min = Mathf.Lerp(lowRangeMin, highRangeMin , difficultyFraction);
            float max = Mathf.Lerp(lowRangeMin + rangeWidth, highRangeMin + rangeWidth, difficultyFraction);

            // Same Danger Level scaling as survive mode for both modes: harder levels face costlier
            // enemies (1 / difficultyFactor), easier levels cheaper ones. The quota count does not
            // apply the factor again, so quota mode level 10 is never harder than survive level 10.
            float rangeDifficultyScale = 1f / difficultyFactor;

            if (scaleCost < 75000)
            {
                minCost = Mathf.Lerp(5000f, 20000f, costFraction);
                // Keep the large-enemy preset's lower concurrent cap; otherwise use the early-game cap.
                maxConcurrentEnemies = waveType == WaveType.LargeEnemies ? 5 : 15;
            } else
            {
                // Preserve the per-wave-type concurrent cap chosen in setWaveType (swarm 15, large 5, normal 10).
                if (waveType == WaveType.SmallEnemies) maxConcurrentEnemies = 15;
                else if (waveType == WaveType.LargeEnemies) maxConcurrentEnemies = 5;
                else maxConcurrentEnemies = 10;
                minCost = min * scaleCost * rangeDifficultyScale * lowCostFactor * planetFactor;
            }
            maxCost = max * scaleCost * rangeDifficultyScale * lowCostFactor * planetFactor;
            if (maxCost < 20000) {
                maxCost = Math.Max(minCost * 1.5f, 20000);
            }
            float scaledMin = min * rangeDifficultyScale * lowCostFactor * planetFactor;
            float scaledMax = max * rangeDifficultyScale * lowCostFactor * planetFactor;
            debugRangesText = $"min: {min:F2}/{scaledMin:F2}, max: {max:F2}/{scaledMax:F2}, difficulty: {difficulty:F2}";
            AdvLogger.LogInfo($"[AdventurePatch Wavemode] calculating ranges. min: {min:F2}/{scaledMin:F2}, max: {max:F2}/{scaledMax:F2}, difficulty: {difficulty:F2}, cost: {scaleCost:F2} (raw {playerTeamCost:F2}), range scale: {rangeDifficultyScale:F2}");
        }
        private string GetAdventureDisplayName()
        {
            try
            {
                var instance = InstanceSpecification.i;
                if (instance != null && instance.Header.IsAdventure)
                {
                    // Get the adventure name from the header
                    string adventureName = instance.Header.Name?.ToString() ?? "Adventure";

                    // Strip out the GUID part that looks like " [xxxx-xxxx-xxxx]"
                    int bracketIndex = adventureName.IndexOf('[');
                    if (bracketIndex > 0)
                    {
                        adventureName = adventureName.Substring(0, bracketIndex).Trim();
                    }

                    // Also remove any trailing spaces or special characters
                    adventureName = adventureName.Trim();

                    // Clean the name for filename use (remove invalid characters)
                    char[] invalidChars = Path.GetInvalidFileNameChars();
                    foreach (char c in invalidChars)
                    {
                        adventureName = adventureName.Replace(c.ToString(), "");
                    }

                    // Trim and limit length
                    if (adventureName.Length > 20)
                        adventureName = adventureName.Substring(0, 20);

                    return adventureName;
                }
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] [GetAdventureDisplayName] Error: {ex.Message}");
            }

            return "Adventure";
        }

        private static void PotentiallySpawnEnemy()
        {
            if (killQuotaMode && enemiesSpawnedThisWave >= enemiesToSpawn)
                return;

            if (Time.time - lastEnemySpawn <= spawnDelay)
                return;

            int enemyCount = AdventurePatchUtils.GetEnemyCount();
            if (enemyCount >= maxConcurrentEnemies)
                return;

            float random = UnityEngine.Random.Range(0f, 1f);

            int spawnAmount = 1;

            if (random > doubleSpawnChance)
            {
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Double Spawn! Random/Threshold: {random}/{doubleSpawnChance}");

                if (random > Math.Sqrt(doubleSpawnChance) && enemyCount < 5)
                {
                    AdvLogger.LogInfo($"[AdventurePatch Wavemode] Triple Spawn! Random/Threshold: {random}/{Math.Sqrt(doubleSpawnChance)}");
                    NetworkedInfoStore.Add("spawning three enemies instead of one!");
                    spawnAmount = 3;
                }
                else
                {
                    NetworkedInfoStore.Add("spawning two enemies instead of one!");
                    spawnAmount = 2;
                }
            }
            else
            {
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Random below threshold for double spawn: {random}/{doubleSpawnChance}");
            }

            if (killQuotaMode && plannedSpawnList != null)
            {
                SpawnPlannedEnemies(spawnAmount);
            }
            else
            {
                for (int i = 0; i < spawnAmount; i++)
                {
                    if (killQuotaMode && enemiesSpawnedThisWave >= enemiesToSpawn)
                        break;
                    SpawnEnemy();
                }
            }
        }
        private IEnumerator WaveCoroutine()
        {
            float waveEndTime = Time.time + waveDuration;

            while (isWaveActive)
            {
                // Survive mode ends when the timer runs out (handled in Update). Kill quota mode has no
                // time limit: spawning stops once the whole quota has been spawned and the wave ends
                // when the remaining enemies are gone.
                if (!killQuotaMode && Time.time >= waveEndTime) break;
                PotentiallySpawnEnemy();
                updateSettings();
                yield return new WaitForSeconds(1f);
            }
        }
        private static void ApplyWaveSpawnSettings(AP_MConfig config)
        {
            //Change settings for wave mode
            // NOTE: BlockRandomSpawns must NOT be set here. While wave mode is active,
            // RunAdventureMode (and with it PotentiallySpawnForce) is already fully blocked,
            // so the flag would do nothing except leak into the config and block natural
            // spawns permanently after wave mode is turned off.
            config.ForceEnemySpawns = false;
            config.MaterialScaling = false;
            config.EnemySpawnDistancePatch = true;
            config.OverrideSpawnDifficulty = false;
            config.EnableCustomEncounters = false;

            int activeEnemyCount = AdventurePatchUtils.GetEnemyCount();
            config.MinimumSpawnrange = 2000 + (200 * activeEnemyCount);
            config.MinimumSpawnrange *= (float)Math.Sqrt(difficultyFactor);
        }

        /// <summary>True when both entries refer to the same enemy (same design object or the same name).</summary>
        private static bool IsSameEnemy(WorldSpecificationFactionDesign a, WorldSpecificationFactionDesign b)
        {
            if (a == null || b == null) return false;
            if (ReferenceEquals(a, b)) return true;
            return !string.IsNullOrEmpty(a.Name) && a.Name == b.Name;
        }

        private static bool SpawnPlannedEntry(AdventurePatchUtils.WavePlanEntry entry)
        {
            if (entry == null || entry.Design == null) return false;
            if (Net.IsClient) return false;
            try
            {
                var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
                if (config == null) return false;
                ApplyWaveSpawnSettings(config);
                int activeEnemyCount = AdventurePatchUtils.GetEnemyCount();
                bool spawned = AdventurePatchUtils.SpawnEnemyDesign(entry.Design, minCost, maxCost);
                lastEnemySpawn = Time.time;
                if (!spawned)
                {
                    AdvLogger.LogInfo("[AdventurePatch Wavemode] Planned enemy spawn was blocked or failed; will retry the same planned enemy.");
                    return false;
                }
                if (plannedSpawnList != null) plannedSpawnList.Remove(entry);
                enemiesSpawnedThisWave++;
                TrackNewestEnemy();
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Spawned planned enemy '{entry.Design.Name}' (cost {entry.Cost:F0}, mincost: {minCost}, maxcost: {maxCost}, Wave {currentWave} Difficultyfactor: {difficultyFactor}) {timeInWave}s into the Wave while {activeEnemyCount} enemies were present. Quota spawned: {enemiesSpawnedThisWave}/{enemiesToSpawn}");
                activeEnemyCount = AdventurePatchUtils.GetEnemyCount();
                NetworkedInfoStore.Add($"Spawned an enemy. {activeEnemyCount} out of {maxConcurrentEnemies} are present.");
                return true;
            }
            catch (System.Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Error spawning planned enemy: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Spawns from the predetermined wave plan. A single spawn takes the next entry in the list;
        /// multi spawns (2-3 at once) instead grab the lowest cost remaining entries (in ascending cost
        /// order, never selecting the same enemy twice in one batch) and remove them so the rest of the
        /// list moves up.
        /// </summary>
        private static void SpawnPlannedEnemies(int spawnAmount)
        {
            if (Net.IsClient) return;
            if (plannedSpawnList == null || plannedSpawnList.Count == 0)
            {
                AdvLogger.LogInfo("[AdventurePatch Wavemode] Predetermined wave list exhausted; no more enemies to spawn.");
                return;
            }
            if (spawnAmount <= 1)
            {
                SpawnPlannedEntry(plannedSpawnList[0]);
                return;
            }
            try
            {
                List<AdventurePatchUtils.WavePlanEntry> sorted = new List<AdventurePatchUtils.WavePlanEntry>(plannedSpawnList);
                sorted.Sort((a, b) => a.Cost.CompareTo(b.Cost));
                List<AdventurePatchUtils.WavePlanEntry> chosen = new List<AdventurePatchUtils.WavePlanEntry>();
                foreach (var entry in sorted)
                {
                    if (chosen.Count >= spawnAmount) break;
                    if (enemiesSpawnedThisWave + chosen.Count >= enemiesToSpawn) break;
                    bool duplicate = false;
                    for (int i = 0; i < chosen.Count; i++)
                    {
                        if (IsSameEnemy(chosen[i].Design, entry.Design))
                        {
                            duplicate = true;
                            break;
                        }
                    }
                    if (!duplicate) chosen.Add(entry);
                }
                for (int i = 0; i < chosen.Count; i++)
                {
                    if (enemiesSpawnedThisWave >= enemiesToSpawn) break;
                    if (!SpawnPlannedEntry(chosen[i])) break;
                }
            }
            catch (System.Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Multi-spawn failed: {ex.Message}");
            }
        }

        private static bool SpawnEnemy()
        {
            if (Net.IsClient) return false;
            try
            {
                AdvLogger.LogInfo("[AdventurePatch Wavemode] spawning enemy in wavedefense mode! Spawndelay: " + spawnDelay);
                var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
                if (config == null) return false;

                if (killQuotaMode && plannedSpawnList != null)
                {
                    if (plannedSpawnList.Count == 0)
                    {
                        AdvLogger.LogInfo("[AdventurePatch Wavemode] Predetermined wave list exhausted; no more enemies to spawn.");
                        return false;
                    }
                    return SpawnPlannedEntry(plannedSpawnList[0]);
                }

                ApplyWaveSpawnSettings(config);

                int activeEnemyCount = AdventurePatchUtils.GetEnemyCount();
                AdvLogger.LogInfo("[AdventurePatch Wavemode] starting spawn next");
                //AdventureModeProgression.SpawnAForce();
                bool spawned = AdventurePatchUtils.SpawnEnemyCostRange(minCost, maxCost);
                lastEnemySpawn = Time.time;
                if (!spawned)
                {
                    AdvLogger.LogInfo("[AdventurePatch Wavemode] Spawn attempt produced no enemy (no design in cost range or spawn limit reached); will retry.");
                    return false;
                }
                if (killQuotaMode)
                {
                    enemiesSpawnedThisWave++;
                }
                TrackNewestEnemy();

                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Spawned enemy (mincost: {minCost}, maxcost: {maxCost}, Wave {currentWave} Difficultyfactor: {difficultyFactor}) {timeInWave}s into the Wave while {activeEnemyCount} enemies were present. Quota spawned: {enemiesSpawnedThisWave}/{enemiesToSpawn}");
                activeEnemyCount = AdventurePatchUtils.GetEnemyCount();
                NetworkedInfoStore.Add($"Spawned an enemy. {activeEnemyCount} out of {maxConcurrentEnemies} are present.");
                return true;
            }
            catch (System.Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Error spawning enemy: {ex.Message}");
                return false;
            }
        }

        /// <summary>Material cost of a craft (full blueprint cost including subobjects, unaffected by damage).</summary>
        private static float GetCraftMaterialCost(MainConstruct construct)
        {
            try
            {
                if (construct == null) return 0f;
                var force = construct.GetForce();
                if (force != null && force.Source != null)
                {
                    return force.Source.GetResourceCost(ValueQueryType.IncludeSubObjects).Material;
                }
                return construct.MainBasicsRestricted.GetResourceCost(ValueQueryType.IncludeSubObjects).Material;
            }
            catch
            {
                return 0f;
            }
        }

        /// <summary>Adds an enemy craft to the tracked list and records its material cost for the budget progress.</summary>
        private static void TrackEnemy(MainConstruct construct)
        {
            if (construct == null) return;
            if (activeEnemies.Contains(construct)) return;
            activeEnemies.Add(construct);
            enemyCraftCosts[construct] = GetCraftMaterialCost(construct);
        }

        /// <summary>Progress towards winning the round (0-100): destroyed cost relative to the required threshold.</summary>
        private static int GetWinProgressPercent()
        {
            if (requiredDestroyedCost <= 0f) return 0;
            return Mathf.Clamp(Mathf.FloorToInt(destroyedEnemyCost / requiredDestroyedCost * 100f), 0, 100);
        }

        /// <summary>
        /// Sends the textual progress notification to players without the mod (they have no HUD
        /// progress bar). Modded players and the host see the bar instead and never get this text.
        /// Uses the same completion percentage as the bar.
        /// </summary>
        private static void NotifyVanillaProgress()
        {
            int percent = GetWinProgressPercent();
            NetworkedInfoStore.AddToVanillaClientsOnly($"Wave {currentWave}: {percent}% Complete");
        }

        private static void TrackNewestEnemy()
        {
            for (int i = StaticConstructablesManager.Constructables.Count - 1; i >= 0; i--)
            {
                var construct = StaticConstructablesManager.Constructables[i];
                if (construct != null && construct.GetTeam() != GAME_STATE.MyTeam)
                {
                    if (!activeEnemies.Contains(construct))
                    {
                        TrackEnemy(construct);
                        break;
                    }
                }
            }
        }
        private static void checkSubmarine()
        {
            for (int i = 0; i < StaticConstructablesManager.Constructables.Count; i++)
            {
                var construct = StaticConstructablesManager.Constructables[i];
                if (construct.GetTeam() == GAME_STATE.MyTeam)
                {
                    if(construct.AltitudeOfComAboveMeanSeaLevel < -35)
                    {
                        AdvLogger.LogInfo("[AdventurePatch Wavemode] possibly detected a submarine!" + construct.GetName());
                        detectedSubmarine = true;
                        break;
                    }
                    else
                    {
                        detectedSubmarine = false;
                    }
                }
                else continue;

            }
        }
        public void updateSettings ()
        {
            var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
            if (config != null)
            {
                waveDuration = config.waveDuration;
                if (difficultyLevel != config.difficultyLevel) {
                    difficultyLevel = config.difficultyLevel;
                    difficultyFactor = 1 + ((5 - difficultyLevel) * 0.05f);                        //difficultyfactor > 1 for easier, < 1 for harder; current min/max: 0.75...1.2
                    chooseWaveEncounter(); 
                }
            }
            
        }
        public bool isOngoing ()
        {
            return isWaveActive;
        }
        private void CompleteWave()
        {
            if (!isWaveActive) return;
            if (Net.IsClient) return;
            isWaveActive = false;
            if (waveCoroutine != null) StopCoroutine(waveCoroutine);
            CleanupRemainingEnemies();
            var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
            if (config != null)
            {
                float killfactor = 1f + enemiesKilled * 0.1f;
                float rewardMaterial = 25000 * killfactor + (250 * difficultyFromCost * killfactor);
                rewardMaterial *= difficultyFactor;
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] calculating reward for player. {enemiesKilled} enemies were killed, resulting in a killfactor of {killfactor}. used {difficultyFromCost} as difficulty.");
                //rewardMaterial = rewardMaterial * waveDuration / 300;
                var playerFaction = InstanceSpecification.i?.GetFirstActivePlayerFaction(true);
                if (playerFaction != null)
                {
                    playerFaction.ResourceStore.Material.Quantity += rewardMaterial;
                    if (Net.IsConnected)
                    {
                        InstantComs.GetSingleton().SendRpc(new RpcRequest(delegate (INetworkIdentity n)
                        {
                            ServerOutgoingRpcs.SetResources(n, playerFaction);
                        }));
                    }

                    //NetworkedInfoStore.Add($"Wave reward: {rewardMaterial:F0} materials added!", 3f);
                    AdvLogger.LogInfo($"[AdventurePatch Wavemode] Added {rewardMaterial:F0} materials to player faction");
                }
                else
                {
                    config.ResourceZoneDiffScaling = true;
                    config.BonusMaterialPerDifficultyLevel = 300 * (1f + enemiesKilled * 0.15f);
                    config.ResourceZoneBaseMaterial = (int)(20000 * (1f + enemiesKilled * 0.15f));
                    config.ResourceZoneClampedDrainTime = 60;

                    AP_Ui.spawnResourceZone();
                }
                AdventurePatchUtils.TakeRedPortal();
            }


            OnWaveComplete?.Invoke(currentWave);
            AdvLogger.LogInfo($"[AdventurePatch Wavemode] Wave {currentWave} completed!");
            NetworkedInfoStore.Add($"Wave {currentWave} Complete! You defeated {enemiesKilled} enemies", 3f);
            calculateRepaircostAndRepair();
        }
        

        private void StopWave()
        {
            if (!isWaveActive) return;

            isWaveActive = false;
            if (waveCoroutine != null) StopCoroutine(waveCoroutine);
            CleanupRemainingEnemies();
            AdvLogger.LogInfo($"[AdventurePatch Wavemode] Wave {currentWave} stopped manually.");
            calculateRepaircostAndRepair();
        }
        /// <summary>
        /// Requests the wave repair. In single-player (or on the host) the repair runs locally. In
        /// multiplayer, if every other player runs AdventurePatch, either the host or a modded client
        /// can request it: whoever requests it, the host performs the repair and replicates it to all
        /// modded clients so every machine repairs its local copies.
        /// </summary>
        public static void calculateRepaircostAndRepair()
        {
            if (Net.IsClient)
            {
                if (!Net.IsConnected) return;
                if (!AP_SyncRpc.AllOtherPlayersHaveMod())
                {
                    AdvLogger.LogInfo("[AdventurePatch Wavemode] Skipping repair request: not every player has AdventurePatch installed.");
                    return;
                }
                AP_SyncRpc.RequestWaveRepairFromHost();
                return;
            }
            RunHostWaveRepair();
        }

        /// <summary>Host/single-player: run the wave repair and weapon reload locally and replicate them to modded clients.</summary>
        public static void RunHostWaveRepair()
        {
            if (Net.IsClient) return;
            if (Net.IsConnected && !AP_SyncRpc.AllOtherPlayersHaveMod())
            {
                AdvLogger.LogInfo("[AdventurePatch Wavemode] Skipping wave-end repair: not every player has AdventurePatch installed.");
                return;
            }

            double factionPaid = 0.0;
            List<uint> repairedIds = RepairAllAlliedConstructs(ref factionPaid);
            List<uint> reloadedIds = ReloadAllAlliedConstructs(ref factionPaid);
            if (factionPaid > 0.0)
            {
                SyncResourcesToClients(InstanceSpecification.i?.GetFirstActivePlayerFaction(true));
            }
            if (Net.IsServer)
            {
                AP_SyncRpc.SendWaveRepairToClients(repairedIds);
                AP_SyncRpc.SendWaveReloadToClients(reloadedIds);
            }
        }

        /// <summary>
        /// Repairs every allied construct, paying from faction commodities first and craft storage otherwise.
        /// Returns the network identities of the repaired constructs (used to sync the repair to modded clients).
        /// </summary>
        public static List<uint> RepairAllAlliedConstructs(ref double factionPaid)
        {
            List<uint> repairedIds = new List<uint>();
            float totalCurrentCost = 0f;
            float totalMaxCost = 0f;
            double totalPaid = 0f;

            var playerFaction = InstanceSpecification.i?.GetFirstActivePlayerFaction(true);

            for (int i = 0; i < StaticConstructablesManager.Constructables.Count; i++)
            {
                var construct = StaticConstructablesManager.Constructables[i];
                if (construct == null) continue;
                // Both queries must include the same things (the main craft and its subobjects); only the
                // max query counts dead blocks. Including drones in the current query made crafts with
                // living drones look cheaper (or free) to repair.
                float current = construct.MainBasicsRestricted.GetResourceCost(ValueQueryType.AliveSub).Material; //currentlyalive
                float max = construct.MainBasicsRestricted.GetResourceCost(ValueQueryType.IncludeSubObjects).Material;
                AdvLogger.LogInfo($"current cost of craft: {current}, max cost of craft: {max}");
                totalCurrentCost += current;
                totalMaxCost += max;
                var force = construct.GetForce();
                if (force == null) continue;
                if (force.FactionId != GAME_STATE.MyTeam) continue;

                bool repaired = false;
                double difference = max - current;
                // Prefer faction commodities: their RPC-based sync (ServerOutgoingRpcs.SetResources) is the
                // most reliable way to keep every client's material display in step. Craft storage is the fallback.
                if (difference <= 0.0)
                {
                    AdventurePatchUtils.RepairConstruct(construct);
                    repaired = true;
                }
                else if (playerFaction != null && playerFaction.ResourceStore != null
                         && playerFaction.ResourceStore.Material.Quantity >= difference)
                {
                    playerFaction.ResourceStore.Material.Quantity -= difference;
                    AdventurePatchUtils.RepairConstruct(construct);
                    totalPaid += difference;
                    factionPaid += difference;
                    repaired = true;
                    AdvLogger.LogInfo($"Paid repair from commodities: {difference}");
                }
                else if (force.ResourceStore != null && force.ResourceStore.iMaterial.Quantity >= difference)
                {
                    force.ResourceStore.TakeIfAvailable((float)difference);
                    AdventurePatchUtils.RepairConstruct(construct);
                    totalPaid += difference;
                    repaired = true;
                    AdvLogger.LogInfo($"Paid repair from Craft storage: {difference}");
                }
                else
                {
                    AdvLogger.LogInfo($"cant afford repair: {difference}");
                }

                if (repaired)
                {
                    uint networkId;
                    if (TryGetConstructNetworkId(construct, out networkId))
                    {
                        repairedIds.Add(networkId);
                    }
                    else
                    {
                        AdvLogger.LogInfo("[AdventurePatch Wavemode] Repaired a construct without a valid network identity; modded clients will not repair it.");
                    }
                }
            }

            if (repairedIds.Count > 0 || totalPaid > 0.001)
            {
                NetworkedInfoStore.Add($"Repair complete. Paid {Math.Abs(totalPaid)} Materials.");
            }
            AdvLogger.LogInfo($"[AdventurePatch Wavemode] Repair complete. cost sum before: {totalCurrentCost}, max: {totalMaxCost} difference: {totalMaxCost - totalCurrentCost}, paid: {totalPaid}");
            return repairedIds;
        }

        /// <summary>Pushes the faction's material (commodities) quantity to all clients via the reliable resource RPC.</summary>
        private static void SyncResourcesToClients(InstanceFaction playerFaction)
        {
            if (playerFaction == null || !Net.IsConnected) return;
            try
            {
                InstantComs.GetSingleton().SendRpc(new RpcRequest(delegate (INetworkIdentity n)
                {
                    ServerOutgoingRpcs.SetResources(n, playerFaction);
                }));
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Failed to sync resources: {ex.Message}");
            }
        }

        /// <summary>Client side of the wave-end repair: repairs exactly the constructs the host repaired.</summary>
        public static void RepairConstructsByIds(List<uint> constructIds)
        {
            if (Net.IsServer || constructIds == null || constructIds.Count == 0) return;
            HashSet<uint> wanted = new HashSet<uint>(constructIds);
            int repairedCount = 0;
            for (int i = 0; i < StaticConstructablesManager.Constructables.Count; i++)
            {
                var construct = StaticConstructablesManager.Constructables[i];
                if (construct == null) continue;
                uint networkId;
                if (!TryGetConstructNetworkId(construct, out networkId)) continue;
                if (!wanted.Contains(networkId)) continue;
                var force = construct.GetForce();
                if (force == null || force.FactionId != GAME_STATE.MyTeam) continue;
                AdventurePatchUtils.RepairConstruct(construct);
                repairedCount++;
            }
            AdvLogger.LogInfo($"[AdventurePatch Wavemode] Applied wave-end repair from host to {repairedCount}/{wanted.Count} construct(s)");
            // The host also relays its "Repair complete. Paid ..." notification to modded clients.
        }

        // ---- Weapon reload at wave end / cancel ----

        private static PropertyInfo _simpleCannonCapacityProperty;

        private static int GetSimpleCannonCapacity(WorldWarCannonBase cannon)
        {
            try
            {
                if (_simpleCannonCapacityProperty == null)
                {
                    _simpleCannonCapacityProperty = typeof(WorldWarCannonBase).GetProperty(
                        "TotalShellsCapacity", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                }
                if (_simpleCannonCapacityProperty == null) return 0;
                object value = _simpleCannonCapacityProperty.GetValue(cannon);
                return value is int capacity ? capacity : 0;
            }
            catch
            {
                return 0;
            }
        }

        private static float CalculateApsReloadCost(AdvCannonFiringPiece aps)
        {
            float cost = 0f;
            try
            {
                var node = aps.Node;
                if (node == null || node.ShellRacks == null || node.ShellRacks.Racks == null) return 0f;
                var racks = node.ShellRacks.Racks;
                if (racks == null) return 0f;
                for (int r = 0; r < racks.Count; r++)
                {
                    IShellRackModel rack = racks[r];
                    if (rack == null) continue;
                    int missing = Mathf.Max(0, rack.ShellCapacity - rack.ShellCount);
                    if (missing <= 0) continue;
                    ShellModel shell = rack.LoadedShell ?? rack.PeekNextShell();
                    if (shell == null)
                    {
                        var ammoStore = aps.MainConstruct?.iBlockTypeStorageSpecific?.AmmoControllerStore;
                        if (ammoStore != null)
                        {
                            var controllerBlocks = ammoStore.Blocks;
                            for (int i = 0; i < controllerBlocks.Count; i++)
                            {
                                var controller = controllerBlocks[i];
                                if (controller == null || !controller.HasModel) continue;
                                shell = controller.GetShellAtDiameter(rack.Diameter);
                                if (shell != null) break;
                            }
                        }
                    }
                    if (shell != null)
                    {
                        cost += missing * shell.AmmoCost.GetMaterialCost();
                    }
                }
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] APS reload cost failed: {ex.Message}");
            }
            return cost;
        }

        /// <summary>Estimated material cost to refill the construct's weapons (ammo/munitions).</summary>
        private static float CalculateReloadMaterialCost(MainConstruct construct)
        {
            float cost = 0f;
            try
            {
                var weapons = construct.MainWeapons?.GetAllWeapons();
                if (weapons != null)
                {
                    foreach (ConstructableWeapon weapon in weapons)
                    {
                        if (weapon == null) continue;
                        try
                        {
                            if (weapon is WorldWarCannonBase simple)
                            {
                                float full = simple.GetContentMaterialCostForBlueprint();
                                int capacity = GetSimpleCannonCapacity(simple);
                                int loaded = simple.LoadedShellCount;
                                if (capacity > 0 && full > 0f)
                                {
                                    cost += full * Mathf.Clamp01((capacity - loaded) / (float)capacity);
                                }
                            }
                            else if (weapon is AdvCannonFiringPiece aps)
                            {
                                cost += CalculateApsReloadCost(aps);
                            }
                            else if (weapon is CannonFiringPiece cram)
                            {
                                var node = cram.Node;
                                if (node != null && node.Stats != null && node.Stats.MaxPackTime > 0f)
                                {
                                    float full = node.Stats.MaxCapacity * CramConstants.AmmoPerPayload / GameConstants.MaterialToAmmoRatio;
                                    cost += full * Mathf.Clamp01(1f - cram.PackTime / node.Stats.MaxPackTime);
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            AdvLogger.LogInfo($"[AdventurePatch Wavemode] Reload cost failed for weapon: {ex.Message}");
                        }
                    }
                }

                // Missiles: charge per unloaded tube.
                var launchpads = construct.iBlockTypeStorage?.MissileLaunchPadStore?.Blocks;
                if (launchpads != null)
                {
                    for (int i = 0; i < launchpads.Count; i++)
                    {
                        var launchpad = launchpads[i];
                        if (launchpad == null || launchpad.MissileBlueprint == null || launchpad.MissileTubes == null) continue;
                        float perMissile = launchpad.MissileBlueprint.AmmoCost / GameConstants.MaterialToAmmoRatio;
                        for (int t = 0; t < launchpad.MissileTubes.Count; t++)
                        {
                            var tube = launchpad.MissileTubes[t];
                            if (tube != null && !tube.Loaded) cost += perMissile;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Reload cost calculation failed: {ex.Message}");
            }
            return Mathf.Max(0f, cost);
        }

        /// <summary>Designer-style instant refill of all weapon systems, without touching material/energy stores.</summary>
        public static void ReloadWeaponsFree(MainConstruct construct)
        {
            if (construct == null) return;
            try
            {
                var interactions = construct.InteractionRestricted;
                if (interactions != null)
                {
                    interactions.RefillAPS();
                    interactions.RefillCRAM();
                    interactions.RefillSimpleWeapons();
                    interactions.RefillLasers();
                    interactions.RefillParticleCannons();
                    interactions.RefillPlasma();
                }
                // Missile tubes: use ReloadType.Free so no extra materials are taken here (already paid).
                var launchpads = construct.iBlockTypeStorage?.MissileLaunchPadStore?.Blocks;
                if (launchpads != null)
                {
                    for (int i = 0; i < launchpads.Count; i++)
                    {
                        var launchpad = launchpads[i];
                        if (launchpad?.MissileTubes == null) continue;
                        for (int t = 0; t < launchpad.MissileTubes.Count; t++)
                        {
                            var tube = launchpad.MissileTubes[t];
                            if (tube == null || tube.Loaded) continue;
                            if (tube.Reload(ReloadType.Free, clientForced: true))
                            {
                                tube.SetNextReloadTime(0f);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Weapon reload failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Reloads all allied constructs' weapons at the cost of the ammo material, paying from faction
        /// commodities first and craft storage otherwise. Constructs that cannot afford the reload are skipped.
        /// Returns the network identities of the reloaded constructs (used to sync to modded clients).
        /// </summary>
        public static List<uint> ReloadAllAlliedConstructs(ref double factionPaid)
        {
            List<uint> reloadedIds = new List<uint>();
            double totalPaid = 0d;
            var playerFaction = InstanceSpecification.i?.GetFirstActivePlayerFaction(true);

            for (int i = 0; i < StaticConstructablesManager.Constructables.Count; i++)
            {
                var construct = StaticConstructablesManager.Constructables[i];
                if (construct == null) continue;
                var force = construct.GetForce();
                if (force == null) continue;
                if (force.FactionId != GAME_STATE.MyTeam) continue;

                bool hasWeapons = false;
                try
                {
                    var weapons = construct.MainWeapons?.GetAllWeapons();
                    if (weapons != null)
                    {
                        foreach (var weapon in weapons)
                        {
                            if (weapon != null) { hasWeapons = true; break; }
                        }
                    }
                }
                catch { }
                if (!hasWeapons) continue;

                float cost = CalculateReloadMaterialCost(construct);
                bool paid = false;
                // Prefer faction commodities (reliable RPC resource sync); craft storage is the fallback.
                if (playerFaction != null && playerFaction.ResourceStore != null
                    && playerFaction.ResourceStore.Material.Quantity >= cost)
                {
                    if (cost > 0f) playerFaction.ResourceStore.Material.Quantity -= cost;
                    factionPaid += cost;
                    paid = true;
                    AdvLogger.LogInfo($"Paid reload from commodities: {cost:F0}");
                }
                else if (force.ResourceStore != null && force.ResourceStore.iMaterial.Quantity >= cost)
                {
                    if (cost > 0f) force.ResourceStore.TakeIfAvailable(cost);
                    paid = true;
                    AdvLogger.LogInfo($"Paid reload from Craft storage: {cost:F0}");
                }
                else
                {
                    AdvLogger.LogInfo($"[AdventurePatch Wavemode] cant afford reload: {cost:F0}");
                }
                if (!paid) continue;

                ReloadWeaponsFree(construct);
                totalPaid += cost;
                uint networkId;
                if (TryGetConstructNetworkId(construct, out networkId))
                {
                    reloadedIds.Add(networkId);
                }
                else
                {
                    AdvLogger.LogInfo("[AdventurePatch Wavemode] Reloaded a construct without a valid network identity; modded clients will not reload it.");
                }
            }

            if (reloadedIds.Count > 0)
            {
                NetworkedInfoStore.Add($"Weapons reloaded. Paid {Math.Abs(totalPaid):F0} Materials.");
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Reloaded weapons on {reloadedIds.Count} construct(s), paid {totalPaid:F0} materials.");
            }
            return reloadedIds;
        }

        /// <summary>Client side: reload the weapons of exactly the constructs the host reloaded (materials were paid on the host).</summary>
        public static void ReloadConstructsByIds(List<uint> constructIds)
        {
            if (Net.IsServer || constructIds == null || constructIds.Count == 0) return;
            HashSet<uint> wanted = new HashSet<uint>(constructIds);
            int reloadedCount = 0;
            for (int i = 0; i < StaticConstructablesManager.Constructables.Count; i++)
            {
                var construct = StaticConstructablesManager.Constructables[i];
                if (construct == null) continue;
                uint networkId;
                if (!TryGetConstructNetworkId(construct, out networkId)) continue;
                if (!wanted.Contains(networkId)) continue;
                var force = construct.GetForce();
                if (force == null || force.FactionId != GAME_STATE.MyTeam) continue;
                ReloadWeaponsFree(construct);
                reloadedCount++;
            }
            AdvLogger.LogInfo($"[AdventurePatch Wavemode] Applied wave-end weapon reload from host to {reloadedCount}/{wanted.Count} construct(s)");
        }

        private static bool TryGetConstructNetworkId(AllConstruct construct, out uint networkId)
        {
            networkId = 0;
            try
            {
                var identity = construct?.NetworkIdentity;
                if (identity == null || !identity.IsValid) return false;
                networkId = identity.IdentityId.Identity;
                return true;
            }
            catch
            {
                return false;
            }
        }
        private void CleanupWave()
        {
            if (waveCoroutine != null) StopCoroutine(waveCoroutine);
            isWaveActive = false;
            activeEnemies.Clear();
            enemyCraftCosts.Clear();
        }

        private void CleanupRemainingEnemies()
        {
            factionToSpawn = null;
            encounteredEnemies.Clear();
            detectedSubmarine = false;
            if (plannedSpawnList != null)
            {
                if (plannedSpawnList.Count > 0)
                {
                    AdvLogger.LogInfo($"[AdventurePatch Wavemode] Round ended: cutting {plannedSpawnList.Count} unspawned planned enemies from the wave list.");
                }
                plannedSpawnList = null;
            }
            AdventurePatchUtils.clearEnemies();
            activeEnemies.Clear();
            enemyCraftCosts.Clear();
            WaveProgressBar.SetHostState(false, 0, currentWave);
        }
    }
}