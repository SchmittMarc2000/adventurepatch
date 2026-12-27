using BrilliantSkies.Core.Types;
using BrilliantSkies.PlayerProfiles;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

namespace AdventurePatch
{
    public class AP_MConfig : ProfileModule<AP_MConfig.InternalData>
    {
        public class InternalData
        {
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
            // Toggles the Enemy Misc. Settings overrides (max volume, max count, enemy drop percentage).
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
            public int ScalingOffset {  get; set; } = -5;
            public bool waveMode { get; set; } = false;

            public bool challengeMode { get; set; } = false;
            public float waveDuration { get; set; } = 360f;
            // Seconds after a completed wave before the next wave auto-starts (0 disables).
            public float waveNextWaveDelay { get; set; } = 1200f;
            // Narrows the wave enemy cost range width by this amount (0..0.15).
            public float waveRangeWidthReduction { get; set; } = 0.04f;
            // Selected wave difficulty preset ("easy", "medium", "hard", "impossible", or "custom" after slider edits).
            public string waveDifficultyPreset { get; set; } = "medium";
            // false = Survive X seconds (hack and slay), true = kill quota mode (wave ends when all spawned enemies are destroyed)
            public bool waveKillQuota { get; set; } = false;
            // Beat each wave to raise the difficulty level by waveDifficultyIncreasePerWave.
            public bool waveEscalationMode { get; set; } = false;
            // Difficulty added after each beaten escalation wave (1-15).
            public int waveDifficultyIncreasePerWave { get; set; } = 5;
            // Base number of enemies scheduled per Kill Quota or Escalating Difficulty wave.
            public int waveEnemyQuota { get; set; } = 10;
            // TESTING: percentage reduction applied to the effective player team cost in Kill Quota mode.
            public float killQuotaCostReduction { get; set; } = 6f;
            // Percentage of a killed enemy's material cost that becomes repair salvage during waves (survive and Kill Quota).
            public float killQuotaKillRepairPercent { get; set; } = 10f;
            public int difficultyLevel { get; set; } = 5;
            public bool autoIncreaseDifficulty { get; set; } = true;
            public float autoIncreaseTime { get; set; } = 30f;
            public int autoIncreaseAmount { get; set; } = 5;

            // Child lock: when true, other players cannot change the host's mod settings.
            public bool childLock { get; set; } = true;

            // Removes the 30m avatar reach limit for chairs/teleport pads and allows teleporting to
            // craft via the control menu in adventure mode.
            public bool disableTeleportLimits { get; set; } = false;

            public int bonusStartingMaterial { get; set; } = 0;
            // Blueprint path used as the starting craft for new adventures ("" = adventure raft).
            public string waveStartingCraft { get; set; } = "";
            // Warp plane difficulty new adventures start at (vanilla is 1).
            public float adventureStartingDifficulty { get; set; } = 1f;
            public KeyCode StartWaveKey { get; set; } = KeyCode.Return;
            public KeyCode StopWaveKey { get; set; } = (KeyCode)289;

            public bool testDistribution { get; set; } = false;

            // When true, nukes/rammers/fast fliers/spacecraft are not filtered or penalized during
            // wave enemy selection; instead they spawn at twice the normal spawn distance.
            public bool spawnDangerousEnemiesFar { get; set; } = true;

            // Debug HUD panel: shows the wave spawn range calculation and last spawned enemy cost.
            public bool showDebugPanel { get; set; } = false;

            // Boss designs already used in this playthrough; persisted with the adventure save data.
            public List<string> usedBossDesigns { get; set; } = new List<string>();

            //public bool EnemyDropChanges { get; set; } = false;

        }
        public override ModuleType ModuleType => ModuleType.Options;
        protected override string FilenameAndExtension => "profile.APModConfig";
        public int AdventureBellDelay { get => Internal.AdventureBellDelay; set => Internal.AdventureBellDelay = value; }
        public bool EnemySpawnDistancePatch { get => Internal.EnemySpawnDistancePatch; set => Internal.EnemySpawnDistancePatch = value; }
        public float SpawnBonusDistance { get => Internal.SpawnBonusDistance; set => Internal.SpawnBonusDistance = value; }
        public float MinimumSpawnrange { get => Internal.MinimumSpawnrange; set => Internal.MinimumSpawnrange = value; }
        public bool ResourceZoneDiffScaling { get => Internal.ResourceZoneDiffScaling; set => Internal.ResourceZoneDiffScaling = value; }
        public int ResourceZoneClampedDrainTime { get => Internal.ResourceZoneClampedDrainTime; set => Internal.ResourceZoneClampedDrainTime = value; }
        public int ResourceZoneBaseMaterial { get => Internal.ResourceZoneBaseMaterial; set => Internal.ResourceZoneBaseMaterial = value; }
        public float BonusMaterialPerDifficultyLevel { get => Internal.BonusMaterialPerDifficultyLevel; set => Internal.BonusMaterialPerDifficultyLevel = value; }
        public bool SpawnFortress { get => Internal.SpawnFortress; set => Internal.SpawnFortress = value; }
        public bool IgnoreAltitude { get => Internal.IgnoreAltitude; set => Internal.IgnoreAltitude = value; }
        public bool BlockRandomSpawns { get => Internal.BlockRandomSpawns; set => Internal.BlockRandomSpawns = value; }
        public int SpawnDifficulty { get => Internal.SpawnDifficulty; set => Internal.SpawnDifficulty = value; }
        public bool OverrideSpawnDifficulty { get => Internal.OverrideSpawnDifficulty; set => Internal.OverrideSpawnDifficulty = value; }
        public bool AllowSandboxing { get => Internal.AllowSandboxing; set => Internal.AllowSandboxing = value; }
        public bool ForceEnemySpawns { get => Internal.ForceEnemySpawns; set => Internal.ForceEnemySpawns = value; }
        public uint EnemySpawnDelay { get => Internal.EnemySpawnDelay; set => Internal.EnemySpawnDelay = value; }
        public uint MaxEnemyVolume { get => Internal.MaxEnemyVolume; set => Internal.MaxEnemyVolume = value; }
        public uint MaxEnemyCount { get => Internal.MaxEnemyCount; set => Internal.MaxEnemyCount = value; }
        public bool EnableCustomEncounters { get => Internal.EnableCustomEncounters; set => Internal.EnableCustomEncounters = value; }
        public uint CustomEncounterSpawnChance { get => Internal.CustomEncounterSpawnChance; set => Internal.CustomEncounterSpawnChance = value; }
        public bool IgnoreHeartstone { get => Internal.IgnoreHeartstone; set => Internal.IgnoreHeartstone = value; }
        public bool enemyMiscSettingsEnabled { get => Internal.enemyMiscSettingsEnabled; set => Internal.enemyMiscSettingsEnabled = value; }
        public bool AllowFreeze { get => Internal.AllowFreeze; set => Internal.AllowFreeze = value; }
        public bool PreventDamage { get => Internal.PreventDamage; set => Internal.PreventDamage = value; }
        public bool AllowEnemySpawnUI { get => Internal.AllowEnemySpawnUI; set => Internal.AllowEnemySpawnUI = value; }
        public float EnemyDropPercentage { get => Internal.EnemyDropPercentage; set => Internal.EnemyDropPercentage = value; }
        public float GracePeriod { get => Internal.GracePeriod; set => Internal.GracePeriod = value; }
        public float SpawnDelay { get => Internal.SpawnDelay; set => Internal.SpawnDelay = value; }
        //public bool EnemyDropChanges { get => Internal.EnemyDropChanges; set => Internal.EnemyDropChanges = value; }

