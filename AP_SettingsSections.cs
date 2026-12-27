using Assets.Scripts.Gui;
using Assets.Scripts.Persistence;
using BrilliantSkies.Core;
using BrilliantSkies.Core.Logger;
using BrilliantSkies.Core.Networking;
using BrilliantSkies.Ftd.Constructs;
using BrilliantSkies.Ftd.Planets.Factions;
using BrilliantSkies.Ftd.Planets.Instances;
using BrilliantSkies.PlayerProfiles;
using BrilliantSkies.Ui.Consoles;
using BrilliantSkies.Ui.Consoles.Getters;
using BrilliantSkies.Ui.Consoles.Interpretters;
using BrilliantSkies.Ui.Consoles.Interpretters.Subjective;
using BrilliantSkies.Ui.Consoles.Interpretters.Subjective.Buttons;
using BrilliantSkies.Ui.Consoles.Interpretters.Subjective.Choices;
using BrilliantSkies.Ui.Consoles.Interpretters.Subjective.Numbers;
using BrilliantSkies.Ui.Consoles.Segments;
using BrilliantSkies.Ui.Consoles.Styles;
using BrilliantSkies.Ui.Special.PopUps;
using BrilliantSkies.Ui.Tips;
using System;

namespace AdventurePatch
{
    /// <summary>
    /// Shared settings sections used by both the in-game AdventurePatch options screen and the New Adventure panel.
    /// </summary>
    public static class AP_SettingsSections
    {
        private static ScreenSegmentTable CreateSection(ConsoleUiScreen screen, string name, int columns, int rows, float spaceBelow = 40f)
        {
            ScreenSegmentTable table = screen.CreateTableSegment(columns, rows);
            table.SqueezeTable = false;
            table.NameWhereApplicable = name;
            table.SpaceBelow = spaceBelow;
            table.BackgroundStyleWhereApplicable = ConsoleStyles.Instance.Styles.Segments.OptionalSegmentDarkBackgroundWithHeader.Style;
            return table;
        }

        public static ScreenSegmentTable BuildModeSelection(ConsoleUiScreen screen, AP_MConfig config, bool includeSandbox, string title = "Mode Selection")
        {
            ScreenSegmentTable mainSelection = CreateSection(screen, title, includeSandbox ? 4 : 3, 2);

            mainSelection.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "QOL Only",
                "Only enables quality of life patches.",
                (AP_MConfig I, bool b) =>
                {
                    if (b)
                    {
                        I.challengeMode = false;
                        I.waveMode = false;
                        I.BlockRandomSpawns = false;
                    }
                },
                (AP_MConfig I) => !I.challengeMode && !I.waveMode));

