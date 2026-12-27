using BrilliantSkies.Core;
using BrilliantSkies.Core.Id;
using BrilliantSkies.Core.JsonPlus.Converters;
using BrilliantSkies.Core.Logger;
using BrilliantSkies.Core.Networking;
using BrilliantSkies.Core.Timing;
using BrilliantSkies.Core.Types;
using BrilliantSkies.Ftd.Constructs;
using BrilliantSkies.Ftd.Constructs.Modules.All.FireDamage;
using BrilliantSkies.Ftd.Constructs.Modules.All.RepairMarking;
using BrilliantSkies.Ftd.Constructs.Modules.Main.Storage;
using BrilliantSkies.Ftd.Multiplayer.NetworkCommunication;
using BrilliantSkies.Ftd.Planets;
using BrilliantSkies.Ftd.Planets.Factions.Designs;
using BrilliantSkies.Ftd.Planets.Instances;
using BrilliantSkies.Ftd.Planets.Instances.Adventure;
using BrilliantSkies.Ftd.Planets.Instances.Factions;
using BrilliantSkies.PlayerProfiles;
using BrilliantSkies.Ui.Special.InfoStore;
using BrilliantSkies.Ui.Special.PopUps;
using NetInfrastructure;
using Newtonsoft.Json;
using System;
using System.Collections;
using System.Collections.Concurrent;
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
        // Absolute time the currently running spawn cooldown ends. Enemy deaths cut this deadline
        // via CutSpawnCooldownOnKill rather than recalculating it from scratch.
        private static float spawnDeadline = -1f;
        // Cooldown the current spawn cycle started with (used as the floor reference for kill cuts).
        private static float spawnCycleInitialDelay = 0f;
        // Killing enemies shortens the running cooldown, but it never drops below 25% of the cycle's
        // starting cooldown or 20s (whichever is larger; short cycles under 40s can still be cut in
        // half), so kills stay rewarding without collapsing the timer to the separate 10s kill lock
        // every time the battlefield empties.
        private const float MinimumSpawnCooldownSeconds = 20f;
        private const float MinimumSpawnCooldownFraction = 0.25f;
        private static int enemiesKilled = 0;
        private static int enemiesToSpawn = 20;
        private static int enemiesSpawnedThisWave = 0;
        private static int waveSpawnedEnemyCount = 0;
        private static float waveSpawnedEnemyCostTotal = 0f;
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
        private static readonly Dictionary<MainConstruct, string> enemyCraftNames = new Dictionary<MainConstruct, string>();
        // false = Survive X seconds (hack and slay), true = kill quota mode.
        // Captured from the config when a wave starts so mid-wave changes apply to the next wave.
        private static bool killQuotaMode = false;
        // Accumulated kill-salvage budget (in materials) for repairing allied craft during a wave.
        private static float killRepairSalvage = 0f;
        // Gradually increasing difficulty mode state.
        private static bool waveEscalationMode = false;
        private static float currentWaveDifficultyLevel = 0f;
        // Reward multiplier for the current escalating wave (0.5 after a pre-defeat "Try Again").
        private static float escalationRewardMultiplier = 1f;
        private static bool retryFromPreDefeat = false;
        // Wave failure / disqualification tracking. A player craft becomes a disqualification candidate
        // when it has lost at least 70% of its firepower and has not dealt damage for a minute, or when
        // its health is below 70% and it has not dealt damage for three minutes. A wave fails only when
        // every player craft is a candidate at once.
        private const float FirepowerLossThreshold = 0.70f;
        private const float LowHealthThreshold = 0.70f;
        private const float LowFirepowerNoDamageSeconds = 60f;
        private const float LowHealthNoDamageSeconds = 180f;
        // Another failure condition: enemies are within 3 km and no player craft has damaged an enemy for 5 minutes.
        private const float ProximityNoDamageRange = 3000f;
        private const float ProximityNoDamageLimitSeconds = 300f;
        private static float proximityNoDamageTimer = 0f;

        private class PlayerCraftCombatState
        {
            public MainConstruct Construct;
            public float BaselineFirepower;
            public float CurrentFirepower;
            public float HealthFraction = 1f;
            public float LastDamageDealtTime;
            public bool IsLowFirepower;
            public bool IsLowHealth;
            public bool IsCandidate;
        }

        private static readonly List<PlayerCraftCombatState> playerCraftStates = new List<PlayerCraftCombatState>();
        private static readonly ConcurrentQueue<MainConstruct> playerDamageDealtQueue = new ConcurrentQueue<MainConstruct>();
        // No spawns for this long after an enemy perishes.
        private const float EnemyDeathSpawnLockSeconds = 10f;
        private static float lastEnemyDeathTime = -999f;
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
        public static List<string> encounteredEnemies = new List<string>();
        private static float difficultyFactor = 1f;
        private static float waveCompletion = 0f;
        private static float timeInWave = 0f;
        private static float lowRangeMin = 0.25f;
        private static float highRangeMin = 0.15f;
        private static float rangeWidth = 0.2f;
        private static int baseDelay = 12;
        private static int bonusTimePerEnemy = 12;
        // Delay adjustment per bucket distance from the middle: cheap buckets shorten, expensive buckets lengthen the wait for the next spawn.
        private const float BucketSpawnDelayStep = 0.10f;
        // Extra spawn-delay scaling when living enemies already cost too much relative to the player's effective team cost.
        private const float LivingEnemyCostFreeRatio = 0.5f;
        private const float LivingEnemyCostDelayStrength = 1.25f;
        private const float LivingEnemyCostDelayMaxMultiplier = 3f;
        // Escalation mode: total material cost of enemies currently alive may not exceed this multiple
        // of the player's effective team cost (selection itself is not cost-capped).
        private const float EscalationAliveEnemyCostCapMultiplier = 1.5f;
        // Infinite scaling starts once the actual adventure difficulty exceeds 100.
        private const float EscalationInfiniteScalingThreshold = 100f;
        private const float EscalationExtraEnemyPerOvercap = 0.1f;          // +1 scheduled enemy per 10 overcap
        private const float EscalationOvercapAliveCostCapFactor = 0.005f;   // +0.005 cap multiplier per overcap
        private const float EscalationOvercapSpawnDelayFactor = 0.002f;     // slightly faster spawns per overcap
        private const float EscalationOvercapMinSpawnDelayMultiplier = 0.5f;
        private static int lastSpawnedSegment = -1;
        // Multi spawns (double/triple) are only allowed while fewer than this many enemies are present.
        private const int MultiSpawnEnemyThreshold = 5;
        // Multi-spawn odds are multiplied by this factor for every enemy already present (0 -> 1x, 1 -> 0.3x, 2 -> 0.09x, ...).
        private const float MultiSpawnChancePenaltyPerEnemy = 0.3f;
        private static float doubleSpawnChance = 0f;
        public static ObjectId factionToSpawn = null;
        public int lastMessageTime = -1;
        private static float playerTeamCost;
        private static float effectivePlayerTeamCost;
        private static float minCost;
        private static float maxCost;
        private static float phaseOpenMinCost;
        private static float phaseOpenMaxCost;
        private static float phaseMidMinCost;
        private static float phaseMidMaxCost;
        private static float phaseEndMinCost;
        private static float phaseEndMaxCost;
        private static int lastAppliedMaxEnemies = -1;
        // Three-phase profiles use the old SmallEnemies / Normal / LargeEnemies numbers.
        private const float ProfileSmallLow = 0.16f;
        private const float ProfileSmallHigh = 0.08f;
        private const float ProfileSmallWidth = 0.18f;
        private const int ProfileSmallBaseDelay = 8;
        private const int ProfileSmallBonusPerEnemy = 6;
        private const int ProfileSmallMaxConcurrent = 15;
        private const float ProfileNormalLow = 0.31f;
        private const float ProfileNormalHigh = 0.22f;
        private const float ProfileNormalWidth = 0.16f;
        private const int ProfileNormalBaseDelay = 12;
        private const int ProfileNormalBonusPerEnemy = 8;
        private const int ProfileNormalMaxConcurrent = 10;
        private const float ProfileLargeLow = 0.48f;
        private const float ProfileLargeHigh = 0.34f;
        private const float ProfileLargeWidth = 0.12f;
        private const int ProfileLargeBaseDelay = 18;
        private const int ProfileLargeBonusPerEnemy = 12;
        private const int ProfileLargeMaxConcurrent = 5;
        private static string debugRangesText = "";
        private static float lastSpawnedEnemyCost = 0f;
        public static string DebugRangesText => debugRangesText;
        public static float LastSpawnedEnemyCost => lastSpawnedEnemyCost;
        public static float RangeMinCost => minCost;
        public static float RangeMaxCost => maxCost;
        public static float PlayerCraftCost => playerTeamCost;
        public static float EffectivePlayerCraftCost => effectivePlayerTeamCost;
        public static string NextEnemyName
        {
            get
            {
                if (plannedSpawnList != null && plannedSpawnList.Count > 0)
                {
                    var entry = plannedSpawnList[0];
                    return entry != null && entry.Design != null && !string.IsNullOrEmpty(entry.Design.Name) ? entry.Design.Name : "?";
                }
                if (bossWaveThisWave && bossDesignThisWave != null && !bossSpawnedThisWave)
                {
                    return bossDesignThisWave.Name;
                }
                if (killQuotaMode || waveEscalationMode) return "";
                return "random";
            }
        }
        public static float NextEnemyCost
        {
            get
            {
                if (plannedSpawnList != null && plannedSpawnList.Count > 0)
                {
                    return plannedSpawnList[0] != null ? plannedSpawnList[0].Cost : -1f;
                }
                if (bossWaveThisWave && bossDesignThisWave != null && !bossSpawnedThisWave)
                {
                    return (float)bossDesignThisWave.GetBlueprintFile().MaterialCost;
                }
                return -1f;
            }
        }
        public static string FormatCompactCost(float value)
        {
            if (Mathf.Abs(value) >= 1000000f) return $"{value / 1000000f:0.##}M";
            if (Mathf.Abs(value) >= 1000f) return $"{value / 1000f:0.#}k";
            return $"{value:0}";
        }
        public static string DebugPhaseRangesText
        {
            get
            {
                return $"Open: {FormatCompactCost(phaseOpenMinCost)}-{FormatCompactCost(phaseOpenMaxCost)}, Middle: {FormatCompactCost(phaseMidMinCost)}-{FormatCompactCost(phaseMidMaxCost)}, End: {FormatCompactCost(phaseEndMinCost)}-{FormatCompactCost(phaseEndMaxCost)}";
            }
        }
        public static float AverageEnemyCost
        {
            get
            {
                if (waveEnemyBudget > 0f && enemiesToSpawn > 0)
                {
                    return waveEnemyBudget / enemiesToSpawn;
                }
                return waveSpawnedEnemyCount > 0 ? waveSpawnedEnemyCostTotal / waveSpawnedEnemyCount : 0f;
            }
        }
        public static string WaveTypeName => bossWaveThisWave ? "Boss" : "Normal";

        /// <summary>Current tower-defense phase of the active wave.</summary>
        public static string CurrentWavePhaseName
        {
            get
            {
                if (!IsWaveActive)
                {
                    return nextWaveStartTime >= 0f ? "Intermission" : "-";
                }
                if (bossWaveThisWave) return "Boss";
                if (waveEscalationMode) return "Increment";
                float progress;
                if (killQuotaMode)
                {
                    progress = enemiesToSpawn > 0 ? (float)enemiesSpawnedThisWave / enemiesToSpawn : 0f;
                }
                else
                {
                    progress = Mathf.Clamp01((Time.time - waveStartTime) / Mathf.Max(1f, waveDuration));
                }
                if (progress < 0.25f) return "Opening (small)";
                if (progress < 0.70f) return "Middle (medium spread)";
                return "Finale (large)";
            }
        }

        public static void NotifyEnemySpawnedCost(float cost)
        {
            lastSpawnedEnemyCost = cost;
        }
        private static List<MainConstruct> activeEnemies = new List<MainConstruct>();
        private Coroutine waveCoroutine;
        private static float waveStartTime;
        // Countdown between a completed wave and the next automatic wave start.
        private static float nextWaveStartTime = -1f;
        private static float nextWaveCountdownDuration = 0f;
        private static int lastNextWaveNotifyRemaining = -1;
        // Boss wave state (Survive and Kill Quota only; every wave 5, 15, 25, ...).
        private static bool bossWaveThisWave = false;
        private static WorldSpecificationFactionDesign bossDesignThisWave = null;
        private static bool bossSpawnedThisWave = false;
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
                float cooldownRemaining = Mathf.Max(0f, spawnDelay - (Time.time - lastEnemySpawn));
                float lockRemaining = Mathf.Max(0f, EnemyDeathSpawnLockSeconds - (Time.time - lastEnemyDeathTime));
                return Mathf.Max(cooldownRemaining, lockRemaining);
            }
        }
        public static bool AllWaveEnemiesSpawned => IsWaveActive && (killQuotaMode || waveEscalationMode)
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

        /// <summary>Called from the Block.ApplyDamage hook when a player craft deals damage (thread-safe).</summary>
        public static void NotifyPlayerDamageDealt(MainConstruct attacker)
        {
            if (attacker != null)
            {
                playerDamageDealtQueue.Enqueue(attacker);
            }
        }

        private static bool IsSameCraft(MainConstruct a, MainConstruct b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a == b;
        }

        private static float GetCurrentFirepower(MainConstruct construct)
        {
            try
            {
                if (construct == null || construct.Destroyed) return 0f;
                if (construct.OwnFirepower.HasValue)
                {
                    return Mathf.Max(0f, construct.OwnFirepower.Value.Total);
                }
                var force = construct.GetForce();
                if (force?.CSI != null)
                {
                    return Mathf.Max(0f, force.CSI.TotalFirepower);
                }
            }
            catch
            {
            }
            return 0f;
        }

        private static float GetCraftHealthFraction(MainConstruct construct)
        {
            try
            {
                if (construct == null || construct.Destroyed) return 0f;
                return Mathf.Clamp01(construct.AllBasicsRestricted.GetFractionAliveBlocksIncludingSubConstructables());
            }
            catch
            {
                return 0f;
            }
        }

        private static void InitializePlayerCraftCombatTracking()
        {
            playerCraftStates.Clear();
            proximityNoDamageTimer = 0f;
            MainConstruct discarded;
            while (playerDamageDealtQueue.TryDequeue(out discarded)) { }
            float now = Time.time;
            for (int i = 0; i < StaticConstructablesManager.Constructables.Count; i++)
            {
                var construct = StaticConstructablesManager.Constructables[i];
                if (construct == null) continue;
                var force = construct.GetForce();
                if (force == null || force.FactionId != GAME_STATE.MyTeam) continue;
                playerCraftStates.Add(new PlayerCraftCombatState
                {
                    Construct = construct,
                    BaselineFirepower = GetCurrentFirepower(construct),
                    CurrentFirepower = GetCurrentFirepower(construct),
                    HealthFraction = GetCraftHealthFraction(construct),
                    LastDamageDealtTime = now
                });
            }
            for (int i = 0; i < playerCraftStates.Count; i++)
            {
                var state = playerCraftStates[i];
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Disqualification tracking craft '{GetSafeEnemyName(state.Construct)}': baseline firepower {state.BaselineFirepower:F0}, health {state.HealthFraction * 100f:F0}%.");
            }
        }

        private static void UpdatePlayerCraftFailureTracking()
        {
            float now = Time.time;
            MainConstruct damagedCraft;
            while (playerDamageDealtQueue.TryDequeue(out damagedCraft))
            {
                // Any damage by a player craft to an enemy resets the proximity no-damage timeout.
                proximityNoDamageTimer = 0f;
                if (damagedCraft == null && !playerCraftStates.Exists(s => ReferenceEquals(s.Construct, damagedCraft))) continue;
                PlayerCraftCombatState found = null;
                for (int i = 0; i < playerCraftStates.Count; i++)
                {
                    if (IsSameCraft(playerCraftStates[i].Construct, damagedCraft))
                    {
                        found = playerCraftStates[i];
                        break;
                    }
                }
                if (found != null)
                {
                    found.LastDamageDealtTime = now;
                }
            }

            // Pick up player craft that appeared during the wave (e.g. newly spawned drones).
            for (int i = 0; i < StaticConstructablesManager.Constructables.Count; i++)
            {
                var construct = StaticConstructablesManager.Constructables[i];
                if (construct == null) continue;
                var force = construct.GetForce();
                if (force == null || force.FactionId != GAME_STATE.MyTeam) continue;
                bool tracked = false;
                for (int j = 0; j < playerCraftStates.Count; j++)
                {
                    if (IsSameCraft(playerCraftStates[j].Construct, construct))
                    {
                        tracked = true;
                        break;
                    }
                }
                if (tracked) continue;
                float firepower = GetCurrentFirepower(construct);
                playerCraftStates.Add(new PlayerCraftCombatState
                {
                    Construct = construct,
                    BaselineFirepower = firepower,
                    CurrentFirepower = firepower,
                    HealthFraction = GetCraftHealthFraction(construct),
                    LastDamageDealtTime = now
                });
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Started tracking new player craft '{GetSafeEnemyName(construct)}' for disqualification (baseline firepower {firepower:F0}).");
            }

            for (int i = 0; i < playerCraftStates.Count; i++)
            {
                var state = playerCraftStates[i];
                float firepower = GetCurrentFirepower(state.Construct);
                if (firepower > state.BaselineFirepower) state.BaselineFirepower = firepower;
                state.CurrentFirepower = firepower;
                state.HealthFraction = GetCraftHealthFraction(state.Construct);
                state.IsLowFirepower = state.BaselineFirepower <= 0.001f
                    || firepower <= state.BaselineFirepower * (1f - FirepowerLossThreshold);
                state.IsLowHealth = state.HealthFraction < LowHealthThreshold;
                float sinceDamage = now - state.LastDamageDealtTime;
                bool candidate = (state.IsLowFirepower && sinceDamage >= LowFirepowerNoDamageSeconds)
                    || (state.IsLowHealth && sinceDamage >= LowHealthNoDamageSeconds);
                if (candidate != state.IsCandidate)
                {
                    state.IsCandidate = candidate;
                    AdvLogger.LogInfo($"[AdventurePatch Wavemode] Craft '{GetSafeEnemyName(state.Construct)}' disqualification candidate={candidate} (firepower {firepower:F0}/{state.BaselineFirepower:F0}, health {state.HealthFraction * 100f:F0}%, no damage dealt for {sinceDamage:F0}s).");
                }
            }
        }

        private static bool AllPlayerCraftsAreDisqualified()
        {
            if (playerCraftStates.Count == 0) return false;
            for (int i = 0; i < playerCraftStates.Count; i++)
            {
                if (!playerCraftStates[i].IsCandidate) return false;
            }
            return true;
        }

        /// <summary>True when every player craft is either low on firepower (lost 70%+) or below 70% health.</summary>
        private static bool AllPlayerCraftsAreCrippled()
        {
            if (playerCraftStates.Count == 0) return false;
            for (int i = 0; i < playerCraftStates.Count; i++)
            {
                if (!(playerCraftStates[i].IsLowFirepower || playerCraftStates[i].IsLowHealth)) return false;
            }
            return true;
        }

        private static string BuildDisqualificationSummary()
        {
            List<string> parts = new List<string>();
            for (int i = 0; i < playerCraftStates.Count; i++)
            {
                var state = playerCraftStates[i];
                parts.Add($"'{GetSafeEnemyName(state.Construct)}' firepower {state.CurrentFirepower:F0}/{state.BaselineFirepower:F0}, health {state.HealthFraction * 100f:F0}%");
            }
            return string.Join("; ", parts);
        }

        /// <summary>True when at least one living enemy is within the given range of any player craft.</summary>
        private static bool IsAnyEnemyWithinRange(float range)
        {
            try
            {
                List<Vector3> playerPositions = new List<Vector3>();
                for (int i = 0; i < playerCraftStates.Count; i++)
                {
                    var craft = playerCraftStates[i].Construct;
                    if (craft != null && !craft.Destroyed)
                    {
                        playerPositions.Add(craft.MainThreadPosition);
                    }
                }
                if (playerPositions.Count == 0)
                {
                    var adventure = InstanceSpecification.i?.Adventure;
                    if (adventure == null) return false;
                    playerPositions.Add(adventure.PrimaryForcePosition);
                }
                float rangeSqr = range * range;
                for (int i = 0; i < activeEnemies.Count; i++)
                {
                    var enemy = activeEnemies[i];
                    if (enemy == null || enemy.Destroyed) continue;
                    if (enemy.State == enumConstructableState.scrapping) continue;
                    Vector3 enemyPosition = enemy.MainThreadPosition;
                    for (int j = 0; j < playerPositions.Count; j++)
                    {
                        if ((enemyPosition - playerPositions[j]).sqrMagnitude <= rangeSqr)
                        {
                            return true;
                        }
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        private void Update()
        {
            if (!isWaveActive)
            {
                UpdateNextWaveCountdown();
                return;
            }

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
            if (!killQuotaMode && !waveEscalationMode)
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
            else if (killQuotaMode)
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
            else
            {
                waveCompletion = enemiesToSpawn > 0 ? Mathf.Clamp01((float)enemiesKilled / enemiesToSpawn) : 0f;
            }
            

            if (deadEnemies.Count > 0)
            {
                lastEnemyDeathTime = Time.time;
            }
            float killSalvageGain = 0f;
            foreach (var deadEnemy in deadEnemies)
            {
                activeEnemies.Remove(deadEnemy);
                string deadEnemyName = GetSafeEnemyName(deadEnemy);
                float killedCost = 0f;
                bool hadTrackedCost = enemyCraftCosts.TryGetValue(deadEnemy, out killedCost);
                if (hadTrackedCost)
                {
                    enemyCraftCosts.Remove(deadEnemy);
                    destroyedEnemyCost += killedCost;
                }
                enemyCraftNames.Remove(deadEnemy);
                enemiesKilled++;
                lastCombatTime = Time.time;
                float salvageGain = 0f;
                if (killedCost > 0f)
                {
                    var salvageConfig = ProfileManager.Instance?.GetModule<AP_MConfig>();
                    float salvagePercent = salvageConfig != null ? Mathf.Clamp(salvageConfig.killQuotaKillRepairPercent, 0f, 100f) : 0f;
                    salvageGain = killedCost * salvagePercent / 100f;
                    killSalvageGain += salvageGain;
                }
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Enemy destroyed! {deadEnemyName} (cost {killedCost:F0}, destroyed budget {destroyedEnemyCost:F0}/{waveEnemyBudget:F0}, kill salvage +{salvageGain:F0})");
                if (salvageGain <= 0f)
                {
                    var salvageConfig = ProfileManager.Instance?.GetModule<AP_MConfig>();
                    AdvLogger.LogInfo($"[AdventurePatch KillRepair] No salvage from '{deadEnemyName}': killedCost={killedCost:F0}, configPercent={(salvageConfig != null ? salvageConfig.killQuotaKillRepairPercent : -1f)}");
                }
            }
            if (killSalvageGain > 0f)
            {
                killRepairSalvage += killSalvageGain;
                ApplyKillSalvageRepair();
            }
            if (killQuotaMode && deadEnemies.Count > 0)
            {
                // A destroyed enemy triggers the progress notification immediately.
                lastQuotaNotificationTime = Time.time;
                NotifyVanillaProgress();
            }
            // Update (and on the server broadcast) the HUD progress bar state for the active mode.
            UpdateWaveProgressBarHostState();
            if (!killQuotaMode && !waveEscalationMode && enemiesKilled % 5 == 0 && enemiesKilled > 0)
            {
                NetworkedInfoStore.Add($"{enemiesKilled} enemies defeated! Waveprogress: {(int)(waveCompletion*100)}%", 2f);
            }
            int enemyCount = AdventurePatchUtils.GetEnemyCount();
            ApplyCurrentPhaseNumbers();
            RecalculateSpawnDelay(enemyCount);

            timeInWave = (int)(Time.time - waveStartTime);
            UpdatePlayerCraftFailureTracking();
            if (IsAnyEnemyWithinRange(ProximityNoDamageRange))
            {
                proximityNoDamageTimer += Time.deltaTime;
            }
            else
            {
                proximityNoDamageTimer = 0f;
            }
            bool disqualified = AllPlayerCraftsAreDisqualified();
            bool proximityTimeout = proximityNoDamageTimer >= ProximityNoDamageLimitSeconds;
            if (disqualified || proximityTimeout)
            {
                string reason = proximityTimeout && !disqualified
                    ? $"no damage dealt to any enemy for {ProximityNoDamageLimitSeconds / 60f:0} minutes while enemies were within {ProximityNoDamageRange / 1000f:0}km"
                    : "all player craft lost firepower or health and stopped dealing damage";
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Wave {currentWave} failed: {reason}. Craft: {BuildDisqualificationSummary()}");
                if (waveEscalationMode)
                {
                    TriggerEscalationPreDefeat(reason);
                }
                else
                {
                    FailWave(reason);
                }
                return;
            }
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
            else if (waveEscalationMode)
            {
                if (enemiesToSpawn > 0 && enemiesSpawnedThisWave >= enemiesToSpawn && enemyCount == 0 && Time.time - lastEnemySpawn > 5f)
                {
                    CompleteWave();
                }
                else if (enemiesToSpawn > 0 && enemiesSpawnedThisWave >= enemiesToSpawn
                         && Time.time - Mathf.Max(lastEnemySpawn, lastCombatTime) >= QuotaModeNoCombatLimitSeconds)
                {
                    NetworkedInfoStore.Add($"Round ended: no combat for {QuotaModeNoCombatLimitSeconds / 60f:0} minutes after the last spawn.", 5f);
                    AdvLogger.LogInfo($"[AdventurePatch Wavemode] Escalation wave {currentWave} ended: no combat for {QuotaModeNoCombatLimitSeconds}s after the last spawn.");
                    CompleteWave();
                }
                else if (AreAllEnemiesTooFarFromPlayer())
                {
                    NetworkedInfoStore.Add("Round ended: enemies moved too far away.", 5f);
                    AdvLogger.LogInfo($"[AdventurePatch Wavemode] Escalation wave {currentWave} ended because all enemies are further than 2x spawn range away.");
                    CompleteWave();
                }
            }
            else if (!killQuotaMode && !waveEscalationMode && bossWaveThisWave && bossSpawnedThisWave
                     && enemyCount == 0 && Time.time - lastEnemySpawn > 5f)
            {
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Boss wave {currentWave} completed: boss destroyed.");
                CompleteWave();
            }
            else if (timeInWave >= waveDuration)
            {
                CompleteWave();
            }
        }

        /// <summary>
        /// Adjusts the next spawn delay based on the cost bucket of the last spawned enemy:
        /// middle bucket = 0%, +10% per bucket toward the expensive end, -10% per bucket toward the cheap end.
        /// </summary>
        private static float GetBucketSpawnDelayMultiplier(int segment)
        {
            if (segment < 0 || segment >= AdventurePatchUtils.WaveSegmentCount) return 1f;
            float center = (AdventurePatchUtils.WaveSegmentCount - 1) * 0.5f;
            return 1f + (segment - center) * BucketSpawnDelayStep;
        }

        /// <summary>
        /// Slows down the next spawn when the living enemies' total material cost is already high relative to the
        /// player's effective team cost. No enemies are blocked and the spawn order is unchanged: the delay just
        /// grows smoothly with the excess cost ratio (up to 3x).
        /// </summary>
        private static float GetEscalationSpawnDelayMultiplier()
        {
            if (!waveEscalationMode) return 1f;
            float overcap = GetEscalationOvercap(currentWaveDifficultyLevel);
            if (overcap <= 0f) return 1f;
            return Mathf.Max(EscalationOvercapMinSpawnDelayMultiplier,
                1f / (1f + overcap * EscalationOvercapSpawnDelayFactor));
        }

        /// <summary>
        /// Dynamically recomputes the spawn cooldown from the living enemy count and their living
        /// material cost. It is called every update and before every spawn check. Killing enemies
        /// lowers the target and cuts the remaining cooldown down toward it, but never below
        /// max(20s, 25% of the cycle's starting cooldown). An expired cooldown is never extended.
        /// </summary>
        private static void RecalculateSpawnDelay(int enemyCount)
        {
            float livingEnemyCost = GetLivingEnemyCost();
            float t = Mathf.Clamp01(difficultyFromCost / 100f);
            float difficultyMultiplier = Mathf.Lerp(1f, 2f, t);
            float bucketDelayMultiplier = GetBucketSpawnDelayMultiplier(lastSpawnedSegment);
            float enemyCostDelayMultiplier = GetLivingEnemyCostDelayMultiplier(livingEnemyCost);
            float escalationOvercapMultiplier = GetEscalationSpawnDelayMultiplier();
            float computedDelay = (baseDelay + bonusTimePerEnemy * enemyCount * (float)Math.Sqrt(enemyCount)) * difficultyMultiplier * Math.Min(1f, (float)Math.Sqrt(difficultyFactor)) * bucketDelayMultiplier * enemyCostDelayMultiplier * escalationOvercapMultiplier;
            if (!isWaveActive)
            {
                spawnDelay = computedDelay;
                return;
            }
            float now = Time.time;
            if (spawnDeadline < 0f)
            {
                // Fresh spawn cycle.
                spawnCycleInitialDelay = Mathf.Max(0.01f, computedDelay);
                spawnDeadline = lastEnemySpawn + computedDelay;
                spawnDelay = computedDelay;
                return;
            }
            if (computedDelay > spawnCycleInitialDelay)
            {
                // Slower profile (e.g. Opening -> Middle -> Finale): scale the remaining cooldown
                // proportionally so earlier kill cuts are preserved.
                float currentRemaining = Mathf.Max(0f, spawnDeadline - now);
                float scale = computedDelay / spawnCycleInitialDelay;
                spawnCycleInitialDelay = computedDelay;
                spawnDeadline = now + currentRemaining * scale;
                spawnDelay = spawnDeadline - lastEnemySpawn;
                return;
            }
            float remaining = spawnDeadline - now;
            if (remaining <= 0f)
            {
                // Already ready to spawn: do not extend it (the 10s kill lock is handled separately).
                spawnDelay = spawnDeadline - lastEnemySpawn;
                return;
            }
            float floor = Mathf.Max(
                spawnCycleInitialDelay * MinimumSpawnCooldownFraction,
                Mathf.Min(MinimumSpawnCooldownSeconds, spawnCycleInitialDelay * 0.5f),
                EnemyDeathSpawnLockSeconds) * escalationOvercapMultiplier;
            float computedRemaining = lastEnemySpawn + computedDelay - now;
            float newRemaining = Mathf.Min(remaining, Mathf.Max(computedRemaining, floor));
            spawnDeadline = now + Mathf.Max(0f, newRemaining);
            spawnDelay = spawnDeadline - lastEnemySpawn;
        }

        /// <summary>
        /// Tower-defense live-selection cost band for Survive waves: opens with small/cheap enemies,
        /// widens through medium in the middle and shifts to large/expensive in the finale.
        /// </summary>
        private static void GetLiveSpawnCostRange(out float spawnMin, out float spawnMax)
        {
            spawnMin = minCost;
            spawnMax = maxCost;
            if (killQuotaMode || waveEscalationMode) return;
            float t = Mathf.Clamp01((Time.time - waveStartTime) / Mathf.Max(1f, waveDuration));
            if (t < 0.25f)
            {
                spawnMin = phaseOpenMinCost;
                spawnMax = phaseOpenMaxCost;
            }
            else if (t < 0.70f)
            {
                spawnMin = phaseMidMinCost;
                spawnMax = phaseMidMaxCost;
            }
            else
            {
                spawnMin = phaseEndMinCost;
                spawnMax = phaseEndMaxCost;
            }
            if (spawnMax < spawnMin + 1f) spawnMax = spawnMin + 1f;
        }

        private static bool IsBossWave(int waveNumber)
        {
            return waveNumber >= 5 && (waveNumber - 5) % 10 == 0;
        }

        /// <summary>
        /// Wave-count difficulty ramp for non-increment modes (Survive and Kill Quota):
        /// 1.0 at wave 1, 1.2 at wave 5, 1.5 at wave 50, 1.75 at wave 100, then +0.005 per wave.
        /// </summary>
        private static float GetWaveCountThreatMultiplier()
        {
            if (waveEscalationMode) return 1f;
            float wave = Mathf.Max(1, currentWave);
            if (wave <= 1f) return 1f;
            if (wave <= 5f) return Mathf.Lerp(1f, 1.2f, (wave - 1f) / 4f);
            if (wave <= 50f) return Mathf.Lerp(1.2f, 1.5f, (wave - 5f) / 45f);
            if (wave <= 100f) return Mathf.Lerp(1.5f, 1.75f, (wave - 50f) / 50f);
            return 1.75f + (wave - 100f) * 0.005f;
        }

        private void SelectBossForWave(AP_MConfig config)
        {
            bossWaveThisWave = false;
            bossDesignThisWave = null;
            bossSpawnedThisWave = false;
            if (waveEscalationMode) return;
            if (!IsBossWave(currentWave)) return;
            // Bosses use the End/Finale (LargeEnemies profile) cost range, never the smaller phase ranges.
            bossDesignThisWave = AdventurePatchUtils.PickBossDesign(phaseEndMinCost, phaseEndMaxCost, config.usedBossDesigns);
            if (bossDesignThisWave == null)
            {
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Wave {currentWave} is a boss wave, but no unused eligible boss design was found in End range {phaseEndMinCost:F0}..{phaseEndMaxCost:F0}.");
                return;
            }
            bossWaveThisWave = true;
            if (config.usedBossDesigns == null) config.usedBossDesigns = new List<string>();
            config.usedBossDesigns.Add(bossDesignThisWave.Name);
            AdventureSaveData.SaveCurrentModData(config);
            float bossCost = (float)bossDesignThisWave.GetBlueprintFile().MaterialCost;
            AdvLogger.LogInfo($"[AdventurePatch Wavemode] Wave {currentWave} BOSS wave: selected '{bossDesignThisWave.Name}' (cost {bossCost:F0}, End/LargeEnemies range {phaseEndMinCost:F0}..{phaseEndMaxCost:F0}, speed {bossDesignThisWave.CSI.TopSpeed:F0}m/s); blacklist now has {config.usedBossDesigns.Count} design(s).");
            NetworkedInfoStore.Add($"Wave {currentWave} BOSS: {bossDesignThisWave.Name}!", 6f);
        }

        private static bool TrySpawnPendingSurviveBoss()
        {
            if (bossDesignThisWave == null || bossSpawnedThisWave) return false;
            if (killQuotaMode || waveEscalationMode) return false;
            if (AdventurePatchUtils.GetEnemyCount() >= maxConcurrentEnemies) return false;
            var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
            if (config == null) return false;
            ApplyWaveSpawnSettings(config);
            float elapsed = Time.time - waveStartTime;
            AdvLogger.LogInfo($"[AdventurePatch Wavemode] Spawning dedicated Survive boss '{bossDesignThisWave.Name}' at {elapsed:F0}s / {waveDuration:F0}s (single-enemy boss wave).");
            bool spawned = AdventurePatchUtils.SpawnEnemyDesign(bossDesignThisWave, minCost, maxCost);
            if (!spawned) return false;
            bossSpawnedThisWave = true;
            lastEnemySpawn = Time.time;
            spawnDeadline = -1f;
            spawnCycleInitialDelay = 0f;
            waveSpawnedEnemyCount++;
            waveSpawnedEnemyCostTotal += lastSpawnedEnemyCost;
            TrackNewestEnemy();
            NetworkedInfoStore.Add($"Boss '{bossDesignThisWave.Name}' has arrived!", 6f);
            return true;
        }

        private static float GetActualAdventureDifficulty()
        {
            try
            {
                var adventure = InstanceSpecification.i?.Adventure;
                if (adventure != null) return Mathf.Max(0.1f, adventure.WarpPlaneDifficulty);
            }
            catch
            {
            }
            return 1f;
        }

        private static float GetEscalationOvercap(float difficulty)
        {
            return Mathf.Max(0f, difficulty - EscalationInfiniteScalingThreshold);
        }

        private static int GetEscalationBonusEnemies(float difficulty)
        {
            return Mathf.Max(0, Mathf.FloorToInt(GetEscalationOvercap(difficulty) * EscalationExtraEnemyPerOvercap));
        }

        private static float GetEscalationAliveEnemyCostCapMultiplier(float difficulty)
        {
            return EscalationAliveEnemyCostCapMultiplier + GetEscalationOvercap(difficulty) * EscalationOvercapAliveCostCapFactor;
        }

        private static float GetLivingEnemyCostDelayMultiplier(float livingEnemyCost)
        {
            if (effectivePlayerTeamCost <= 0f || livingEnemyCost <= 0f) return 1f;
            float ratio = livingEnemyCost / effectivePlayerTeamCost;
            if (ratio <= LivingEnemyCostFreeRatio) return 1f;
            float multiplier = 1f + (ratio - LivingEnemyCostFreeRatio) * LivingEnemyCostDelayStrength;
            return Mathf.Min(LivingEnemyCostDelayMaxMultiplier, multiplier);
        }

        private static float GetLivingEnemyCost()
        {
            float total = 0f;
            foreach (KeyValuePair<MainConstruct, float> enemyCost in enemyCraftCosts)
            {
                if (enemyCost.Key != null && !enemyCost.Key.Destroyed)
                {
                    total += enemyCost.Value;
                }
            }
            return total;
        }

        /// <summary>
        /// Escalation mode spawn gate: the 1.5x player effective-cost cap applies to the total cost of
        /// enemies currently alive, not to plan selection. At least one enemy may always be spawned when
        /// none are alive so a wave cannot deadlock on a single expensive pick.
        /// </summary>
        private static bool EscalationAliveEnemyCostAllows(float nextEnemyCost)
        {
            float cap = effectivePlayerTeamCost * GetEscalationAliveEnemyCostCapMultiplier(currentWaveDifficultyLevel);
            if (cap <= 0f) return true;
            float living = GetLivingEnemyCost();
            if (living >= cap - 0.001f) return false;
            if (living > 0.001f && living + nextEnemyCost > cap + 0.001f) return false;
            return true;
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
            try
            {
                if (!ProfileManager.Instance.GetModule<AP_MConfig>().waveMode) { return; }
                AP_SyncRpc.TriggerActivation(AP_Activation.WaveStart);
            }
            catch
            {
                AdvLogger.LogInfo("[AdventurePatch Wavemode] Unable to start Wavemode");
            }
        }

        /// <summary>Host-only local wave start (called by the activation handler).</summary>
        public static void StartWaveLocal()
        {
            try
            {
                if (!ProfileManager.Instance.GetModule<AP_MConfig>().waveMode) { return; }
                if (!Net.IsClient) Instance.StartWave();
            }
            catch
            {
                AdvLogger.LogInfo("[AdventurePatch Wavemode] Unable to start Wavemode");
            }
        }

        /// <summary>Stops the wave locally (host, or local cleanup when leaving the game).</summary>
        public static void StopWaveMode()
        {
            if (_instance != null)
                _instance.StopWave();
        }

        /// <summary>Synced entry point for the stop-wave button/keybind: clients ask the host, the host broadcasts.</summary>
        public static void RequestStopWaveMode()
        {
            AP_SyncRpc.TriggerActivation(AP_Activation.WaveStop);
        }

        /// <summary>Client side of a host wave stop: clear local wave state without triggering another repair request.</summary>
        public static void ApplyStopWaveFromHost()
        {
            if (Net.IsServer) return;
            try
            {
                if (_instance != null)
                {
                    isWaveActive = false;
                    if (_instance.waveCoroutine != null)
                    {
                        _instance.StopCoroutine(_instance.waveCoroutine);
                        _instance.waveCoroutine = null;
                    }
                    activeEnemies.Clear();
                    enemyCraftCosts.Clear();
                    enemyCraftNames.Clear();
                    plannedSpawnList = null;
                    playerCraftStates.Clear();
                }
                nextWaveStartTime = -1f;
                nextWaveCountdownDuration = 0f;
                lastNextWaveNotifyRemaining = -1;
                WaveProgressBar.ApplyFromHost(false, 0, currentWave, "");
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Wave {currentWave} stopped by host.");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Failed to apply host wave stop: {ex.Message}");
            }
        }

        public static void setWaveCount(int waveCount) {
            currentWave = waveCount;
            if (waveCount == 0)
            {
                escalationRewardMultiplier = 1f;
                retryFromPreDefeat = false;
                bossWaveThisWave = false;
                bossDesignThisWave = null;
                bossSpawnedThisWave = false;
                CancelNextWaveCountdown(false);
                WavePreDefeatScreen.Clear();
            }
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
            if (WavePreDefeatScreen.Active) return;
            CancelNextWaveCountdown(false);
            factionToSpawn = null; //clear faction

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
            waveSpawnedEnemyCount = 0;
            waveSpawnedEnemyCostTotal = 0f;
            plannedSpawnList = null;
            waveEnemyBudget = 0f;
            destroyedEnemyCost = 0f;
            killRepairSalvage = 0f;
            requiredDestroyedCost = 0f;
            waveKillFraction = 0.5f;
            enemyCraftCosts.Clear();
            enemyCraftNames.Clear();
            killQuotaMode = config.waveKillQuota;
            waveEscalationMode = config.waveEscalationMode && !killQuotaMode;
            if (retryFromPreDefeat)
            {
                retryFromPreDefeat = false;
                // escalationRewardMultiplier stays at 0.5 for the retried difficulty.
            }
            else
            {
                escalationRewardMultiplier = 1f;
            }
            if (waveEscalationMode)
            {
                // Auto-increase mode uses the actual adventure difficulty, never a shadow value.
                currentWaveDifficultyLevel = GetActualAdventureDifficulty();
            }
            lastEnemyDeathTime = -999f;
            spawnDeadline = -1f;
            spawnCycleInitialDelay = 0f;
            AdvLogger.LogInfo($"[AdventurePatch KillRepair] Wave {currentWave} start: killQuotaMode={killQuotaMode}, escalationMode={waveEscalationMode}, killRepairPercent={config.killQuotaKillRepairPercent}, salvageReset={killRepairSalvage}");
            activeEnemies.Clear();
            isWaveActive = true;
            waveStartTime = Time.time;
            lastQuotaNotificationTime = Time.time;
            _combatDamageSeen = false;
            lastCombatTime = Time.time;
            maxWaveSpawnRange = 0f;
            lastSpawnedSegment = -1;
            chooseWaveEncounter();
            InitializePlayerCraftCombatTracking();
            SelectBossForWave(config);

            if (killQuotaMode)
            {
                // Quota count comes from the Wave size slider (boss waves are a single boss instead).
                // Danger Level does not affect it.
                float effectiveTeamCost = effectivePlayerTeamCost;
                int baseQuota = Mathf.Clamp(config.waveEnemyQuota, 1, 50);
                int quotaRequest = baseQuota;
                int candidateCount;
                if (bossDesignThisWave != null)
                {
                    // Dedicated boss wave: one single boss enemy, no escort / normal quota.
                    float bossCost = (float)bossDesignThisWave.GetBlueprintFile().MaterialCost;
                    plannedSpawnList = new List<AdventurePatchUtils.WavePlanEntry>
                    {
                        new AdventurePatchUtils.WavePlanEntry
                        {
                            Design = bossDesignThisWave,
                            Cost = bossCost,
                            Segment = 0,
                            IsBoss = true
                        }
                    };
                    candidateCount = 1;
                    enemiesToSpawn = 1;
                    waveEnemyBudget = bossCost;
                    AdvLogger.LogInfo($"[AdventurePatch Wavemode] Dedicated boss wave {currentWave}: single boss '{bossDesignThisWave.Name}' (cost {bossCost:F0}), no normal wave-size quota.");
                }
                else
                {
                    plannedSpawnList = AdventurePatchUtils.BuildWaveSpawnPlan(minCost, maxCost, quotaRequest, out candidateCount);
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
                }
                waveKillFraction = KillFractionForDifficulty(config.difficultyLevel);
                requiredDestroyedCost = waveEnemyBudget * waveKillFraction;
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Kill Quota plan: {enemiesToSpawn} scheduled ({candidateCount} candidates, wave size {baseQuota}, team cost {playerTeamCost:F0}, effective {effectiveTeamCost:F0}), enemy budget {waveEnemyBudget:F0} materials, need {waveKillFraction * 100f:F0}% ({requiredDestroyedCost:F0} materials) destroyed.");
            }
            else if (waveEscalationMode)
            {
                int baseQuota = Mathf.Clamp(config.waveEnemyQuota, 1, 50);
                int bonusEnemies = GetEscalationBonusEnemies(currentWaveDifficultyLevel);
                int quotaRequest = baseQuota + bonusEnemies;
                float capMultiplier = GetEscalationAliveEnemyCostCapMultiplier(currentWaveDifficultyLevel);
                float aliveEnemyCap = effectivePlayerTeamCost * capMultiplier;
                plannedSpawnList = AdventurePatchUtils.BuildEscalationSpawnPlan(currentWaveDifficultyLevel, quotaRequest, out int candidateCount);
                if (plannedSpawnList.Count > 0)
                {
                    enemiesToSpawn = plannedSpawnList.Count;
                    for (int i = 0; i < plannedSpawnList.Count; i++)
                    {
                        waveEnemyBudget += plannedSpawnList[i].Cost;
                    }
                }
                else
                {
                    plannedSpawnList = null;
                    enemiesToSpawn = 0;
                }
                float overcap = GetEscalationOvercap(currentWaveDifficultyLevel);
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Escalation plan: actual adventure difficulty {currentWaveDifficultyLevel:F0} (+{Mathf.Clamp(config.waveDifficultyIncreasePerWave, 1, 15)}/wave), overcap {overcap:F0}, {enemiesToSpawn} enemies scheduled (base {baseQuota} + overcap bonus {bonusEnemies}, candidates {candidateCount}), alive enemy cost cap {aliveEnemyCap:F0} (x{capMultiplier:F2}), budget {waveEnemyBudget:F0}.");
            }
            else
            {
                enemiesToSpawn = bossDesignThisWave != null ? 1 : 20;
            }
            ApplyCurrentPhaseNumbers();
            UpdateWaveProgressBarHostState();
            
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
            else if (waveEscalationMode)
            {
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Wave {currentWave} started! Wave mode: Escalating difficulty {currentWaveDifficultyLevel:F0}. Defeat {enemiesToSpawn} enemies.");
                NetworkedInfoStore.Add($"Wave {currentWave} Started! Difficulty {currentWaveDifficultyLevel:F0}. Defeat {enemiesToSpawn} enemies.", 5f);
            }
            else if (bossDesignThisWave != null)
            {
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Wave {currentWave} started! Wave mode: Survive {waveDuration}s BOSS wave - single boss '{bossDesignThisWave.Name}'.");
                NetworkedInfoStore.Add($"Wave {currentWave} BOSS wave! Defeat '{bossDesignThisWave.Name}'!", 5f);
            }
            else
            {
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Wave {currentWave} started! Wave mode: Survive {waveDuration}s (hack and slay). Spawn {enemiesToSpawn} enemies over {waveDuration}s");
                NetworkedInfoStore.Add($"Wave {currentWave} Started! Defeat enemies and survive {waveDuration}s", 5f);
            }
        }
        private static void ApplyPhaseProfile(int profile)
        {
            if (profile == 0)
            {
                lowRangeMin = ProfileSmallLow;
                highRangeMin = ProfileSmallHigh;
                rangeWidth = ProfileSmallWidth;
                baseDelay = ProfileSmallBaseDelay;
                bonusTimePerEnemy = ProfileSmallBonusPerEnemy;
                maxConcurrentEnemies = ProfileSmallMaxConcurrent;
            }
            else if (profile == 2)
            {
                lowRangeMin = ProfileLargeLow;
                highRangeMin = ProfileLargeHigh;
                rangeWidth = ProfileLargeWidth;
                baseDelay = ProfileLargeBaseDelay;
                bonusTimePerEnemy = ProfileLargeBonusPerEnemy;
                maxConcurrentEnemies = ProfileLargeMaxConcurrent;
            }
            else
            {
                lowRangeMin = ProfileNormalLow;
                highRangeMin = ProfileNormalHigh;
                rangeWidth = ProfileNormalWidth;
                baseDelay = ProfileNormalBaseDelay;
                bonusTimePerEnemy = ProfileNormalBonusPerEnemy;
                maxConcurrentEnemies = ProfileNormalMaxConcurrent;
            }
        }

        /// <summary>Applies the numeric profile matching the current tower-defense phase.</summary>
        private static void ApplyCurrentPhaseNumbers()
        {
            if (waveEscalationMode)
            {
                ApplyPhaseProfile(1);
                return;
            }
            string phase = CurrentWavePhaseName;
            if (bossWaveThisWave || phase.StartsWith("Finale"))
            {
                ApplyPhaseProfile(2);
            }
            else if (phase.StartsWith("Opening"))
            {
                ApplyPhaseProfile(0);
            }
            else
            {
                ApplyPhaseProfile(1);
            }
            if (maxConcurrentEnemies != lastAppliedMaxEnemies)
            {
                lastAppliedMaxEnemies = maxConcurrentEnemies;
                var cfg = ProfileManager.Instance?.GetModule<AP_MConfig>();
                if (cfg != null) cfg.MaxEnemyCount = (uint)maxConcurrentEnemies;
            }
        }

        private static void ApplyDefaultWaveNumbers()
        {
            ApplyPhaseProfile(1);
        }

        private static void chooseWaveEncounter()
        {
            effectivePlayerTeamCost = AdventurePatchUtils.CalculatePlayerTeamCost(out int playerCraftCount, out float rawCost);
            playerTeamCost = rawCost;
            float quotaCostReduction = 0f;
            if (killQuotaMode)
            {
                var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
                if (config != null)
                {
                    quotaCostReduction = Mathf.Clamp(config.killQuotaCostReduction, 0f, 100f) / 100f;
                    effectivePlayerTeamCost *= (1f - quotaCostReduction);
                }
            }
            string reductionText = quotaCostReduction > 0f ? $", Kill Quota cost reduction: -{quotaCostReduction * 100f:F0}%" : "";
            AdvLogger.LogInfo($"[AdventurePatch Wavemode] Preparing wave {currentWave} (boss/normal with 3-phase tower-defense pacing), player craft cost: {playerTeamCost:F0} from {playerCraftCount} craft, effective: {effectivePlayerTeamCost:F0}{reductionText}");
            AdventurePatchUtils.GetPlayerTypeCosts(out float shipCost, out float flyingCost, out float submarineCost);
            AdventurePatchUtils.EnemyTypePreference typePref = AdventurePatchUtils.GetEnemyTypePreference();
            AdvLogger.LogInfo($"[AdventurePatch Wavemode] Player craft types by altitude: shipCost={shipCost:F0}, flyingCost={flyingCost:F0}, submarineCost={submarineCost:F0}; enemy multipliers ship={typePref.Ship:F2}, flying={typePref.Flying:F2}, submarine={typePref.Submarine:F2}");
            ApplyDefaultWaveNumbers();
            CalculateRanges();
        }
        private static void CalculateRanges()
        {
            float scaleCost = effectivePlayerTeamCost;
            float difficulty = AdventurePatchUtils.CalculateDifficulty(scaleCost);
            difficultyFromCost = difficulty;
            float costFraction = Mathf.Clamp01(scaleCost / 75000);
            float difficultyFraction = Mathf.Clamp01(difficulty / 100);
            float doubleSpawnFraction = Mathf.Clamp01(difficulty / 40);
            doubleSpawnChance = Mathf.Lerp(0.6f, 1f, doubleSpawnFraction);
            float lowCostFactor = Mathf.Lerp(1.4f, 1f, costFraction);

            float planetFactor = 1f;
            if (Planet.i.File.Header.Name.ToString().ToLower() == "adventure randomizer".ToLower())
            {
                AdvLogger.LogInfo("Detected adventure randomiser planet successfully!");
                planetFactor = 0.8f;
            }
            float widthReduction = 0f;
            var widthConfig = ProfileManager.Instance?.GetModule<AP_MConfig>();
            if (widthConfig != null)
            {
                widthReduction = Mathf.Clamp(widthConfig.waveRangeWidthReduction, 0f, 0.15f);
            }

            float rangeDifficultyScale = 1f / difficultyFactor;
            float waveThreat = GetWaveCountThreatMultiplier();

            void ComputeProfileRange(float low, float high, float width, out float lowCost, out float highCost)
            {
                float effectiveWidth = Mathf.Max(0.01f, width - widthReduction);
                float min = Mathf.Lerp(low, high, difficultyFraction);
                float max = Mathf.Lerp(low + effectiveWidth, high + effectiveWidth, difficultyFraction);
                if (scaleCost < 75000f)
                {
                    lowCost = Mathf.Lerp(5000f, 20000f, costFraction) * waveThreat;
                }
                else
                {
                    lowCost = min * scaleCost * rangeDifficultyScale * lowCostFactor * planetFactor * waveThreat;
                }
                highCost = max * scaleCost * rangeDifficultyScale * lowCostFactor * planetFactor * waveThreat;
                if (highCost < 20000f)
                {
                    highCost = Math.Max(lowCost * 1.5f, 20000f);
                }
            }

            // Phase profiles use the old SmallEnemies / Normal / LargeEnemies numbers.
            ComputeProfileRange(ProfileSmallLow, ProfileSmallHigh, ProfileSmallWidth, out phaseOpenMinCost, out phaseOpenMaxCost);
            ComputeProfileRange(ProfileNormalLow, ProfileNormalHigh, ProfileNormalWidth, out phaseMidMinCost, out phaseMidMaxCost);
            ComputeProfileRange(ProfileLargeLow, ProfileLargeHigh, ProfileLargeWidth, out phaseEndMinCost, out phaseEndMaxCost);

            // Full selection range (Kill Quota plan / boss selection) spans all three phase profiles.
            minCost = Mathf.Min(phaseOpenMinCost, Mathf.Min(phaseMidMinCost, phaseEndMinCost));
            maxCost = Mathf.Max(phaseOpenMaxCost, Mathf.Max(phaseMidMaxCost, phaseEndMaxCost));
            ApplyCurrentPhaseNumbers();

            debugRangesText = $"difficulty: {difficulty:F2}, wave ramp: x{waveThreat:F2}, range scale: {rangeDifficultyScale:F2}";
            AdvLogger.LogInfo($"[AdventurePatch Wavemode] Phase ranges after all factors: {DebugPhaseRangesText}; full selection range {minCost:F0}..{maxCost:F0}, difficulty: {difficulty:F2}, wave ramp: x{waveThreat:F2}, cost: {scaleCost:F2} (raw {playerTeamCost:F2}), range scale: {rangeDifficultyScale:F2}");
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
            if ((killQuotaMode || waveEscalationMode) && enemiesSpawnedThisWave >= enemiesToSpawn)
                return;

            // Dedicated Survive boss wave: spawn the single boss and no normal wave enemies.
            if (!killQuotaMode && !waveEscalationMode && bossWaveThisWave)
            {
                if (!bossSpawnedThisWave) TrySpawnPendingSurviveBoss();
                return;
            }

            if (Time.time - lastEnemyDeathTime < EnemyDeathSpawnLockSeconds)
                return;

            // Recalculate from the current living enemies before checking the cooldown, so any kill
            // since the last update is reflected immediately. The 10s death lock above is separate.
            ApplyCurrentPhaseNumbers();
            int enemyCount = AdventurePatchUtils.GetEnemyCount();
            RecalculateSpawnDelay(enemyCount);
            if (Time.time - lastEnemySpawn <= spawnDelay)
                return;

            if (enemyCount >= maxConcurrentEnemies)
                return;

            float random = UnityEngine.Random.Range(0f, 1f);

            // doubleSpawnChance is the threshold (0.6..1), so the base multi-spawn chance is 1 - threshold.
            // Multiply both double and triple odds by a steep penalty for every enemy already present.
            float baseMultiChance = Mathf.Clamp01(1f - doubleSpawnChance);
            float baseTripleChance = Mathf.Clamp01(1f - Mathf.Sqrt(doubleSpawnChance));
            float countFactor = enemyCount < MultiSpawnEnemyThreshold
                ? Mathf.Pow(MultiSpawnChancePenaltyPerEnemy, enemyCount)
                : 0f;
            float multiChance = baseMultiChance * countFactor;
            float tripleChance = baseTripleChance * countFactor;

            int spawnAmount = 1;

            if (waveEscalationMode)
            {
                // Escalation mode always spawns one enemy per spawn event (no double/triple spawns).
            }
            else if (bossWaveThisWave)
            {
                // Dedicated boss wave uses a single spawn only.
            }
            else if (enemyCount >= MultiSpawnEnemyThreshold)
            {
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Multi spawn skipped: {enemyCount} enemies present (threshold {MultiSpawnEnemyThreshold}).");
            }
            else if (random >= multiChance)
            {
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Random below multi-spawn chance: {random:F3}/{multiChance:F3} (enemies: {enemyCount}, count factor: {countFactor:F3})");
            }
            else
            {
                int room = maxConcurrentEnemies - enemyCount;
                if (random < tripleChance && room >= 3)
                {
                    AdvLogger.LogInfo($"[AdventurePatch Wavemode] Triple Spawn! Random/Chance: {random:F3}/{tripleChance:F3} (enemies: {enemyCount})");
                    NetworkedInfoStore.Add("spawning three enemies instead of one!");
                    spawnAmount = 3;
                }
                else if (room >= 2)
                {
                    AdvLogger.LogInfo($"[AdventurePatch Wavemode] Double Spawn! Random/Chance: {random:F3}/{multiChance:F3} (enemies: {enemyCount})");
                    NetworkedInfoStore.Add("spawning two enemies instead of one!");
                    spawnAmount = 2;
                }
                else
                {
                    AdvLogger.LogInfo("[AdventurePatch Wavemode] Multi spawn skipped: not enough room under the concurrent enemy cap.");
                }
            }

            if ((killQuotaMode || waveEscalationMode) && plannedSpawnList != null)
            {
                SpawnPlannedEnemies(spawnAmount);
            }
            else
            {
                for (int i = 0; i < spawnAmount; i++)
                {
                    if ((killQuotaMode || waveEscalationMode) && enemiesSpawnedThisWave >= enemiesToSpawn)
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
                // Survive mode ends when the timer runs out (handled in Update). Kill quota and
                // escalation modes have no time limit: spawning stops once the whole quota has
                // been spawned and the wave ends when the remaining enemies are gone.
                if (!killQuotaMode && !waveEscalationMode && Time.time >= waveEndTime) break;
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
                if (waveEscalationMode && !EscalationAliveEnemyCostAllows(entry.Cost))
                {
                    AdvLogger.LogInfo($"[AdventurePatch Wavemode] Escalation spawn delayed: alive enemy cost {GetLivingEnemyCost():F0} + next {entry.Cost:F0} would exceed cap {effectivePlayerTeamCost * GetEscalationAliveEnemyCostCapMultiplier(currentWaveDifficultyLevel):F0}.");
                    return false;
                }
                ApplyWaveSpawnSettings(config);
                int activeEnemyCount = AdventurePatchUtils.GetEnemyCount();
                bool spawned = AdventurePatchUtils.SpawnEnemyDesign(entry.Design, minCost, maxCost);
                lastEnemySpawn = Time.time;
                spawnDeadline = -1f;
                spawnCycleInitialDelay = 0f;
                if (!spawned)
                {
                    AdvLogger.LogInfo("[AdventurePatch Wavemode] Planned enemy spawn was blocked or failed; will retry the same planned enemy.");
                    return false;
                }
                lastSpawnedSegment = entry.Segment;
                if (plannedSpawnList != null) plannedSpawnList.Remove(entry);
                enemiesSpawnedThisWave++;
                waveSpawnedEnemyCount++;
                waveSpawnedEnemyCostTotal += lastSpawnedEnemyCost > 0f ? lastSpawnedEnemyCost : entry.Cost;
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
            int room = maxConcurrentEnemies - AdventurePatchUtils.GetEnemyCount();
            if (room <= 0) return;
            if (spawnAmount > room) spawnAmount = room;
            if (spawnAmount <= 1)
            {
                SpawnPlannedEntry(plannedSpawnList[0]);
                return;
            }
            try
            {
                // Pick from the front of the already phase-ordered, within-phase-shuffled plan so
                // multi-spawn does not re-sort enemies back into rising cost order.
                List<AdventurePatchUtils.WavePlanEntry> chosen = new List<AdventurePatchUtils.WavePlanEntry>();
                foreach (var entry in plannedSpawnList)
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

                if ((killQuotaMode || waveEscalationMode) && plannedSpawnList != null)
                {
                    if (plannedSpawnList.Count == 0)
                    {
                        AdvLogger.LogInfo("[AdventurePatch Wavemode] Predetermined wave list exhausted; no more enemies to spawn.");
                        return false;
                    }
                    return SpawnPlannedEntry(plannedSpawnList[0]);
                }
                if (waveEscalationMode)
                {
                    AdvLogger.LogInfo("[AdventurePatch Wavemode] Escalation wave has no planned candidates; no enemy to spawn.");
                    return false;
                }

                ApplyWaveSpawnSettings(config);

                int activeEnemyCount = AdventurePatchUtils.GetEnemyCount();
                float spawnMinCost;
                float spawnMaxCost;
                GetLiveSpawnCostRange(out spawnMinCost, out spawnMaxCost);
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] starting spawn next (tower-defense band {spawnMinCost:F0}..{spawnMaxCost:F0} of {minCost:F0}..{maxCost:F0})");
                //AdventureModeProgression.SpawnAForce();
                bool spawned = AdventurePatchUtils.SpawnEnemyCostRange(spawnMinCost, spawnMaxCost);
                lastEnemySpawn = Time.time;
                spawnDeadline = -1f;
                spawnCycleInitialDelay = 0f;
                if (!spawned)
                {
                    AdvLogger.LogInfo("[AdventurePatch Wavemode] Spawn attempt produced no enemy (no design in cost range or spawn limit reached); will retry.");
                    return false;
                }
                if (lastSpawnSegments != null && lastSpawnSegments.Count > 0)
                {
                    lastSpawnedSegment = lastSpawnSegments[0];
                }
                if (killQuotaMode)
                {
                    enemiesSpawnedThisWave++;
                }
                waveSpawnedEnemyCount++;
                waveSpawnedEnemyCostTotal += lastSpawnedEnemyCost;
                TrackNewestEnemy();

                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Spawned enemy (mincost: {spawnMinCost}, maxcost: {spawnMaxCost}, Wave {currentWave} Difficultyfactor: {difficultyFactor}) {timeInWave}s into the Wave while {activeEnemyCount} enemies were present. Quota spawned: {enemiesSpawnedThisWave}/{enemiesToSpawn}");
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
            enemyCraftNames[construct] = GetSafeEnemyName(construct);
        }

        private static string GetSafeEnemyName(MainConstruct construct)
        {
            if (construct == null) return "null";
            string name;
            if (enemyCraftNames.TryGetValue(construct, out name) && !string.IsNullOrEmpty(name)) return name;
            try
            {
                var force = construct.GetForce();
                if (force != null && !string.IsNullOrEmpty(force.Name)) return force.Name;
            }
            catch
            {
            }
            return construct.GetType().Name;
        }

        /// <summary>Progress towards winning the round (0-100): destroyed cost relative to the required threshold.</summary>
        private static int GetWinProgressPercent()
        {
            if (requiredDestroyedCost <= 0f) return 0;
            return Mathf.Clamp(Mathf.FloorToInt(destroyedEnemyCost / requiredDestroyedCost * 100f), 0, 100);
        }

        private static string GetWaveTypeProgressSuffix()
        {
            if (waveEscalationMode) return "";
            if (bossWaveThisWave) return " [Boss]";
            switch (CurrentWavePhaseName)
            {
                case "Opening (small)": return " [Opening]";
                case "Middle (medium spread)": return " [Middle]";
                case "Finale (large)": return " [Finale]";
                default: return "";
            }
        }

        /// <summary>Pushes the progress bar state and label for the active wave mode to the HUD/sync.</summary>
        private static void UpdateWaveProgressBarHostState()
        {
            if (Net.IsClient || !isWaveActive) return;
            if (killQuotaMode)
            {
                int percent = GetWinProgressPercent();
                WaveProgressBar.SetHostState(true, percent, currentWave, $"Wave {currentWave}{GetWaveTypeProgressSuffix()}: {percent}% Complete");
            }
            else if (waveEscalationMode)
            {
                int percent = enemiesToSpawn > 0
                    ? Mathf.Clamp(Mathf.FloorToInt((float)enemiesKilled / enemiesToSpawn * 100f), 0, 100)
                    : 0;
                WaveProgressBar.SetHostState(true, percent, currentWave,
                    $"Difficulty {currentWaveDifficultyLevel:F0}: {enemiesKilled}/{enemiesToSpawn} enemies defeated ({percent}%)");
            }
            else
            {
                float elapsed = Mathf.Max(0f, Time.time - waveStartTime);
                int percent = Mathf.Clamp(Mathf.FloorToInt(elapsed / Mathf.Max(1f, waveDuration) * 100f), 0, 100);
                int remaining = Mathf.Max(0, Mathf.CeilToInt(waveDuration - elapsed));
                WaveProgressBar.SetHostState(true, percent, currentWave,
                    $"Wave {currentWave}{GetWaveTypeProgressSuffix()}: {percent}% Time ({remaining / 60}:{remaining % 60:00} left)");
            }
        }

        /// <summary>Ends the current wave as failed (no reward).</summary>
        private void FailWave(string reason)
        {
            if (!isWaveActive) return;
            if (Net.IsClient) return;
            isWaveActive = false;
            CancelNextWaveCountdown(false);
            if (waveCoroutine != null)
            {
                StopCoroutine(waveCoroutine);
                waveCoroutine = null;
            }
            CleanupRemainingEnemies();
            AdvLogger.LogInfo($"[AdventurePatch Wavemode] Wave {currentWave} failed: {reason}.");
            NetworkedInfoStore.Add($"Wave {currentWave} failed: {reason}.", 5f);
            if (Net.IsServer)
            {
                AP_SyncRpc.BroadcastActivation(AP_Activation.WaveStop, "");
            }
            calculateRepaircostAndRepair();
        }

        /// <summary>
        /// Escalating-mode failure/stop with crippled craft: ends the wave without raising the difficulty
        /// and shows the pre-defeat screen on every modded player.
        /// </summary>
        private static void TriggerEscalationPreDefeat(string reason)
        {
            if (!isWaveActive) return;
            if (Net.IsClient) return;
            isWaveActive = false;
            CancelNextWaveCountdown(false);
            if (_instance != null && _instance.waveCoroutine != null)
            {
                _instance.StopCoroutine(_instance.waveCoroutine);
                _instance.waveCoroutine = null;
            }
            if (_instance != null)
            {
                _instance.CleanupRemainingEnemies();
            }
            AdvLogger.LogInfo($"[AdventurePatch Wavemode] Pre-defeat at escalation difficulty {currentWaveDifficultyLevel:F0}: {reason}. Difficulty is not increased.");
            WavePreDefeatScreen.Show(currentWaveDifficultyLevel, true, "");
            if (Net.IsServer)
            {
                AP_SyncRpc.BroadcastActivation(AP_Activation.WaveStop, "");
            }
            AP_SyncRpc.SendPreDefeatToClients(true, currentWaveDifficultyLevel, true, "");
            NetworkedInfoStore.Add($"Pre-defeat at difficulty {currentWaveDifficultyLevel:F0}! Difficulty not increased. Try again for a free repair; the reward is halved.", 6f);
        }

        /// <summary>
        /// Wave Defense mode: replaces the vanilla adventure defeat screen with the pre-defeat screen
        /// and restores an allied craft so the run can continue (last alive craft or the adventure raft).
        /// </summary>
        public static void HandleWaveDefenseLosingCondition()
        {
            if (Net.IsClient) return;
            var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
            if (config == null || !config.waveMode) return;
            if (WavePreDefeatScreen.Active) return;

            if (isWaveActive)
            {
                isWaveActive = false;
                CancelNextWaveCountdown(false);
                if (_instance != null && _instance.waveCoroutine != null)
                {
                    _instance.StopCoroutine(_instance.waveCoroutine);
                    _instance.waveCoroutine = null;
                }
                if (_instance != null)
                {
                    _instance.CleanupRemainingEnemies();
                }
                if (Net.IsServer)
                {
                    AP_SyncRpc.BroadcastActivation(AP_Activation.WaveStop, "");
                }
            }
            else if (nextWaveStartTime >= 0f)
            {
                CancelNextWaveCountdown();
                if (Net.IsServer)
                {
                    AP_SyncRpc.BroadcastActivation(AP_Activation.WaveStop, "");
                }
            }

            string restoreNote = WaveDefenseRespawn.RestoreLastAlliedCraftOrRaft();
            bool escalation = waveEscalationMode || (config.waveEscalationMode && !config.waveKillQuota);
            float difficulty = escalation ? GetActualAdventureDifficulty() : 0f;
            WavePreDefeatScreen.Show(difficulty, escalation, restoreNote);
            AP_SyncRpc.SendPreDefeatToClients(true, difficulty, escalation, restoreNote);
            AdvLogger.LogInfo($"[AdventurePatch Wavemode] Wave Defense losing condition intercepted ({restoreNote}); showing pre-defeat screen.");
            NetworkedInfoStore.Add($"Wave Defense defeat intercepted: {restoreNote} Press Try Again to repair and restart.", 6f);
        }

        /// <summary>Total material available in player faction commodities.</summary>
        public static double GetPlayerCommodityMaterials()
        {
            try
            {
                InstanceFaction faction = InstanceSpecification.i?.GetFirstActivePlayerFaction(true);
                return faction?.ResourceStore?.Material?.Quantity ?? 0.0;
            }
            catch
            {
                return 0.0;
            }
        }

        /// <summary>Total material stocked inside all allied craft (force resource stores).</summary>
        public static double GetPlayerStockedMaterials()
        {
            double total = 0.0;
            try
            {
                HashSet<Force> seen = new HashSet<Force>();
                for (int i = 0; i < StaticConstructablesManager.Constructables.Count; i++)
                {
                    MainConstruct construct = StaticConstructablesManager.Constructables[i];
                    if (construct == null || construct.Destroyed) continue;
                    if (construct.GetTeam() != GAME_STATE.MyTeam) continue;
                    Force force = construct.GetForce();
                    if (force == null || force.Deleted || !seen.Add(force)) continue;
                    if (force.ResourceStore != null)
                    {
                        total += force.ResourceStore.iMaterial.Quantity;
                    }
                }
            }
            catch
            {
            }
            return total;
        }

        private static void TakePlayerStockedMaterials(double amount, Force excludeForce)
        {
            double remaining = amount;
            HashSet<Force> seen = new HashSet<Force>();
            for (int i = 0; i < StaticConstructablesManager.Constructables.Count && remaining > 0.001; i++)
            {
                MainConstruct construct = StaticConstructablesManager.Constructables[i];
                if (construct == null || construct.Destroyed) continue;
                if (construct.GetTeam() != GAME_STATE.MyTeam) continue;
                Force force = construct.GetForce();
                if (force == null || force.Deleted || force == excludeForce || !seen.Add(force)) continue;
                if (force.ResourceStore == null) continue;
                double available = force.ResourceStore.iMaterial.Quantity;
                if (available <= 0.001) continue;
                float take = (float)Math.Min(available, remaining);
                if (take > 0f && force.ResourceStore.TakeIfAvailable(take))
                {
                    remaining -= take;
                    AdvLogger.LogInfo($"[AdventurePatch LoadCraft] Took {take:F0} stocked material from '{force.Name}'.");
                }
            }
            if (remaining > 0.001)
            {
                AdvLogger.LogInfo($"[AdventurePatch LoadCraft] Warning: could not take full stocked payment; {remaining:F0} materials remained.");
            }
        }

        /// <summary>
        /// Host: loads a blueprint craft as a new allied vehicle. Payment is chosen automatically:
        /// commodities if they can cover the full cost, otherwise stocked material in allied craft
        /// (or a combination if the total across both is enough). Refuses if the total cannot cover it.
        /// </summary>
        public static void HostTryLoadCraft(string relativePath)
        {
            if (Net.IsClient) return;
            if (string.IsNullOrEmpty(relativePath)) return;
            AdvLogger.LogInfo($"[AdventurePatch LoadCraft] Load requested: '{relativePath}'");
            try
            {
                Blueprint blueprint;
                double materialCost;
                string craftName;
                if (!NewAdventureStartingCraftPatch.TryLoadBlueprintForSpawning(relativePath, out blueprint, out materialCost, out craftName))
                {
                    string fail = $"Could not load craft blueprint '{relativePath}'.";
                    AdvLogger.LogInfo($"[AdventurePatch LoadCraft] {fail}");
                    NetworkedInfoStore.Add(fail, 6f);
                    return;
                }
                HostTryLoadCraftBlueprint(blueprint, craftName, materialCost);
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch LoadCraft] Failed to load craft: {ex}");
                NetworkedInfoStore.Add($"Failed to load craft: {ex.Message}", 5f);
            }
        }

        /// <summary>Host: deserialize a blueprint sent by a client and load/pay for it identically to a local request.</summary>
        public static void HostTryLoadCraftFromJson(string blueprintJson, string craftName)
        {
            if (Net.IsClient) return;
            if (string.IsNullOrEmpty(blueprintJson))
            {
                NetworkedInfoStore.Add("Could not load craft blueprint: no blueprint data was sent.", 6f);
                return;
            }
            try
            {
                Blueprint blueprint = JsonConvert.DeserializeObject<Blueprint>(blueprintJson, JsonConverters.Converters);
                if (blueprint == null)
                {
                    string fail = $"Could not read craft blueprint '{craftName}' sent by client.";
                    AdvLogger.LogInfo($"[AdventurePatch LoadCraft] {fail}");
                    NetworkedInfoStore.Add(fail, 6f);
                    return;
                }
                if (string.IsNullOrEmpty(craftName)) craftName = blueprint.blueprintName;
                if (string.IsNullOrEmpty(craftName)) craftName = "Loaded craft";
                blueprint.blueprintName = craftName;
                double materialCost = blueprint.CalculateResourceCost(ValueQueryType.SubsAndDrones).Material;
                AdvLogger.LogInfo($"[AdventurePatch LoadCraft] Received blueprint '{craftName}' from client ({blueprintJson.Length} chars, cost {materialCost:F0}).");
                HostTryLoadCraftBlueprint(blueprint, craftName, materialCost);
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch LoadCraft] Failed to deserialize client blueprint: {ex.Message}");
                NetworkedInfoStore.Add($"Failed to load craft blueprint sent by client: {ex.Message}", 6f);
            }
        }

        private static void HostTryLoadCraftBlueprint(Blueprint blueprint, string craftName, double materialCost)
        {
            InstanceFaction faction = InstanceSpecification.i?.GetFirstActivePlayerFaction(true);
            double commodities = GetPlayerCommodityMaterials();
            double stocked = GetPlayerStockedMaterials();
            double totalAvailable = commodities + stocked;
            if (totalAvailable + 0.001 < materialCost)
            {
                string msg = $"Cannot afford craft '{craftName}': costs {materialCost:F0} materials, but only {totalAvailable:F0} are available ({commodities:F0} commodities + {stocked:F0} stocked).";
                AdvLogger.LogInfo($"[AdventurePatch LoadCraft] {msg}");
                NetworkedInfoStore.Add(msg, 6f);
                try { GuiPopUp.Instance.Add(new PopupInfo("Cannot afford craft", msg)); } catch { }
                return;
            }

            bool commoditiesCover = commodities + 0.001 >= materialCost;
            bool stockedCover = stocked + 0.001 >= materialCost;

            Vector3d position;
            Quaternion rotation;
            ObjectId team;
            WaveDefenseRespawn.GetLoadedCraftSpawnPoint(out position, out rotation, out team);
            MainConstruct spawned = WaveDefenseRespawn.SpawnCraft(blueprint, craftName, position, rotation, team);
            if (spawned == null)
            {
                string msg = $"Failed to spawn craft '{craftName}'.";
                AdvLogger.LogInfo($"[AdventurePatch LoadCraft] {msg}");
                NetworkedInfoStore.Add(msg, 6f);
                return;
            }

            Force newForce = spawned.GetForce();
            string paymentSummary;
            if (commoditiesCover)
            {
                faction.ResourceStore.Material.Quantity -= materialCost;
                SyncResourcesToClients(faction);
                paymentSummary = "commodities";
            }
            else if (stockedCover)
            {
                TakePlayerStockedMaterials(materialCost, newForce);
                paymentSummary = "stocked material";
            }
            else
            {
                double fromCommodities = Math.Min(commodities, materialCost);
                double fromStocked = materialCost - fromCommodities;
                if (fromCommodities > 0.001 && faction?.ResourceStore?.Material != null)
                {
                    faction.ResourceStore.Material.Quantity -= fromCommodities;
                    SyncResourcesToClients(faction);
                }
                if (fromStocked > 0.001)
                {
                    TakePlayerStockedMaterials(fromStocked, newForce);
                }
                paymentSummary = $"{fromCommodities:F0} commodities + {fromStocked:F0} stocked material";
            }

            try
            {
                var adventure = InstanceSpecification.i?.Adventure;
                if (adventure != null && newForce != null)
                {
                    Force primary = adventure.PrimaryForce;
                    bool primaryAlive = primary != null && primary.C != null && !primary.C.Destroyed;
                    if (!primaryAlive)
                    {
                        ObjectId oldPrimaryId = adventure.PrimaryForceId;
                        if (oldPrimaryId != null && oldPrimaryId != newForce.Id)
                        {
                            VictoryAssessmentPatch.RetargetVictoryConditions(oldPrimaryId, newForce.Id, true);
                            VictoryAssessmentPatch.UpdateSpawnPoints(oldPrimaryId, newForce.Id);
                        }
                        adventure.PrimaryForceId = newForce.Id;
                    }
                }
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch LoadCraft] Primary force update failed: {ex.Message}");
            }

            string success = $"Loaded craft '{craftName}' for {materialCost:F0} materials (paid from {paymentSummary}).";
            AdvLogger.LogInfo($"[AdventurePatch LoadCraft] {success}");
            NetworkedInfoStore.Add(success, 5f);
        }

        /// <summary>Host: pre-defeat "Try Again" gives a free repair and restarts the same difficulty with half reward.</summary>
        public static void HostTryAgainFromPreDefeat()
        {
            if (Net.IsClient) return;
            bool wasActive = WavePreDefeatScreen.Active;
            WavePreDefeatScreen.Clear();
            AP_SyncRpc.SendPreDefeatToClients(false, 0f, false, "");
            if (!wasActive) return;
            string repairPayload = RunFreeRepairAllPayload();
            if (repairPayload != null)
            {
                AP_SyncRpc.BroadcastActivation(AP_Activation.FreeRepairAll, repairPayload);
            }
            var cfg = ProfileManager.Instance?.GetModule<AP_MConfig>();
            if (cfg != null && cfg.waveEscalationMode && !cfg.waveKillQuota)
            {
                escalationRewardMultiplier = 0.5f;
            }
            retryFromPreDefeat = true;
            AdvLogger.LogInfo($"[AdventurePatch Wavemode] Pre-defeat Try Again: free repair done, retrying difficulty {currentWaveDifficultyLevel:F0} with half reward.");
            if (_instance != null)
            {
                _instance.StartWave();
            }
        }

        /// <summary>Host: dismiss the pre-defeat screen without retrying.</summary>
        public static void HostAbandonPreDefeat()
        {
            if (Net.IsClient) return;
            WavePreDefeatScreen.Clear();
            AP_SyncRpc.SendPreDefeatToClients(false, 0f, false, "");
            escalationRewardMultiplier = 1f;
            retryFromPreDefeat = false;
            AdvLogger.LogInfo("[AdventurePatch Wavemode] Pre-defeat screen dismissed.");
        }

        /// <summary>
        /// Sends the textual progress notification to players without the mod (they have no HUD
        /// progress bar). Modded players and the host see the bar instead and never get this text.
        /// Uses the same completion percentage as the bar.
        /// </summary>
        private static void NotifyVanillaProgress()
        {
            int percent = GetWinProgressPercent();
            NetworkedInfoStore.AddToVanillaClientsOnly($"Wave {currentWave}{GetWaveTypeProgressSuffix()}: {percent}% Complete");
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
        private class KillRepairCandidate
        {
            public Block Block;
            public AllConstruct Construct;
            public float Cost;
            public int Tier;
            public int Order;
        }

        private static string DescribeConstruct(AllConstruct construct)
        {
            if (construct == null) return "null";
            try
            {
                if (construct is MainConstruct main)
                {
                    var force = main.GetForce();
                    if (force != null && !string.IsNullOrEmpty(force.Name)) return force.Name;
                    return main.GetType().Name;
                }
                return $"{construct.GetType().Name}#{construct.PersistentSubConstructIndex}";
            }
            catch
            {
                return construct.GetType().Name;
            }
        }

        /// <summary>
        /// Spends the accumulated kill-salvage budget on the highest-priority dead blocks of allied craft.
        /// Dead-block repairs use the vanilla construct RPC so non-mod clients repair the same blocks too.
        /// </summary>
        private static void ApplyKillSalvageRepair()
        {
            if (Net.IsClient || killRepairSalvage <= 0.001f) return;
            try
            {
                List<KillRepairCandidate> candidates = new List<KillRepairCandidate>();
                int order = 0;
                for (int i = 0; i < StaticConstructablesManager.Constructables.Count; i++)
                {
                    var construct = StaticConstructablesManager.Constructables[i];
                    if (construct == null || construct.GetTeam() != GAME_STATE.MyTeam) continue;
                    CollectKillRepairCandidates(construct, candidates, ref order);
                }
                if (candidates.Count == 0) return;

                candidates.Sort((a, b) =>
                {
                    int compare = a.Tier.CompareTo(b.Tier);
                    if (compare != 0) return compare;
                    compare = a.Cost.CompareTo(b.Cost);
                    if (compare != 0) return compare;
                    return a.Order.CompareTo(b.Order);
                });

                var repairedMainByVehicle = new Dictionary<MainConstruct, int>();
                var repairedSubByVehicle = new Dictionary<MainConstruct, int>();
                var spentByVehicle = new Dictionary<MainConstruct, float>();
                var skipReasons = new Dictionary<string, int>();
                int repairedCount = 0;
                float spent = 0f;
                bool progress = true;
                while (progress && killRepairSalvage > 0.001f)
                {
                    progress = false;
                    for (int i = 0; i < candidates.Count; i++)
                    {
                        KillRepairCandidate candidate = candidates[i];
                        Block block = candidate.Block;
                        if (block == null || block.IsAlive || block.IsDeleted) continue;
                        if (candidate.Cost > killRepairSalvage + 0.001f)
                        {
                            IncrementSkip(skipReasons, "cost>salvage");
                            continue;
                        }
                        string reason;
                        if (!IsKillRepairEligible(candidate.Construct, block, out reason))
                        {
                            IncrementSkip(skipReasons, string.IsNullOrEmpty(reason) ? "ineligible" : reason);
                            continue;
                        }
                        if (!RepairDeadBlockWithSync(candidate.Construct, block))
                        {
                            IncrementSkip(skipReasons, "repair failed");
                            continue;
                        }
                        killRepairSalvage -= candidate.Cost;
                        spent += candidate.Cost;
                        repairedCount++;
                        progress = true;
                        MainConstruct vehicle = candidate.Construct.Main;
                        if (vehicle != null)
                        {
                            if (candidate.Construct is MainConstruct)
                            {
                                int count;
                                repairedMainByVehicle.TryGetValue(vehicle, out count);
                                repairedMainByVehicle[vehicle] = count + 1;
                            }
                            else
                            {
                                int count;
                                repairedSubByVehicle.TryGetValue(vehicle, out count);
                                repairedSubByVehicle[vehicle] = count + 1;
                            }
                            float vehicleSpent;
                            spentByVehicle.TryGetValue(vehicle, out vehicleSpent);
                            spentByVehicle[vehicle] = vehicleSpent + candidate.Cost;
                        }
                        if (killRepairSalvage <= 0.001f) break;
                    }
                }

                foreach (var kv in repairedMainByVehicle)
                {
                    MainConstruct vehicle = kv.Key;
                    int subCount;
                    repairedSubByVehicle.TryGetValue(vehicle, out subCount);
                    float vehicleSpent;
                    spentByVehicle.TryGetValue(vehicle, out vehicleSpent);
                    AdvLogger.LogInfo($"[AdventurePatch KillRepair] Vehicle '{GetSafeEnemyName(vehicle)}': {kv.Value} repaired on main vehicle, {subCount} on subobjects ({vehicleSpent:F0} materials), salvage remaining {killRepairSalvage:F0}.");
                }
                foreach (var kv in repairedSubByVehicle)
                {
                    if (repairedMainByVehicle.ContainsKey(kv.Key)) continue;
                    float vehicleSpent;
                    spentByVehicle.TryGetValue(kv.Key, out vehicleSpent);
                    AdvLogger.LogInfo($"[AdventurePatch KillRepair] Vehicle '{GetSafeEnemyName(kv.Key)}': 0 repaired on main vehicle, {kv.Value} on subobjects ({vehicleSpent:F0} materials), salvage remaining {killRepairSalvage:F0}.");
                }
                if (repairedCount == 0)
                {
                    string skips = "";
                    foreach (var kv in skipReasons)
                    {
                        if (skips.Length > 0) skips += ", ";
                        skips += $"{kv.Key}={kv.Value}";
                    }
                    AdvLogger.LogInfo($"[AdventurePatch KillRepair] No blocks repaired: candidates={candidates.Count}, salvage={killRepairSalvage:F0}, skipped{(skips.Length > 0 ? " (" + skips + ")" : "")}.");
                }
                else if (killRepairSalvage > 0.001f && skipReasons.Count > 0)
                {
                    string skips = "";
                    foreach (var kv in skipReasons)
                    {
                        if (skips.Length > 0) skips += ", ";
                        skips += $"{kv.Key}={kv.Value}";
                    }
                    AdvLogger.LogInfo($"[AdventurePatch KillRepair] Unspent salvage {killRepairSalvage:F0}; skipped ({skips}).");
                }
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch KillRepair] Apply exception: {ex}");
            }
        }

        private static void IncrementSkip(Dictionary<string, int> skipReasons, string reason)
        {
            int count;
            skipReasons.TryGetValue(reason, out count);
            skipReasons[reason] = count + 1;
        }

        private static void CollectKillRepairCandidates(AllConstruct construct, List<KillRepairCandidate> candidates, ref int order)
        {
            if (construct == null || construct.Destroyed || construct.State == enumConstructableState.scrapping) return;
            List<Block> blocks = construct.AllBasics.AliveAndDead.Blocks;
            for (int i = 0; i < blocks.Count; i++)
            {
                Block block = blocks[i];
                if (block == null || block.IsAlive || block.IsDeleted || block.item == null) continue;
                float cost = block.item.Cost.Material;
                if (cost < 0f) cost = 0f;
                candidates.Add(new KillRepairCandidate
                {
                    Block = block,
                    Construct = construct,
                    Cost = cost,
                    Tier = GetKillRepairTier(block),
                    Order = order++
                });
            }
            List<SubConstruct> subConstructs = construct.AllBasics.SubConstructList;
            for (int i = 0; i < subConstructs.Count; i++)
            {
                CollectKillRepairCandidates(subConstructs[i], candidates, ref order);
            }
        }

        private static int GetKillRepairTier(Block block)
        {
            if (block == null || block.item == null) return 99;
            // Restore subconstruct cores first, then functional blocks, then structural armour.
            if (block.item.ItemType == enumItemType.subconstructableActiveBlock) return 0;
            if (!block.IsStructural) return 1;
            return 2;
        }

        private static bool IsKillRepairEligible(AllConstruct construct, Block block, out string reason)
        {
            reason = "";
            if (construct == null)
            {
                reason = "construct null";
                return false;
            }
            if (block == null)
            {
                reason = "block null";
                return false;
            }
            if (block.IsAlive)
            {
                reason = "block alive";
                return false;
            }
            if (block.IsDeleted)
            {
                reason = "block deleted";
                return false;
            }
            int aliveBlocks = construct.AllBasicsRestricted.GetNumberAliveBlocks();
            if (aliveBlocks == 0)
            {
                bool seed = IsKillRepairSeedBlock(construct, block);
                reason = seed ? "" : $"construct '{DescribeConstruct(construct)}' has 0 alive blocks and this is not the seed block";
                return seed;
            }
            // Keep subconstruct interiors locked until the subconstruct's active block is back.
            if (construct is SubConstruct sub && sub.ActiveBlock != null && !sub.ActiveBlock.IsAlive && block != sub.ActiveBlock)
            {
                reason = $"subconstruct '{DescribeConstruct(construct)}' active block is still dead";
                return false;
            }
            try
            {
                bool ok = BlockRepairMarkingLogic.IsRepairableBasedOnPosition(block);
                reason = ok ? "" : "BlockRepairMarkingLogic.IsRepairableBasedOnPosition=false (no alive neighbour/position not repairable)";
                return ok;
            }
            catch (Exception ex)
            {
                reason = $"IsRepairableBasedOnPosition threw {ex.GetType().Name}: {ex.Message}";
                return false;
            }
        }

        private static bool IsKillRepairSeedBlock(AllConstruct construct, Block block)
        {
            if (construct is SubConstruct sub && sub.ActiveBlock != null)
            {
                return block == sub.ActiveBlock;
            }
            Block heartStone = null;
            Block firstDead = null;
            List<Block> blocks = construct.AllBasics.AliveAndDead.Blocks;
            for (int i = 0; i < blocks.Count; i++)
            {
                Block candidate = blocks[i];
                if (candidate == null || candidate.IsAlive || candidate.IsDeleted) continue;
                if (firstDead == null) firstDead = candidate;
                if (candidate.GetType().Name == "HeartStone")
                {
                    heartStone = candidate;
                    break;
                }
            }
            return heartStone != null ? block == heartStone : block == firstDead;
        }

        private static bool RepairDeadBlockWithSync(AllConstruct construct, Block block)
        {
            if (construct == null || block == null || block.IsAlive) return false;
            block.RepairToBlock();
            if (Net.IsServer && Net.IsConnected)
            {
                // Vanilla RPC on the owning construct/subconstruct: modded and non-mod clients both repair the block.
                try
                {
                    construct.AllMultiplayer.RPCRequest_RepairBlock(block, external: true);
                }
                catch (Exception ex)
                {
                    AdvLogger.LogInfo($"[AdventurePatch KillRepair] Vanilla repair RPC failed: {ex.Message}");
                }
            }
            construct.BlockRepairedSoPerformAllActions(block);
            return true;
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
                float rewardMaterial;
                if (waveEscalationMode)
                {
                    float beatenDifficulty = currentWaveDifficultyLevel;
                    float increase = Mathf.Clamp(config.waveDifficultyIncreasePerWave, 1, 15);
                    float nextDifficulty = Mathf.Max(0.1f, beatenDifficulty + increase);
                    float rewardMultiplier = Mathf.Clamp(escalationRewardMultiplier, 0.01f, 1f);
                    rewardMaterial = (15000f + 500f * beatenDifficulty) * killfactor * difficultyFactor * rewardMultiplier;
                    escalationRewardMultiplier = 1f;
                    string halfNote = rewardMultiplier < 0.999f ? " (reward halved after pre-defeat retry)" : "";
                    AdvLogger.LogInfo($"[AdventurePatch Wavemode] Beaten escalation difficulty {beatenDifficulty:F0}! {enemiesKilled} enemies killed, killfactor {killfactor:F2}, reward {rewardMaterial:F0}{halfNote}, next actual adventure difficulty {nextDifficulty:F0} (+{increase}).");
                    NetworkedInfoStore.Add($"Difficulty {beatenDifficulty:F0} beaten! Reward: {rewardMaterial:F0} materials{halfNote}. Next difficulty: {nextDifficulty:F0}", 5f);
                }
                else
                {
                    float waveThreat = GetWaveCountThreatMultiplier();
                    rewardMaterial = (25000 * killfactor + (250 * difficultyFromCost * killfactor)) * difficultyFactor * waveThreat;
                    AdvLogger.LogInfo($"[AdventurePatch Wavemode] calculating reward for player. {enemiesKilled} enemies were killed, resulting in a killfactor of {killfactor}. used {difficultyFromCost} as difficulty and wave ramp x{waveThreat:F2}.");
                }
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
                if (waveEscalationMode)
                {
                    AdventurePatchUtils.TakeRedPortalWithIncrease(Mathf.Clamp(config.waveDifficultyIncreasePerWave, 1, 15));
                }
                else
                {
                    AdventurePatchUtils.TakeRedPortal();
                }
            }


            OnWaveComplete?.Invoke(currentWave);
            AdvLogger.LogInfo($"[AdventurePatch Wavemode] Wave {currentWave} completed!");
            if (!waveEscalationMode)
            {
                NetworkedInfoStore.Add($"Wave {currentWave} Complete! You defeated {enemiesKilled} enemies", 3f);
            }
            calculateRepaircostAndRepair();
            ScheduleNextWaveCountdown();
        }

        private static void ScheduleNextWaveCountdown()
        {
            nextWaveStartTime = -1f;
            nextWaveCountdownDuration = 0f;
            lastNextWaveNotifyRemaining = -1;
            if (Net.IsClient) return;
            var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
            if (config == null || !config.waveMode) return;
            float delay = Mathf.Max(0f, config.waveNextWaveDelay);
            if (delay < 0.5f)
            {
                WaveProgressBar.SetHostState(false, 0, currentWave, "");
                return;
            }
            nextWaveStartTime = Time.time + delay;
            nextWaveCountdownDuration = delay;
            int initialSeconds = Mathf.CeilToInt(delay);
            AdvLogger.LogInfo($"[AdventurePatch Wavemode] Next wave timer started: wave {currentWave + 1} in {delay:F0}s.");
            // Modded players (including the host) see the progress bar; vanilla clients get text notifications.
            NetworkedInfoStore.AddToVanillaClientsOnly($"Wave {currentWave + 1} starts in {initialSeconds}s");
            lastNextWaveNotifyRemaining = initialSeconds;
            UpdateNextWaveCountdown();
        }

        private static void CancelNextWaveCountdown(bool updateProgressBar = true)
        {
            bool wasActive = nextWaveStartTime >= 0f;
            nextWaveStartTime = -1f;
            nextWaveCountdownDuration = 0f;
            lastNextWaveNotifyRemaining = -1;
            if (wasActive && updateProgressBar && !Net.IsClient)
            {
                WaveProgressBar.SetHostState(false, 0, currentWave, "");
            }
        }

        private static void UpdateNextWaveCountdown()
        {
            if (nextWaveStartTime < 0f) return;
            if (Net.IsClient)
            {
                nextWaveStartTime = -1f;
                return;
            }
            if (WavePreDefeatScreen.Active)
            {
                CancelNextWaveCountdown();
                return;
            }
            float remaining = nextWaveStartTime - Time.time;
            if (remaining <= 0f)
            {
                nextWaveStartTime = -1f;
                nextWaveCountdownDuration = 0f;
                lastNextWaveNotifyRemaining = -1;
                AdvLogger.LogInfo($"[AdventurePatch Wavemode] Next wave timer elapsed; starting wave {currentWave + 1}.");
                if (_instance != null)
                {
                    _instance.StartWave();
                }
                return;
            }
            float duration = Mathf.Max(0.1f, nextWaveCountdownDuration);
            int percent = Mathf.Clamp(Mathf.FloorToInt((1f - remaining / duration) * 100f), 0, 100);
            int seconds = Mathf.CeilToInt(remaining);
            WaveProgressBar.SetHostState(true, percent, currentWave + 1, $"Wave {currentWave + 1} starts in {seconds}s");
            if (seconds != lastNextWaveNotifyRemaining && (seconds <= 5 || seconds % 10 == 0))
            {
                lastNextWaveNotifyRemaining = seconds;
                NetworkedInfoStore.AddToVanillaClientsOnly($"Wave {currentWave + 1} starts in {seconds}s");
            }
        }
        

        private void StopWave()
        {
            if (Net.IsClient) return;
            if (!isWaveActive)
            {
                if (nextWaveStartTime >= 0f)
                {
                    CancelNextWaveCountdown();
                    AdvLogger.LogInfo("[AdventurePatch Wavemode] Next wave timer cancelled by manual stop.");
                }
                return;
            }
            if (waveEscalationMode)
            {
                UpdatePlayerCraftFailureTracking();
                if (AllPlayerCraftsAreDisqualified() || AllPlayerCraftsAreCrippled())
                {
                    AdvLogger.LogInfo($"[AdventurePatch Wavemode] Stop treated as pre-defeat: {BuildDisqualificationSummary()}");
                    TriggerEscalationPreDefeat("wave stopped while player craft were low on firepower or health");
                    return;
                }
            }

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
                var payload = new AP_ActivationPayload
                {
                    Repaired = repairedIds ?? new List<uint>(),
                    Reloaded = reloadedIds ?? new List<uint>()
                };
                AP_SyncRpc.BroadcastActivation(AP_Activation.WaveRepair, JsonConvert.SerializeObject(payload, Formatting.None));
            }
        }

        /// <summary>
        /// Host: free-repair every allied construct and return the ids to send to modded clients.
        /// Returns null when the action should be skipped.
        /// </summary>
        public static string RunFreeRepairAllPayload()
        {
            if (Net.IsClient) return null;
            List<uint> repairedIds = new List<uint>();
            for (int i = 0; i < StaticConstructablesManager.Constructables.Count; i++)
            {
                MainConstruct mainConstruct = StaticConstructablesManager.Constructables[i];
                if (mainConstruct == null || mainConstruct.GetTeam() != GAME_STATE.MyTeam) continue;
                AdventurePatchUtils.RepairConstruct(mainConstruct);
                uint networkId;
                if (TryGetConstructNetworkId(mainConstruct, out networkId))
                {
                    repairedIds.Add(networkId);
                }
                else
                {
                    AdvLogger.LogInfo("[AdventurePatch Wavemode] Free-repaired a construct without a valid network identity; modded clients will not repair it.");
                }
            }
            AdvLogger.LogInfo($"[AdventurePatch Wavemode] Free repair complete on {repairedIds.Count} construct(s).");
            var payload = new AP_ActivationPayload { Repaired = repairedIds };
            return JsonConvert.SerializeObject(payload, Formatting.None);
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
            AdvLogger.LogInfo($"[AdventurePatch Wavemode] Applied repair from host to {repairedCount}/{wanted.Count} construct(s)");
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
            AdvLogger.LogInfo($"[AdventurePatch Wavemode] Applied weapon reload from host to {reloadedCount}/{wanted.Count} construct(s)");
        }

        public static bool TryGetConstructNetworkId(AllConstruct construct, out uint networkId)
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
            nextWaveStartTime = -1f;
            nextWaveCountdownDuration = 0f;
            lastNextWaveNotifyRemaining = -1;
            bossWaveThisWave = false;
            bossDesignThisWave = null;
            bossSpawnedThisWave = false;
            activeEnemies.Clear();
            enemyCraftCosts.Clear();
            enemyCraftNames.Clear();
        }

        private void CleanupRemainingEnemies()
        {
            factionToSpawn = null;
            encounteredEnemies.Clear();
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
            enemyCraftNames.Clear();
            playerCraftStates.Clear();
            proximityNoDamageTimer = 0f;
            MainConstruct discardedDamageCraft;
            while (playerDamageDealtQueue.TryDequeue(out discardedDamageCraft)) { }
            WaveProgressBar.SetHostState(false, 0, currentWave, "");
        }
    }
}