        public bool AdjustWincon { get => Internal.AdjustWincon; set => Internal.AdjustWincon = value; }
        public bool MaterialScaling { get => Internal.MaterialScaling; set => Internal.MaterialScaling = value; }
        public int ScalingOffset { get => Internal.ScalingOffset; set => Internal.ScalingOffset = value; }
        public float SpawnTimeout { get => Internal.SpawnTimeout; set => Internal.SpawnTimeout = value; }

        public bool waveMode { get => Internal.waveMode; set => Internal.waveMode = value; }
        public bool challengeMode { get => Internal.challengeMode; set => Internal.challengeMode = value; }
        public float waveDuration { get => Internal.waveDuration; set => Internal.waveDuration = value; }
        public float waveNextWaveDelay { get => Internal.waveNextWaveDelay; set => Internal.waveNextWaveDelay = value; }
        public float waveRangeWidthReduction { get => Internal.waveRangeWidthReduction; set => Internal.waveRangeWidthReduction = value; }
        public string waveDifficultyPreset { get => Internal.waveDifficultyPreset; set => Internal.waveDifficultyPreset = value; }
        public bool waveKillQuota { get => Internal.waveKillQuota; set => Internal.waveKillQuota = value; }
        public bool waveEscalationMode { get => Internal.waveEscalationMode; set => Internal.waveEscalationMode = value; }
        public int waveDifficultyIncreasePerWave { get => Internal.waveDifficultyIncreasePerWave; set => Internal.waveDifficultyIncreasePerWave = value; }
        public int waveEnemyQuota { get => Internal.waveEnemyQuota; set => Internal.waveEnemyQuota = value; }
        public float killQuotaCostReduction { get => Internal.killQuotaCostReduction; set => Internal.killQuotaCostReduction = value; }
        public float killQuotaKillRepairPercent { get => Internal.killQuotaKillRepairPercent; set => Internal.killQuotaKillRepairPercent = value; }
        public int difficultyLevel { get => Internal.difficultyLevel; set => Internal.difficultyLevel = value; }

        public int bonusStartingMaterial { get => Internal.bonusStartingMaterial; set => Internal.bonusStartingMaterial = value; }
        public string waveStartingCraft { get => Internal.waveStartingCraft; set => Internal.waveStartingCraft = value; }
        public float adventureStartingDifficulty { get => Internal.adventureStartingDifficulty; set => Internal.adventureStartingDifficulty = value; }
        public bool autoIncreaseDifficulty { get => Internal.autoIncreaseDifficulty; set => Internal.autoIncreaseDifficulty = value; }

        public float autoIncreaseTime { get => Internal.autoIncreaseTime; set => Internal.autoIncreaseTime = value; }
        public int autoIncreaseAmount { get => Internal.autoIncreaseAmount; set => Internal.autoIncreaseAmount = value; }
        public bool childLock { get => Internal.childLock; set => Internal.childLock = value; }
        public bool disableTeleportLimits { get => Internal.disableTeleportLimits; set => Internal.disableTeleportLimits = value; }
        public KeyCode StartWaveKey { get => Internal.StartWaveKey; set => Internal.StartWaveKey = value; }
        public KeyCode StopWaveKey { get => Internal.StopWaveKey; set => Internal.StopWaveKey = value; }

        public bool testDistribution { get => Internal.testDistribution; set => Internal.testDistribution = value; }
        public bool spawnDangerousEnemiesFar { get => Internal.spawnDangerousEnemiesFar; set => Internal.spawnDangerousEnemiesFar = value; }
        public bool showDebugPanel { get => Internal.showDebugPanel; set => Internal.showDebugPanel = value; }
        public List<string> usedBossDesigns { get => Internal.usedBossDesigns; set => Internal.usedBossDesigns = value ?? new List<string>(); }


    }
}
