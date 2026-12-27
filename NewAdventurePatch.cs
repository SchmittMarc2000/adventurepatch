using Assets.Scripts.Persistence;
using BrilliantSkies.Core.Logger;
using BrilliantSkies.Ftd.Constructs;
using BrilliantSkies.Ftd.Planets;
using BrilliantSkies.Ftd.Planets.Factions;
using BrilliantSkies.Ftd.Planets.Instances;
using BrilliantSkies.Ftd.Planets.Instances.Factions;
using BrilliantSkies.Ftd.Planets.Instances.Factions.Fleets;
using BrilliantSkies.Ftd.Planets.Instances.Factions.Fleets.Forces;
using BrilliantSkies.PlayerProfiles;
using BrilliantSkies.Ui.Consoles;
using BrilliantSkies.Ui.Consoles.Getters;
using BrilliantSkies.Ui.Consoles.Interpretters.Subjective;
using BrilliantSkies.Ui.Consoles.Interpretters.Subjective.Buttons;
using BrilliantSkies.Ui.Consoles.Interpretters.Subjective.Texts;
using BrilliantSkies.Ui.Examples.AdventureLaunching;
using BrilliantSkies.Ui.Tips;
using HarmonyLib;
using System;
using System.Linq;
using UnityEngine;

namespace AdventurePatch
{
    /// <summary>
    /// Replaces the vanilla New Adventure panel body (name + heartstone choice) with the AdventurePatch
    /// starting setup: starting mode switch and the mode-relevant settings.
    /// </summary>
    [HarmonyPatch(typeof(NewAdventurePanel), nameof(NewAdventurePanel.Build))]
    public static class NewAdventurePanelPatch
    {
        static bool Prefix(NewAdventurePanel __instance)
        {
            try
            {
                BuildPanel(__instance);
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to build New Adventure panel: {ex.Message}");
                return true;
            }
            return false;
        }

        private static void BuildPanel(NewAdventurePanel panel)
        {
            NewAdventureLaunch launch = panel._focus;
            AP_MConfig config = ProfileManager.Instance?.GetModule<AP_MConfig>();

            panel.CreateHeader("Name", new ToolTip("What this adventure will be called in your save list"));
            var nameSegment = panel.CreateStandardSegment();
            nameSegment.AddInterpretter(new TextInput<NewAdventureLaunch>(
                launch,
                M.m<NewAdventureLaunch>((NewAdventureLaunch I) => I.Name),
                M.m<NewAdventureLaunch>("Adventure name:"),
                M.m<NewAdventureLaunch>(new ToolTip("The name of your adventure")),
                (NewAdventureLaunch I, string s) => { I.Name = s; },
                null,
                (string s) => s,
                (NewAdventureLaunch I, string s) => (string)null));

            if (config != null)
            {
                panel.CreateSpace();
                AP_SettingsSections.BuildModeSelection(panel, config, true, "Starting Mode");
                AP_SettingsSections.BuildQolSettings(panel, config, "General Adventure Settings");
                AP_SettingsSections.BuildWaveSettings(panel, config);
                AP_SettingsSections.BuildResourceZoneSettings(panel, config);
                AP_SettingsSections.BuildChallengeSettings(panel, config);
                AP_SettingsSections.BuildEnemySettings(panel, config);
                AP_SettingsSections.BuildAdventureOverrides(panel, config);
            }

            panel.CreateSpace();
            panel.CreateHeader("Launch", new ToolTip("Begin your new adventure"));
            var launchSegment = panel.CreateStandardSegment();
            if (config != null)
            {
                launchSegment.AddInterpretter(new SubjectiveDisplay<AP_MConfig>(
                    config,
                    M.m((AP_MConfig I) =>
                        (I.waveMode ? "Starting mode: Wave Defense Mode" : (I.challengeMode ? "Starting mode: Challenges" : "Starting mode: QOL"))
                        + (Mathf.Approximately(I.adventureStartingDifficulty, 1f) ? "" : $" | Starting difficulty: {I.adventureStartingDifficulty}")
                        + (string.IsNullOrEmpty(I.waveStartingCraft) ? "" : $" | Starting craft: {I.waveStartingCraft}"))));
            }
            launchSegment.AddInterpretter(new SubjectiveButton<NewAdventureLaunch>(
                launch,
                M.m<NewAdventureLaunch>("Begin a new adventure"),
                M.m<NewAdventureLaunch>(new ToolTip("Launch the adventure with the settings above.")),
                null,
                (NewAdventureLaunch I) =>
                {
                    panel.Window.CloseWindow();
                    I.Begin();
                }));
            launchSegment.SpaceBelow = 40f;
        }
    }

