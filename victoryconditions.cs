using BrilliantSkies.Core.Enumerations;
using BrilliantSkies.Core.Id;
using BrilliantSkies.Core.Logger;
using BrilliantSkies.FromTheDepths.Game;
using BrilliantSkies.Ftd.Constructs;
using BrilliantSkies.Ftd.Planets.Instances;
using BrilliantSkies.Ftd.Planets.Instances.Adventure;
using BrilliantSkies.Ftd.Planets.Instances.VictoryConditions;
using BrilliantSkies.PlayerProfiles;
using HarmonyLib;
using System;

namespace AdventurePatch
{
    [HarmonyPatch(typeof(VictoryAssessment))]
    [HarmonyPatch("AssessVictory")]
    public class VictoryAssessmentPatch
    {
        private static bool IsAlliedVehicle(MainConstruct construct)
        {
            try
            {
                if (construct == null || construct.Destroyed) return false;
                if (construct.GetTeam() != GAME_STATE.MyTeam) return false;
                if (construct.GetConstructableType() != enumConstructableTypes.vehicle) return false;
                if (construct.State == enumConstructableState.scrapping || construct.State == enumConstructableState.dead) return false;
                Force force = construct.GetForce();
                if (force == null || force.Deleted || !force.IsInPlay || !force.Exists) return false;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static float GetVehicleCost(MainConstruct construct)
        {
            try
            {
                Force force = construct?.GetForce();
                if (force != null && force.Source != null)
                {
                    return force.Source.GetResourceCost(ValueQueryType.AliveSub).Material;
                }
                if (construct != null && construct.MainBasicsRestricted != null)
                {
                    return construct.MainBasicsRestricted.GetResourceCost(ValueQueryType.AliveSub).Material;
                }
            }
            catch
            {
            }
            return 0f;
        }

        private static bool HasAnyAlliedVehicle()
        {
            for (int i = 0; i < StaticConstructablesManager.Constructables.Count; i++)
            {
                if (IsAlliedVehicle(StaticConstructablesManager.Constructables[i]))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsPrimaryForceAvailable(ObjectId primaryId)
        {
            try
            {
                InstanceSpecification instance = InstanceSpecification.i;
                if (instance?.Adventure == null || primaryId == null) return false;
                Force primary = instance.Adventure.PrimaryForce;
                if (primary == null || primary.Deleted || !primary.IsInPlay || !primary.Exists) return false;
                if (primary.FactionId != GAME_STATE.MyTeam) return false;
                if (primary.GetConstructableType() != enumConstructableTypes.vehicle) return false;
                return primary.C != null && !primary.C.Destroyed && primary.C.GetTeam() == GAME_STATE.MyTeam;
            }
            catch
            {
                return false;
            }
        }

        private static Force FindMostExpensiveAlliedVehicle(out float bestCost)
        {
            Force bestForce = null;
            bestCost = -1f;
            for (int i = 0; i < StaticConstructablesManager.Constructables.Count; i++)
            {
                MainConstruct construct = StaticConstructablesManager.Constructables[i];
                if (!IsAlliedVehicle(construct)) continue;
                Force force = construct.GetForce();
                if (force == null || force.Id == null) continue;
                float cost = GetVehicleCost(construct);
                if (bestForce == null || cost > bestCost)
                {
                    bestCost = cost;
                    bestForce = force;
                }
            }
            return bestForce;
        }

        private static bool IsForceDeadOrMissing(ObjectId forceId)
        {
            try
            {
                if (forceId == null || forceId == ObjectId.NoLinkage) return true;
                InstanceSpecification instance = InstanceSpecification.i;
                var worldForce = instance?.Factions?.GetForce(forceId);
                if (worldForce == null) return true;
                if (worldForce.SpawnedForce == null || worldForce.SpawnedForce.Deleted || !worldForce.SpawnedForce.Exists) return true;
                return false;
            }
            catch
            {
                return true;
            }
        }

        /// <summary>
        /// The default adventure fail condition is "your adventure craft was destroyed" (forcehealthbelow 0). It is
        /// identified by type, fail flag, player faction and threshold so it can follow the current main vehicle.
        /// </summary>
        private static bool IsAdventureVehicleLossCondition(ConditionSettings settings, ConditionHeader header)
        {
            if (settings == null) return false;
            if (settings.ConditionType != enumConditionType.forcehealthbelow) return false;
            if (Math.Abs(settings.FirstArguement) > 0.0001f) return false;
            if (header != null)
            {
                return header.PassFail == enumPassFail.fail && header.FactionAffected == GAME_STATE.MyTeam;
            }
            return settings.FactionId == GAME_STATE.MyTeam;
        }

        private static bool UpdateConditionSettings(ConditionSettings settings, ConditionHeader header, ObjectId oldPrimaryId, ObjectId newPrimaryId, bool retargetDefaultCondition)
        {
            if (settings == null || newPrimaryId == null) return false;

            bool matchesOldPrimary = oldPrimaryId != null && settings.ForceId == oldPrimaryId;
            bool isDefaultFail = retargetDefaultCondition
                && IsAdventureVehicleLossCondition(settings, header)
                && IsForceDeadOrMissing(settings.ForceId);
            if (!matchesOldPrimary && !isDefaultFail) return false;

            bool changed = false;
            if (settings.ForceId != newPrimaryId)
            {
                settings.ForceId = newPrimaryId;
                changed = true;
            }

            try
            {
                InstanceSpecification instance = InstanceSpecification.i;
                var newWorldForce = instance?.Factions?.GetForce(newPrimaryId);
                if (newWorldForce != null)
                {
                    if (settings.FactionId != newWorldForce.FactionId)
                    {
                        settings.FactionId = newWorldForce.FactionId;
                        changed = true;
                    }
                    if (settings.FleetId != newWorldForce.FleetId)
                    {
                        settings.FleetId = newWorldForce.FleetId;
                        changed = true;
                    }
                }
            }
            catch
            {
            }
            return changed;
        }

        internal static void RetargetVictoryConditions(ObjectId oldPrimaryId, ObjectId newPrimaryId, bool retargetDefaultCondition)
        {
            try
            {
                InstanceVictoryConditions victoryConditions = InstanceSpecification.i?.VictoryConditions;
                if (victoryConditions == null || newPrimaryId == null) return;

                int changed = 0;
                if (victoryConditions.FullConditions != null)
                {
                    foreach (FullCondition condition in victoryConditions.FullConditions)
                    {
                        if (condition == null) continue;
                        if (UpdateConditionSettings(condition.Settings, condition.Header, oldPrimaryId, newPrimaryId, retargetDefaultCondition))
                        {
                            changed++;
                        }
                    }
                }
                if (victoryConditions.PartialConditions != null)
                {
                    foreach (PartialCondition condition in victoryConditions.PartialConditions)
                    {
                        if (condition == null) continue;
                        if (UpdateConditionSettings(condition.Settings, null, oldPrimaryId, newPrimaryId, false))
                        {
                            changed++;
                        }
                    }
                }
                if (changed > 0)
                {
                    AdvLogger.LogInfo($"[AdventurePatch] Retargeted {changed} victory condition(s) to main vehicle force ID {newPrimaryId}.");
                }
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to retarget victory conditions: {ex.Message}");
            }
        }

        internal static void UpdateSpawnPoints(ObjectId oldPrimaryId, ObjectId newPrimaryId)
        {
            try
            {
                if (oldPrimaryId == null || newPrimaryId == null) return;
                InstanceSpecification instance = InstanceSpecification.i;
                var faction = instance?.GetFirstActivePlayerFaction(true);
                if (faction?.Players?.SpawnPoints == null) return;
                int changed = 0;
                foreach (var spawnPoint in faction.Players.SpawnPoints)
                {
                    if (spawnPoint != null && spawnPoint.ForceId == oldPrimaryId)
                    {
                        spawnPoint.ForceId = newPrimaryId;
                        changed++;
                    }
                }
                if (changed > 0)
                {
                    AdvLogger.LogInfo($"[AdventurePatch] Updated {changed} player spawn point(s) from old main vehicle force ID {oldPrimaryId} to {newPrimaryId}.");
                }
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to update spawn points: {ex.Message}");
            }
        }

        /// <summary>
        /// Keeps the adventure's main vehicle assignment up to date. When the current primary force is gone, the
        /// most expensive surviving allied vehicle becomes the new primary force and the vanilla destruction fail
        /// condition is retargeted to it, so the assignment also survives when the win condition fix is disabled or
        /// the mod is not loaded later. If no allied vehicle remains, nothing is reassigned and the game loses.
        /// </summary>
        private static void EnsurePrimaryVehicle()
        {
            try
            {
                InstanceSpecification instance = InstanceSpecification.i;
                if (instance?.Adventure == null || instance.Header == null || !instance.Header.IsAdventure) return;

                ObjectId currentPrimaryId = instance.Adventure.PrimaryForceId;
                if (IsPrimaryForceAvailable(currentPrimaryId))
                {
                    // Fix saves made before the condition was retargeted (or with only PrimaryForceId updated).
                    RetargetVictoryConditions(null, currentPrimaryId, true);
                    return;
                }

                Force nextPrimary = FindMostExpensiveAlliedVehicle(out float bestCost);
                if (nextPrimary == null || nextPrimary.Id == null) return;

                ObjectId newPrimaryId = nextPrimary.Id;
                instance.Adventure.PrimaryForceId = newPrimaryId;
                RetargetVictoryConditions(currentPrimaryId, newPrimaryId, true);
                UpdateSpawnPoints(currentPrimaryId, newPrimaryId);
                AdvLogger.LogInfo($"[AdventurePatch] Main vehicle force {currentPrimaryId} is gone; reassigned main vehicle to '{nextPrimary.Name}' (force ID {newPrimaryId}, cost {bestCost:F0}).");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to update main vehicle assignment: {ex.Message}");
            }
        }

        static bool Prefix(VictoryAssessment __instance)
        {
            if (InstanceSpecification.i?.Header == null || !InstanceSpecification.i.Header.IsAdventure)
            {
                return true;
            }
            if (GAME_STATE.GetGameType() == enumGameType.worldeditor ||
                (bool)AccessTools.Field(typeof(VictoryAssessment), "_victoryOrFailureAssigned").GetValue(__instance))
            {
                return true;
            }

            AP_MConfig config = ProfileManager.Instance?.GetModule<AP_MConfig>();
            if (config == null) return true;

            if (config.waveMode)
            {
                if (WavePreDefeatScreen.Active)
                {
                    return false;
                }
                if (config.AdjustWincon)
                {
                    EnsurePrimaryVehicle();
                }
                ConditionHeader assessed = InstanceSpecification.i.VictoryConditions.AssessConditions();
                if (assessed != null && assessed.PassFail == enumPassFail.fail)
                {
                    AdvLogger.LogInfo($"[AdventurePatch] Wave Defense losing condition intercepted: {assessed.OneLiner?.ScrapableEnglish ?? assessed.PassFailDescription?.ScrapableEnglish ?? "failure"}");
                    SpawnWaveMode.HandleWaveDefenseLosingCondition();
                    return false;
                }
                if (config.AdjustWincon && HasAnyAlliedVehicle())
                {
                    return false;
                }
                return true;
            }

            if (!config.AdjustWincon)
            {
                return true;
            }

            // Adjust Losecondition: keep the main-vehicle assignment and the vanilla fail condition in sync,
            // then skip the vanilla assessment while any allied vehicle exists. When the last vehicle is gone,
            // let the vanilla assessment run (the retargeted fail condition loses the game).
            EnsurePrimaryVehicle();
            if (HasAnyAlliedVehicle())
            {
                return false;
            }
            AdvLogger.LogInfo("[AdventurePatch] No allied vehicles found - proceeding with victory assessment");
            return true;
        }
    }
}