            mainSelection.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Challenge Runs",
                "When the base gamemode isn't enough for you.",
                (AP_MConfig I, bool b) =>
                {
                    if (b)
                    {
                        I.waveMode = false;
                        I.challengeMode = true;
                        I.BlockRandomSpawns = false;
                    }
                    else
                    {
                        I.challengeMode = false;
                    }
                },
                (AP_MConfig I) => I.challengeMode));

            mainSelection.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Wave Defense Mode",
                "Enables the Wave Defense gamemode.",
                (AP_MConfig I, bool b) =>
                {
                    if (b)
                    {
                        I.challengeMode = false;
                        I.waveMode = true;
                        // Custom enemy spawn distance does not apply in wave defense mode.
                        I.EnemySpawnDistancePatch = false;
                    }
                    else
                    {
                        I.waveMode = false;
                    }
                },
                (AP_MConfig I) => I.waveMode));

            if (includeSandbox)
            {
                var sandboxbutton = mainSelection.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                    "Allow Cheating/Debugging",
                    "Not intended to be balanced.",
                    (AP_MConfig I, bool b) => I.AllowSandboxing = b,
                    (AP_MConfig I) => I.AllowSandboxing));
                sandboxbutton.SetConditionalDisplayFunction(() => !Net.IsClient);
            }

            return mainSelection;
        }

        public static ScreenSegmentTable BuildQolSettings(ConsoleUiScreen screen, AP_MConfig config, string title = "QOL Settings")
        {
            ScreenSegmentTable QOLSettings = CreateSection(screen, title, 4, 4);

            QOLSettings.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Allow fortress spawning",
                "Allows fortresses to spawn.",
                (AP_MConfig I, bool b) => I.SpawnFortress = b,
                (AP_MConfig I) => I.SpawnFortress));

            QOLSettings.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Ignore Heartstones",
                "Allows shooting and surviving without a Heartstone.",
                (AP_MConfig I, bool b) => I.IgnoreHeartstone = b,
                (AP_MConfig I) => I.IgnoreHeartstone));

            QOLSettings.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Allow Freezing in all modes",
                "Allows caps lock freeze outside of designer mode.",
                (AP_MConfig I, bool b) => I.AllowFreeze = b,
                (AP_MConfig I) => I.AllowFreeze));

            QOLSettings.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Allow god mode for Rambot",
                "The player will no longer take damage.",
                (AP_MConfig I, bool b) => I.PreventDamage = b,
                (AP_MConfig I) => I.PreventDamage));

            QOLSettings.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Disable teleport restrictions",
                "Removes the 30m reach limit for chairs and teleport pads, and lets you warp to your craft from the control menu in adventure mode.",
                (AP_MConfig I, bool b) => I.disableTeleportLimits = b,
                (AP_MConfig I) => I.disableTeleportLimits));

            QOLSettings.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Adjust Losecondition",
                "On: the most expensive surviving allied vehicle becomes the new main vehicle when yours is destroyed; you only lose when all allied vehicles are gone. Off: vanilla lose condition.",
                (AP_MConfig I, bool b) => I.AdjustWincon = b,
                (AP_MConfig I) => I.AdjustWincon));

            QOLSettings.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Ignore bell altitude checks",
                "Allows ringing the Bell at any altitude.",
                (AP_MConfig I, bool b) => I.IgnoreAltitude = b,
                (AP_MConfig I) => I.IgnoreAltitude));

            QOLSettings.AddInterpretter(SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(config, 1, 300, 1f, 60f,
                M.m((AP_MConfig I) => I.AdventureBellDelay),
                "Bell cooldown (seconds)",
                (AP_MConfig I, float f) => I.AdventureBellDelay = (int)f,
                new ToolTip("Cooldown of the Adventurebell in seconds.")));

     
            QOLSettings.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Enable enemy misc. settings",
                "Enables the max enemy volume, max enemy count and enemy resource drop overrides.",
                (AP_MConfig I, bool b) =>
                {
                    I.enemyMiscSettingsEnabled = b;
                    EnemyDropManager.ApplyEnemyDropSettings();
                },
                (AP_MConfig I) => I.enemyMiscSettingsEnabled));

            var RZChangeToggle = QOLSettings.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Resource zone modifications",
                "Scales resource zone materials with warp difficulty and lets you change the base values.",
                (AP_MConfig I, bool b) => I.ResourceZoneDiffScaling = b,
                (AP_MConfig I) => I.ResourceZoneDiffScaling));
                    RZChangeToggle.SetConditionalDisplayFunction(() => !Net.IsClient && !config.waveMode);

            QOLSettings.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Custom starting craft",
                "Turn on to pick a blueprint as the starting craft for new adventures. Turn off to use the default adventure raft.",
                (AP_MConfig I, bool b) =>
                {
                    if (b)
                    {
                        OpenStartingCraftPicker(I);
                    }
                    else
                    {
                        ClearStartingCraft(I);
                    }
                },
                (AP_MConfig I) => !string.IsNullOrEmpty(I.waveStartingCraft)));

            QOLSettings.AddInterpretter(new SubjectiveDisplay<AP_MConfig>(
                config,
                M.m((AP_MConfig I) => Net.IsClient
                    ? (I.childLock
                        ? "The host has locked settings changes. Your changes are reverted."
                        : "Your settings changes are applied to the whole game.")
                    : "")));

            return QOLSettings;
        }

        public static ScreenSegmentTable BuildResourceZoneSettings(ConsoleUiScreen screen, AP_MConfig config)
        {
            ScreenSegmentTable resourceZoneSettings = CreateSection(screen, "Resource Zone Settings", 3, 4);
            resourceZoneSettings.SetConditionalDisplay(() => !Net.IsClient && !config.waveMode && config.ResourceZoneDiffScaling);

            var resSlider0 = resourceZoneSettings.AddInterpretter(SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(config, 0, 100000, 5000, 40000,
                M.m((AP_MConfig I) => I.ResourceZoneBaseMaterial),
                "Resource Zone base material amount",
                (AP_MConfig I, float f) => I.ResourceZoneBaseMaterial = (int)f,
                new ToolTip("Base materials in a resource zone. 0 stops them from spawning.")));
            resSlider0.SetConditionalDisplayFunction(() => config.ResourceZoneDiffScaling);

            var resSlider1 = resourceZoneSettings.AddInterpretter(SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(config, 1, 1800, 30f, 900f,
                M.m((AP_MConfig I) => I.ResourceZoneClampedDrainTime),
                "Resource Zone drain time clamp (seconds)",
                (AP_MConfig I, float f) => I.ResourceZoneClampedDrainTime = (int)f,
                new ToolTip("Spawned resource zones generate faster and take at least this long to drain.")));
            resSlider1.SetConditionalDisplayFunction(() => config.ResourceZoneDiffScaling);

            var resSlider2 = resourceZoneSettings.AddInterpretter(SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(config, 0, 2000, 50f, 500f,
                M.m((AP_MConfig I) => I.BonusMaterialPerDifficultyLevel),
                "Resource zone bonus materials per difficulty level",
                (AP_MConfig I, float f) => I.BonusMaterialPerDifficultyLevel = f,
                new ToolTip("Extra reserve material in resource zones for each difficulty level.")));
            resSlider2.SetConditionalDisplayFunction(() => config.ResourceZoneDiffScaling);

            return resourceZoneSettings;
        }

        public static void BuildChallengeSettings(ConsoleUiScreen screen, AP_MConfig config)
        {
            ScreenSegmentTable challengeSelection = CreateSection(screen, "Challenge Mode Selection", 3, 2);
            challengeSelection.SetConditionalDisplay(() => !config.waveMode && config.challengeMode);

            challengeSelection.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Scale difficulty dynamically",
                "Scales difficulty based on allied craft material cost.",
                (AP_MConfig I, bool b) =>
                {
                    if (b)
                    {
                        I.ForceEnemySpawns = false;
                        I.autoIncreaseDifficulty = false;
                        I.MaterialScaling = true;
                    }
                    else if (I.MaterialScaling)
                    {
                        I.MaterialScaling = false;
                    }
                },
                (AP_MConfig I) => I.MaterialScaling));

            challengeSelection.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Force enemy spawns",
                "Forces enemy spawns even when the bell isn't rung.",
                (AP_MConfig I, bool b) =>
                {
                    if (b)
                    {
                        I.MaterialScaling = false;
                        I.autoIncreaseDifficulty = false;
                        I.ForceEnemySpawns = true;
                    }
                    else if (I.ForceEnemySpawns)
                    {
                        I.ForceEnemySpawns = false;
                    }
                },
                (AP_MConfig I) => I.ForceEnemySpawns));

            challengeSelection.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                $"Increase difficulty by {config.autoIncreaseAmount} based on a timer",
                "The difficulty will increase on a timer.",
                (AP_MConfig I, bool b) =>
                {
                    if (b)
                    {
                        I.MaterialScaling = false;
                        I.ForceEnemySpawns = false;
                        I.autoIncreaseDifficulty = true;
                    }
                    else if (I.autoIncreaseDifficulty)
                    {
                        I.autoIncreaseDifficulty = false;
                    }
                },
                (AP_MConfig I) => I.autoIncreaseDifficulty));

            ScreenSegmentTable diffSection = CreateSection(screen, "Challenge Mode Settings", 3, 15);
            diffSection.SetConditionalDisplay(() => !config.waveMode && config.challengeMode && (config.MaterialScaling || config.ForceEnemySpawns || config.autoIncreaseDifficulty));

            var offsetSlider = diffSection.AddInterpretter(SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(config, -20, 20, 5, -5,
                M.m((AP_MConfig I) => I.ScalingOffset),
                "Difficulty offset",
                (AP_MConfig I, float f) => I.ScalingOffset = (int)f,
                new ToolTip("Offset applied to the material-based difficulty. Around -5 gives an even fight.")));
            offsetSlider.SetConditionalDisplayFunction(() => config.MaterialScaling);

            var forceSpawnDelaySlider = diffSection.AddInterpretter(SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(config, 5, 600, 5, 60,
                M.m((AP_MConfig I) => I.EnemySpawnDelay),
                "Time between forced enemy spawns",
                (AP_MConfig I, float f) => I.EnemySpawnDelay = (uint)f,
                new ToolTip("Time between spawns in seconds.")));
            forceSpawnDelaySlider.SetConditionalDisplayFunction(() => config.ForceEnemySpawns && !config.waveMode);

            var gracePeriodSlider = diffSection.AddInterpretter(SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(config, 60, 1800, 30, 900,
                M.m((AP_MConfig I) => I.GracePeriod),
                "Grace period (s)",
                (AP_MConfig I, float f) =>
                {
                    I.GracePeriod = f;
                    AdventureModeProgression_RunAdventureMode_Patch.updateSettings();
                },
                new ToolTip("First forced spawn or timer-based difficulty increase waits at least this long.")));
            gracePeriodSlider.SetConditionalDisplayFunction(() => (config.ForceEnemySpawns || config.autoIncreaseDifficulty) && !config.waveMode);

            var autoIncTimer = diffSection.AddInterpretter(SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(config, 180, 1800, 15, 900,
                M.m((AP_MConfig I) => I.autoIncreaseTime),
                "Time between difficulty increases",
                (AP_MConfig I, float f) => I.autoIncreaseTime = (int)f,
                new ToolTip($"The difficulty will increase by {config.autoIncreaseAmount} on this timer.")));
            autoIncTimer.SetConditionalDisplayFunction(() => config.autoIncreaseDifficulty && !config.waveMode);

            var autoIncAmount = diffSection.AddInterpretter(SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(config, 1, 20, 1, 5,
                M.m((AP_MConfig I) => I.autoIncreaseAmount),
                "Difficulty increase amount",
                (AP_MConfig I, float f) => I.autoIncreaseAmount = (int)f,
                new ToolTip("The difficulty will increase by this amount on the timer. Vanilla default is 5.")));
            autoIncAmount.SetConditionalDisplayFunction(() => config.autoIncreaseDifficulty && !config.waveMode);

            }

        private static void OpenStartingCraftPicker(AP_MConfig config)
        {
            try
            {
                BlueprintFolder root = GameFolders.GetCombinedBlueprintFolder(saving: false);
                GuiPopUp.Instance.Add(new PopupTreeView(
                    "Select starting craft blueprint",
                    FtdGuiUtils.GetFileBrowserFor(root),
                    (string selectedPath, bool accepted) =>
                    {
                        if (accepted && !string.IsNullOrEmpty(selectedPath))
                        {
                            config.waveStartingCraft = selectedPath;
                            ApplyRecommendedStartingDifficulty(config, selectedPath);
                            AP_Ui.Instance?.TriggerScreenRebuild();
                        }
                    }));
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to open starting craft picker: {ex.Message}");
            }
        }

        private static void ApplyRecommendedStartingDifficulty(AP_MConfig config, string selectedPath)
        {
            try
            {
                double materialCost;
                if (!NewAdventureStartingCraftPatch.TryGetBlueprintMaterialCost(selectedPath, out materialCost)) return;
                float recommended = NewAdventureStartingCraftPatch.CalculateRecommendedStartingDifficulty(materialCost);
                config.adventureStartingDifficulty = recommended;
                AdvLogger.LogInfo($"[AdventurePatch] Pre-selected recommended starting difficulty {recommended:F0} for starting craft '{selectedPath}'.");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to pre-select recommended starting difficulty: {ex.Message}");
            }
        }

        /// <summary>Blueprint picker for spawning a new allied craft paid for with faction materials.</summary>
        public static void OpenLoadCraftPicker()
        {
            LoadCraftMenu.Open();
        }

        private static void ClearStartingCraft(AP_MConfig config)
        {
            config.waveStartingCraft = "";
            config.adventureStartingDifficulty = 1f;
        }

        /// <summary>
        /// Shared adventure-level overrides available as a normal feature in every mode.
        /// </summary>
        public static void BuildAdventureOverrides(ConsoleUiScreen screen, AP_MConfig config)
        {
            ScreenSegmentTable overridesSection = CreateSection(screen, "Adventure Overrides", 3, 3);

            overridesSection.AddInterpretter(new SubjectiveButton<AP_MConfig>(
                config,
                M.m((AP_MConfig I) => $"Starting craft: {(string.IsNullOrEmpty(I.waveStartingCraft) ? "adventure raft (default)" : I.waveStartingCraft)}"),
                M.m((AP_MConfig I) => new ToolTip("Open the blueprint folder picker to choose the starting craft for new adventures.")),
                null,
                (AP_MConfig I) => OpenStartingCraftPicker(I)));
            overridesSection.AddInterpretter(SubjectiveButton<AP_MConfig>.Quick(config,
                "Reset starting craft",
                new ToolTip("Use the default adventure raft for new adventures and reset starting difficulty to 1."),
                (AP_MConfig I) => ClearStartingCraft(I)));

            overridesSection.AddInterpretter(SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(config, 1f, 100f, 5f, 1f,
                M.m((AP_MConfig I) => I.adventureStartingDifficulty),
                "Starting difficulty",
                (AP_MConfig I, float f) => I.adventureStartingDifficulty = f,
                new ToolTip("Starting adventure difficulty for new adventures and Wave Defense auto-increase (which then uses the actual adventure difficulty and red portals). Vanilla is 1. Picking a starting craft pre-selects a recommended difficulty based on its material cost; clearing it resets this to 1.")));
        }

        private static void ApplyWavePreset(AP_MConfig config, string presetKey, int danger, float rangeWidthReduction, float killRepairPercent, float quotaCostReduction, int enemyQuota)
        {
            config.waveDifficultyPreset = presetKey;
            config.difficultyLevel = danger;
            config.waveRangeWidthReduction = rangeWidthReduction;
            config.killQuotaKillRepairPercent = killRepairPercent;
            config.killQuotaCostReduction = quotaCostReduction;
            config.waveEnemyQuota = enemyQuota;
        }

        private static bool IsWavePreset(AP_MConfig config, string presetKey)
        {
            string current = string.IsNullOrEmpty(config.waveDifficultyPreset) ? "medium" : config.waveDifficultyPreset;
            return string.Equals(current, presetKey, StringComparison.OrdinalIgnoreCase);
        }

        private static void ClearWavePresetOnSliderChange(AP_MConfig config)
        {
            config.waveDifficultyPreset = "custom";
        }

        public static void BuildWaveSettings(ConsoleUiScreen screen, AP_MConfig config, Action<ScreenSegmentTable> addQuickActions = null)
        {
            // General wave defense behaviour and preparation settings.
            ScreenSegmentTable waveModeSettings = CreateSection(screen, "Wave Defense General", 3, 15);
            waveModeSettings.SetConditionalDisplay(() => config.waveMode);

            waveModeSettings.AddInterpretter(new SubjectiveDisplay<AP_MConfig>(
                config,
                M.m((AP_MConfig I) => I.waveEscalationMode
                    ? "Wave behavior: Gradually increasing difficulty"
                    : (I.waveKillQuota
                        ? "Wave behavior: Kill Quota (wave size schedule)"
                        : "Wave behavior: Survive X Seconds (hack and slay)"))));

            waveModeSettings.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Kill Quota mode",
                "Off: survive the wave duration. On: destroy 50% (Danger Level 1) to 90% (Danger Level 10) of the wave's total enemy material value. " +
                "Enemy count is set by the Wave size slider (boss waves are a single boss instead).",
                (AP_MConfig I, bool b) =>
                {
                    if (b)
                    {
                        I.waveKillQuota = true;
                        I.waveEscalationMode = false;
                    }
                    else
                    {
                        I.waveKillQuota = false;
                    }
                },
                (AP_MConfig I) => I.waveKillQuota));

            waveModeSettings.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Gradually increasing difficulty",
                "Beat each wave by destroying all scheduled enemies. The difficulty level rises by the configured amount after each beaten wave. " +
                "Enemy selection uses adventure difficulty levels instead of costs; boss/normal wave types and tower-defense phases do not apply.",
                (AP_MConfig I, bool b) =>
                {
                    if (b)
                    {
                        I.waveEscalationMode = true;
                        I.waveKillQuota = false;
                    }
                    else
                    {
                        I.waveEscalationMode = false;
                    }
                },
                (AP_MConfig I) => I.waveEscalationMode));

            var waveDurationSlider = waveModeSettings.AddInterpretter(SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(config, 120, 1200, 15, 240,
                M.m((AP_MConfig I) => I.waveDuration),
                "Wave duration",
                (AP_MConfig I, float f) => I.waveDuration = f,
                new ToolTip("Wave length in seconds in Survive mode.")));
            waveDurationSlider.SetConditionalDisplayFunction(() => !config.waveKillQuota && !config.waveEscalationMode);

            waveModeSettings.AddInterpretter(SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(config, 0, 3600, 15, 1200,
                M.m((AP_MConfig I) => I.waveNextWaveDelay),
                "Next wave timer (s)",
                (AP_MConfig I, float f) => I.waveNextWaveDelay = f,
                new ToolTip("Seconds after a completed wave before the next wave starts automatically (0-3600s, default 1200s). 0 disables auto-start.")));

            waveModeSettings.AddInterpretter(SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(config, 0, 100000, 5000, 0,
                M.m((AP_MConfig I) => I.bonusStartingMaterial),
                "Bonus starting Material",
                (AP_MConfig I, float f) => I.bonusStartingMaterial = (int)f,
                new ToolTip("Start with extra material in Wavemode. Difficulty is unaffected.")));

            waveModeSettings.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Spawn dangerous enemies twice as far away",
                "On: nukes, rammers, fast fliers and spacecraft are selected normally, but spawn twice as far away. " +
                "Off: old filtering and chance penalties apply.",
                (AP_MConfig I, bool b) => I.spawnDangerousEnemiesFar = b,
                (AP_MConfig I) => I.spawnDangerousEnemiesFar));

            waveModeSettings.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "DEBUG: Test spawning distribution",
                "Logs a simulated spawn distribution when generating a wave plan.",
                (AP_MConfig I, bool b) => I.testDistribution = b,
                (AP_MConfig I) => I.testDistribution));

            addQuickActions?.Invoke(waveModeSettings);

            // Difficulty preset (default: Medium = 5 / 0 / 20% / 10%).
            ScreenSegmentTable difficultySection = CreateSection(screen, "Wave Defense Difficulty", 4, 4);
            difficultySection.SetConditionalDisplay(() => config.waveMode);

            var easyPreset = difficultySection.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Easy",
                "For first timers of this mode.",
                (AP_MConfig I, bool b) => { if (b) ApplyWavePreset(I, "easy", 2, 0.04f, 12f, 8f, 8); },
                (AP_MConfig I) => IsWavePreset(I, "easy")));
            easyPreset.SetConditionalDisplayFunction(() => !config.waveEscalationMode);

            var mediumPreset = difficultySection.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Medium",
                "Should challenge the average player.",
                (AP_MConfig I, bool b) => { if (b) ApplyWavePreset(I, "medium", 5, 0.04f, 10f, 6f, 10); },
                (AP_MConfig I) => IsWavePreset(I, "medium")));
            mediumPreset.SetConditionalDisplayFunction(() => !config.waveEscalationMode);

            var hardPreset = difficultySection.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Hard",
                "Quite the challenge.",
                (AP_MConfig I, bool b) => { if (b) ApplyWavePreset(I, "hard", 8, 0.03f, 8f, 4f, 12); },
                (AP_MConfig I) => IsWavePreset(I, "hard")));
            hardPreset.SetConditionalDisplayFunction(() => !config.waveEscalationMode);

            var impossiblePreset = difficultySection.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Impossible",
                "I Wish you good luck. You will need it.",
                (AP_MConfig I, bool b) => { if (b) ApplyWavePreset(I, "impossible", 10, 0.02f, 6f, 0f, 14); },
                (AP_MConfig I) => IsWavePreset(I, "impossible")));
            impossiblePreset.SetConditionalDisplayFunction(() => !config.waveEscalationMode);

            var dangerLevelSlider = difficultySection.AddInterpretter(SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(config, 1, 10, 1, 5,
                M.m((AP_MConfig I) => I.difficultyLevel),
                "Danger level",
                (AP_MConfig I, float f) =>
                {
                    int newLevel = (int)f;
                    if (I.difficultyLevel != newLevel)
                    {
                        I.difficultyLevel = newLevel;
                        ClearWavePresetOnSliderChange(I);
                    }
                },
                new ToolTip("1-4 easier, 5 balanced, 6-10 harder.")));
            dangerLevelSlider.SetConditionalDisplayFunction(() => !config.waveEscalationMode);

            var rangeWidthSlider = difficultySection.AddInterpretter(SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(config, 0f, 0.15f, 0.01f, 0f,
                M.m((AP_MConfig I) => I.waveRangeWidthReduction),
                "Range width reduction",
                (AP_MConfig I, float f) =>
                {
                    if (Math.Abs(I.waveRangeWidthReduction - f) > 0.0001f)
                    {
                        I.waveRangeWidthReduction = f;
                        ClearWavePresetOnSliderChange(I);
                    }
                },
                new ToolTip("Narrows the wave enemy cost range by this amount.")));
            rangeWidthSlider.SetConditionalDisplayFunction(() => !config.waveEscalationMode);

            difficultySection.AddInterpretter(
                SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(config, 0, 100, 5f, 20f,
                    M.m((AP_MConfig I) => I.killQuotaKillRepairPercent),
                    "Kill repair recovery (%)",
                    (AP_MConfig I, float f) =>
                    {
                        if (Math.Abs(I.killQuotaKillRepairPercent - f) > 0.0001f)
                        {
                            I.killQuotaKillRepairPercent = f;
                            ClearWavePresetOnSliderChange(I);
                        }
                    },
                    new ToolTip("Part of a killed enemy's cost repairs allied craft during waves. 0 disables.")));

            var waveSizeSlider = difficultySection.AddInterpretter(
                SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(config, 1, 50, 1f, 10f,
                    M.m((AP_MConfig I) => I.waveEnemyQuota),
                    "Wave size",
                    (AP_MConfig I, float f) =>
                    {
                        int newSize = (int)f;
                        if (I.waveEnemyQuota != newSize)
                        {
                            I.waveEnemyQuota = newSize;
                            ClearWavePresetOnSliderChange(I);
                        }
                    },
                    new ToolTip("Base number of enemies scheduled per Kill Quota or Escalating Difficulty wave.")));
            waveSizeSlider.SetConditionalDisplayFunction(() => config.waveKillQuota || config.waveEscalationMode);

            var escalationIncreaseSlider = difficultySection.AddInterpretter(
                SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(config, 1, 15, 1f, 5f,
                    M.m((AP_MConfig I) => I.waveDifficultyIncreasePerWave),
                    "Difficulty increase per wave",
                    (AP_MConfig I, float f) => I.waveDifficultyIncreasePerWave = (int)f,
                    new ToolTip("Added to the actual adventure difficulty after each beaten wave (via red portal, synced to clients). Above 100, infinite scaling adds extra enemies, raises the living-enemy cost cap and speeds up spawns.")));
            escalationIncreaseSlider.SetConditionalDisplayFunction(() => config.waveEscalationMode);

            var quotaCostSlider = difficultySection.AddInterpretter(
                SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(config, 0, 30, 1f, 10f,
                    M.m((AP_MConfig I) => I.killQuotaCostReduction),
                    "Kill Quota cost reduction (%)",
                    (AP_MConfig I, float f) =>
                    {
                        if (Math.Abs(I.killQuotaCostReduction - f) > 0.0001f)
                        {
                            I.killQuotaCostReduction = f;
                            ClearWavePresetOnSliderChange(I);
                        }
                    },
                    new ToolTip("Reduces the effective cost of player vehicles in Kill Quota waves.")));
            quotaCostSlider.SetConditionalDisplayFunction(() => config.waveKillQuota);
        }

        public static void BuildEnemySettings(ConsoleUiScreen screen, AP_MConfig config)
        {
            BuildEnemyMiscSettings(screen, config);
            BuildEnemySpawningDistanceSettings(screen, config);
        }

        public static void BuildEnemyMiscSettings(ConsoleUiScreen screen, AP_MConfig config)
        {
            ScreenSegmentTable enemySection = CreateSection(screen, "Enemy Misc. Settings", 3, 4);
            enemySection.SetConditionalDisplay(() => config.enemyMiscSettingsEnabled);

            var maxVolumeSlider = enemySection.AddInterpretter(SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(config, 10000, 250000, 5000, 30000,
                M.m((AP_MConfig I) => I.MaxEnemyVolume),
                "Maximum enemy volume",
                (AP_MConfig I, float f) => I.MaxEnemyVolume = (uint)f,
                new ToolTip("No new enemies spawn if combined enemy volume exceeds this.")));
            maxVolumeSlider.SetConditionalDisplayFunction(() => config.enemyMiscSettingsEnabled);

            var maxCountSlider = enemySection.AddInterpretter(SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(config, 5, 100, 5, 10,
                M.m((AP_MConfig I) => I.MaxEnemyCount),
                "Maximum number of enemies",
                (AP_MConfig I, float f) => I.MaxEnemyCount = (uint)f,
                new ToolTip("No additional enemies spawn once this many are present.")));
            maxCountSlider.SetConditionalDisplayFunction(() => config.enemyMiscSettingsEnabled);

            var dropSlider = enemySection.AddInterpretter(
                SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(
                    config, 0, 100, 1f, 10f,
                    M.m((AP_MConfig I) => I.EnemyDropPercentage),
                    "Enemy resource drop percentage",
                    (AP_MConfig I, float f) =>
                    {
                        I.EnemyDropPercentage = f;
                        EnemyDropManager.ApplyEnemyDropSettings();
                    },
                    new ToolTip("Changes the percentage of dropped resources on kills.")));
            dropSlider.SetConditionalDisplayFunction(() => config.enemyMiscSettingsEnabled);
        }

        public static void BuildEnemySpawningDistanceSettings(ConsoleUiScreen screen, AP_MConfig config)
        {
            ScreenSegmentTable distanceSection = CreateSection(screen, "Enemy Spawning Distance", 3, 4);
            distanceSection.SetConditionalDisplay(() => !config.waveMode);

            distanceSection.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Enemies spawn at a customizable distance",
                "Enemies spawn at their preferred engagement range, adjusted by the minimum and bonus distance.",
                (AP_MConfig I, bool b) => I.EnemySpawnDistancePatch = b,
                (AP_MConfig I) => I.EnemySpawnDistancePatch));

            var bonusDistanceSlider = distanceSection.AddInterpretter(SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(config, 1, 5000, 50f, 500f,
                M.m((AP_MConfig I) => I.SpawnBonusDistance),
                "Engagement range bonus distance",
                (AP_MConfig I, float f) => I.SpawnBonusDistance = f,
                new ToolTip("Extra distance added to the engagement range.")));
            bonusDistanceSlider.SetConditionalDisplayFunction(() => config.EnemySpawnDistancePatch && !config.waveMode);

            var minSpawnSlider = distanceSection.AddInterpretter(SubjectiveFloatClampedWithBarFromMiddle<AP_MConfig>.Quick(config, 0, 10000, 100f, 2000f,
                M.m((AP_MConfig I) => I.MinimumSpawnrange),
                "Enemy minimum spawn distance",
                (AP_MConfig I, float f) => I.MinimumSpawnrange = f,
                new ToolTip("Enemies spawn at least this far away.")));
            minSpawnSlider.SetConditionalDisplayFunction(() => config.EnemySpawnDistancePatch && !config.waveMode);
        }
    }
}