    /// <summary>Makes the New Adventure setup window much larger than the vanilla 0.5 x 0.6 panel.</summary>
    [HarmonyPatch(typeof(NewAdventureUi), "BuildInterface")]
    public static class NewAdventureUi_BuildInterface_Patch
    {
        static void Postfix(ConsoleWindow __result)
        {
            if (__result != null)
            {
                __result.SetSizeAndPosition(WindowSizing.GetSizeCentral(0.85f, 0.88f));
            }
        }
    }

    /// <summary>
    /// Applies the selected starting craft to new adventures in every mode after the vanilla adventure
    /// instance has been created (replacing the default adventure raft design on the primary force).
    /// </summary>
    [HarmonyPatch(typeof(NewAdventureStuff), "AdjustInstanceToBeANewAdventure")]
    public static class NewAdventureStartingCraftPatch
    {
        private const int StartingCraftBonusMaterialMin = 10000;
        private const int StartingCraftBonusMaterialMax = 15000;

        private static void ApplyStartingCraftSupport(InstanceSpecification i, InstanceFaction faction, WorldStateForce primary, float blueprintMinY)
        {
            try
            {
                WorldStateFleet fleet = faction.Fleets?.Fleets?.FirstOrDefault(f => f != null && f.Forces != null && f.Forces.Contains(primary));
                if (fleet != null)
                {
                    float lift = Mathf.Max(0f, -blueprintMinY);
                    if (lift > 0.01f)
                    {
                        var pos = fleet.Position;
                        double oldY = pos.y;
                        pos.y += lift;
                        fleet.Position = pos;
                        AdvLogger.LogInfo($"[AdventurePatch] Starting craft spawn height: blueprint minY={blueprintMinY:F1}, fleet y {oldY:F1} -> {fleet.Position.y:F1} (lift {lift:F1}).");
                    }
                    else
                    {
                        AdvLogger.LogInfo($"[AdventurePatch] Starting craft spawn height unchanged: blueprint minY={blueprintMinY:F1}, fleet y={fleet.Position.y:F1}.");
                    }
                }
                else
                {
                    AdvLogger.LogInfo("[AdventurePatch] Starting craft spawn height: could not find primary force fleet; leaving height unchanged.");
                }

                int bonus = UnityEngine.Random.Range(StartingCraftBonusMaterialMin, StartingCraftBonusMaterialMax + 1);
                double before = faction.ResourceStore.Material.Quantity;
                faction.ResourceStore.Material.Quantity += bonus;
                AdvLogger.LogInfo($"[AdventurePatch] Custom starting craft bonus material: +{bonus} commodities ({before:F0} -> {faction.ResourceStore.Material.Quantity:F0}).");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to apply starting craft bonus/height: {ex.Message}");
            }
        }

        /// <summary>Material cost of a blueprint file used for the starting-craft difficulty recommendation.</summary>
        public static bool TryGetBlueprintMaterialCost(string relativePath, out double materialCost)
        {
            materialCost = 0.0;
            try
            {
                BlueprintFile file = ResolveStartingCraftFile(relativePath);
                if (file == null || file.MadeByReforged) return false;
                if (file.MaterialCost > 0.001)
                {
                    materialCost = file.MaterialCost;
                    return true;
                }
                Blueprint blueprint = file.Load();
                if (blueprint != null)
                {
                    double calculated = blueprint.CalculateResourceCost(ValueQueryType.SubsAndDrones).Material;
                    if (calculated > 0.001)
                    {
                        materialCost = calculated;
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to read starting craft cost for '{relativePath}': {ex.Message}");
            }
            return false;
        }

        /// <summary>Loads a blueprint file for the "load craft (pay materials)" menu.</summary>
        public static bool TryLoadBlueprintForSpawning(string relativePath, out Blueprint blueprint, out double materialCost, out string craftName)
        {
            blueprint = null;
            materialCost = 0.0;
            craftName = "";
            try
            {
                BlueprintFile file = ResolveStartingCraftFile(relativePath);
                if (file == null) return false;
                Blueprint loaded = file.Load();
                if (loaded == null) return false;
                craftName = !string.IsNullOrEmpty(file.Name) ? file.Name : loaded.blueprintName;
                if (string.IsNullOrEmpty(craftName)) craftName = "Loaded craft";
                loaded.blueprintName = craftName;
                double cost = loaded.CalculateResourceCost(ValueQueryType.SubsAndDrones).Material;
                if (cost <= 0.001) cost = file.MaterialCost;
                blueprint = loaded;
                materialCost = cost;
                return true;
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to load blueprint '{relativePath}' for spawning: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Recommended starting difficulty: run the craft material cost through the difficulty-from-cost
        /// formula, subtract 5, then round to the nearest multiple of 5 (clamped to the slider range).
        /// </summary>
        public static float CalculateRecommendedStartingDifficulty(double materialCost)
        {
            int costDifficulty = AdventurePatchUtils.CalculateDifficulty(materialCost);
            float raw = costDifficulty - 5f;
            float rounded = (float)Math.Round(raw / 5.0) * 5f;
            float recommended = Mathf.Clamp(rounded, 1f, 100f);
            AdvLogger.LogInfo($"[AdventurePatch] Recommended starting difficulty for craft cost {materialCost:F0}: cost formula difficulty {costDifficulty}, minus 5 = {raw:F0}, rounded to nearest 5 = {rounded:F0}, clamped = {recommended:F0}.");
            return recommended;
        }

        private static BlueprintFile ResolveStartingCraftFile(string relativePath)
        {
            if (string.IsNullOrEmpty(relativePath)) return null;
            string cleaned = relativePath.Replace('\\', '/').Trim();
            if (cleaned.EndsWith(".blueprint", StringComparison.OrdinalIgnoreCase))
            {
                cleaned = cleaned.Substring(0, cleaned.Length - ".blueprint".Length);
            }

            BlueprintFolder[] roots =
            {
                GameFolders.GetCombinedBlueprintFolder(saving: false),
                GameFolders.GetPlayerBlueprintFolderOnly(),
                GameFolders.GetPlayerBlueprintFolder(),
                GameFolders.GetBuiltInBlueprintFolder()
            };
            foreach (BlueprintFolder root in roots)
            {
                try
                {
                    BlueprintFile file = root.GetFile(cleaned, appendFileExtension: true);
                    if (file != null && file.Exists) return file;
                }
                catch
                {
                }
            }
            return null;
        }

        static void Postfix(InstanceSpecification __0)
        {
            try
            {
                InstanceSpecification i = __0 ?? InstanceSpecification.i;
                AP_MConfig config = ProfileManager.Instance?.GetModule<AP_MConfig>();
                if (config == null || string.IsNullOrEmpty(config.waveStartingCraft)) return;
                if (i?.Adventure == null || i.Factions?.Factions == null || i.Factions.Factions.Count == 0) return;

                var faction = i.Factions.Factions[0];
                var primary = faction.AllForces().FirstOrDefault(f => f.Id == i.Adventure.PrimaryForceId);
                if (primary == null) return;

                BlueprintFile blueprintFile = ResolveStartingCraftFile(config.waveStartingCraft);
                if (blueprintFile != null)
                {
                    if (blueprintFile.MadeByReforged)
                    {
                        AdvLogger.LogInfo($"[AdventurePatch] Starting craft blueprint '{config.waveStartingCraft}' is Reforged; keeping default adventure raft.");
                        return;
                    }
                    var blueprint = blueprintFile.Load();
                    if (blueprint != null)
                    {
                        blueprint.blueprintName = blueprintFile.Name;
                        primary.AssignBlueprint(blueprint);
                        AdvLogger.LogInfo($"[AdventurePatch] Using blueprint '{config.waveStartingCraft}' as the starting craft.");
                        ApplyStartingCraftSupport(i, faction, primary, blueprint.MinCords.y);
                        return;
                    }
                    AdvLogger.LogInfo($"[AdventurePatch] Failed to load starting craft blueprint '{config.waveStartingCraft}'.");
                }

                // Backwards-compatible fallback: design name from the player faction.
                var designs = faction.FactionSpec?.Designs?.Designs;
                if (designs == null)
                {
                    designs = FactionSpecifications.i?.Factions?.FirstOrDefault()?.Designs?.Designs;
                }
                if (designs != null)
                {
                    var design = designs.FirstOrDefault(d => d != null && d.Name == config.waveStartingCraft);
                    if (design != null)
                    {
                        primary.ChangeDesignId(FactionSpecifications.i, design.Id);
                        primary.Name = design.Name;
                        AdvLogger.LogInfo($"[AdventurePatch] Using '{design.Name}' as the starting craft.");
                        ApplyStartingCraftSupport(i, faction, primary, design.MinimumDimensions.y);
                        return;
                    }
                }
                AdvLogger.LogInfo($"[AdventurePatch] Starting craft '{config.waveStartingCraft}' was not found; keeping default adventure raft.");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to apply starting craft: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Applies the selected starting warp plane difficulty to new adventures in every mode.
    /// </summary>
    [HarmonyPatch(typeof(NewAdventureStuff), "AdjustInstanceToBeANewAdventure")]
    public static class NewAdventureStartingDifficultyPatch
    {
        static void Postfix(InstanceSpecification __0)
        {
            try
            {
                InstanceSpecification i = __0 ?? InstanceSpecification.i;
                AP_MConfig config = ProfileManager.Instance?.GetModule<AP_MConfig>();
                if (config == null || i?.Adventure == null) return;
                // New adventure: start with a fresh boss blacklist.
                config.usedBossDesigns = new System.Collections.Generic.List<string>();
                // Apply to every mode including Wave Defense auto-increase, which reads the actual
                // adventure difficulty (the opening red portal still applies when it is below 5).
                float difficulty = Mathf.Clamp(config.adventureStartingDifficulty, 0.1f, 100f);
                if (Mathf.Approximately(difficulty, 1f)) return;
                i.Adventure.WarpPlaneDifficulty = difficulty;
                AdvLogger.LogInfo($"[AdventurePatch] Using starting difficulty {difficulty} for the new adventure.");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to apply starting difficulty: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Bakes the panel choices into the new adventure's ModData save file and applies the runtime hooks
    /// as soon as the new adventure instance has been created.
    /// </summary>
    [HarmonyPatch(typeof(NewAdventureStuff), "AwakeFromChange")]
    public static class NewAdventureStuff_AwakeFromChange_Patch
    {
        static void Postfix(NewAdventureStuff __instance)
        {
            try
            {
                SpawnWaveMode.setWaveCount(0);
                InstanceSpecification instance = InstanceSpecification.i;
                var planetFile = Planet.i?.File;
                AP_MConfig config = ProfileManager.Instance?.GetModule<AP_MConfig>();
                if (instance == null || planetFile == null || config == null) return;

                int slot = __instance.SaveSlot;
                if (instance.Header != null && instance.Header.Id != null)
                {
                    slot = instance.Header.Id.Id;
                }

                AdventureSaveManager.SaveModData(planetFile, slot, slot, config);
                EnemyDropManager.ApplyEnemyDropSettings();
                AdventureModeProgression_RunAdventureMode_Patch.updateSettings();
                AdvLogger.LogInfo($"[AdventurePatch] Saved and applied new adventure settings for slot {slot}.");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to save new adventure settings: {ex.Message}");
            }
        }
    }
}
