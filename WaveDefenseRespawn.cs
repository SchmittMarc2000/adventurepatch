using Assets.Scripts;
using BrilliantSkies.Core;
using BrilliantSkies.Core.Id;
using BrilliantSkies.Core.JsonPlus.Converters;
using BrilliantSkies.Core.Logger;
using BrilliantSkies.Core.Networking;
using BrilliantSkies.Core.Types;
using BrilliantSkies.Core.UniverseRepresentation;
using BrilliantSkies.Ftd.Constructs;
using BrilliantSkies.Ftd.Persistence.Inits;
using BrilliantSkies.Ftd.Planets;
using BrilliantSkies.Ftd.Planets.Factions;
using BrilliantSkies.Ftd.Planets.Instances;
using BrilliantSkies.Ftd.Planets.Instances.Factions;
using BrilliantSkies.PlayerProfiles;
using HarmonyLib;
using NetInfrastructure;
using System;
using System.Linq;
using UnityEngine;

namespace AdventurePatch
{
    /// <summary>
    /// Wave Defense rescue: remembers the last alive allied craft before it is destroyed and can
    /// respawn it (or the default adventure raft) when the adventure losing condition would fire.
    /// </summary>
    public static class WaveDefenseRespawn
    {
        private static Blueprint _lastBlueprint;
        private static Vector3d _lastPosition = new Vector3d(0.0, 50.0, 0.0);
        private static Quaternion _lastRotation = Quaternion.identity;
        private static ObjectId _lastTeam;
        private static ObjectId _lastForceId;
        private static string _lastName = "";
        private static bool _hasSnapshot;

        public static void CaptureBeforeDestruction(MainConstruct craft)
        {
            try
            {
                if (craft == null || craft.Destroyed) return;
                var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
                if (config == null || !config.waveMode) return;
                if (craft.GetTeam() != GAME_STATE.MyTeam) return;
                if (craft.GetConstructableType() != enumConstructableTypes.vehicle) return;
                if (craft.State == enumConstructableState.scrapping || craft.State == enumConstructableState.dead) return;

                Blueprint blueprint = BlueprintConverter.Convert(craft, saveDronesInWithBlueprint: true);
                if (blueprint == null) return;
                MakeBlueprintFullyAlive(blueprint);

                Force force = craft.GetForce();
                string name = force != null && !string.IsNullOrEmpty(force.Name) ? force.Name : "Restored Craft";
                blueprint.blueprintName = name;

                Vector3d position = new Vector3d(0.0, 50.0, 0.0);
                if (force != null)
                {
                    try { position = force.GetUniversalPositionOfForce(allowConstruct: true); } catch { }
                }
                Quaternion rotation = Quaternion.identity;
                try
                {
                    if (craft.myTransform != null) rotation = craft.myTransform.rotation;
                }
                catch
                {
                }

                _lastBlueprint = blueprint;
                _lastPosition = position;
                _lastRotation = rotation;
                _lastTeam = craft.GetTeam();
                _lastForceId = force != null ? force.Id : null;
                _lastName = name;
                _hasSnapshot = true;
                AdvLogger.LogInfo($"[AdventurePatch] Captured last allied craft '{name}' for Wave Defense pre-defeat respawn (cost {blueprint.CalculateResourceCost(ValueQueryType.SubsAndDrones).Material:F0}).");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to capture craft for Wave Defense respawn: {ex.Message}");
            }
        }

        public static string RestoreLastAlliedCraftOrRaft()
        {
            try
            {
                Blueprint blueprint = _lastBlueprint;
                bool usingRaft = false;
                string note;
                if (blueprint != null)
                {
                    note = "Your last alive allied craft was respawned.";
                }
                else
                {
                    blueprint = LoadAdventureRaftBlueprint();
                    usingRaft = true;
                    note = "The adventure raft has appeared again.";
                }
                if (blueprint == null)
                {
                    AdvLogger.LogInfo("[AdventurePatch] Wave Defense pre-defeat: neither last allied craft nor adventure raft could be loaded.");
                    return "No allied craft could be restored.";
                }

                string craftName = usingRaft ? "adventure raft" : _lastName;

                Vector3d position = _hasSnapshot ? _lastPosition : new Vector3d(0.0, 50.0, 0.0);
                Quaternion rotation = _hasSnapshot ? _lastRotation : Quaternion.identity;
                ObjectId team = _hasSnapshot && _lastTeam != null && _lastTeam.AppearsValid
                    ? _lastTeam
                    : (InstanceSpecification.i?.GetFirstActivePlayerFactionId(forceASelection: true) ?? GAME_STATE.MyTeam);

                ObjectId oldPrimaryId = InstanceSpecification.i?.Adventure?.PrimaryForceId;
                ObjectId oldForceId = _lastForceId;

                MainConstruct spawned = SpawnCraft(blueprint, craftName, position, rotation, team);
                if (spawned == null)
                {
                    AdvLogger.LogInfo("[AdventurePatch] Wave Defense pre-defeat: craft spawn returned null.");
                    return "No allied craft could be restored.";
                }

                Force newForce = spawned.GetForce();
                if (newForce != null)
                {
                    var adventure = InstanceSpecification.i?.Adventure;
                    if (adventure != null)
                    {
                        if (oldPrimaryId != null && oldPrimaryId != newForce.Id)
                        {
                            VictoryAssessmentPatch.RetargetVictoryConditions(oldPrimaryId, newForce.Id, true);
                            VictoryAssessmentPatch.UpdateSpawnPoints(oldPrimaryId, newForce.Id);
                        }
                        if (oldForceId != null && oldForceId != newForce.Id && oldForceId != oldPrimaryId)
                        {
                            VictoryAssessmentPatch.RetargetVictoryConditions(oldForceId, newForce.Id, true);
                            VictoryAssessmentPatch.UpdateSpawnPoints(oldForceId, newForce.Id);
                        }
                        adventure.PrimaryForceId = newForce.Id;
                    }
                }

                AdvLogger.LogInfo($"[AdventurePatch] Wave Defense pre-defeat: {note} New force ID {(newForce != null ? newForce.Id.ToString() : "null")}, position ({position.x:F0}, {position.y:F0}, {position.z:F0}).");
                return note;
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Wave Defense pre-defeat craft restoration failed: {ex}");
                return "Craft restoration failed.";
            }
        }

        /// <summary>Spawns a fully repaired blueprint craft as an allied vehicle and returns the new construct.</summary>
        public static MainConstruct SpawnCraft(Blueprint blueprint, string name, Vector3d position, Quaternion rotation, ObjectId team)
        {
            if (blueprint == null) return null;
            try
            {
                MakeBlueprintFullyAlive(blueprint);
                if (!string.IsNullOrEmpty(name)) blueprint.blueprintName = name;

                BlueprintInitialisation initialisation = new BlueprintInitialisation();
                try
                {
                    if (Net.IsServer && NetSys.System?.NetworkIdentities != null)
                    {
                        initialisation.NetViewSetter = new SetNvid(NetSys.System.NetworkIdentities.CreateIdentityId());
                    }
                }
                catch
                {
                }

                return initialisation.Run(
                    new BlueprintPositioning(position, rotation),
                    new Blueprint2Construct(blueprint, SpawnInstructions.IgnoreDamage | SpawnInstructions.PrepareForAction)
                    {
                        AssignNameToForce = true
                    },
                    team);
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to spawn blueprint craft '{name}': {ex}");
                return null;
            }
        }

        /// <summary>Chooses a spawn point beside the current main/allied craft for a newly loaded craft.</summary>
        public static void GetLoadedCraftSpawnPoint(out Vector3d position, out Quaternion rotation, out ObjectId team)
        {
            position = new Vector3d(0.0, 50.0, 0.0);
            rotation = Quaternion.identity;
            team = InstanceSpecification.i?.GetFirstActivePlayerFactionId(forceASelection: true) ?? GAME_STATE.MyTeam;
            try
            {
                MainConstruct anchor = null;
                Force primary = InstanceSpecification.i?.Adventure?.PrimaryForce;
                if (primary != null && primary.C != null && !primary.C.Destroyed)
                {
                    anchor = primary.C;
                }
                if (anchor == null)
                {
                    for (int i = 0; i < StaticConstructablesManager.Constructables.Count; i++)
                    {
                        MainConstruct candidate = StaticConstructablesManager.Constructables[i];
                        if (candidate == null || candidate.Destroyed) continue;
                        if (candidate.GetTeam() != GAME_STATE.MyTeam) continue;
                        if (candidate.GetConstructableType() != enumConstructableTypes.vehicle) continue;
                        anchor = candidate;
                        break;
                    }
                }
                if (anchor == null) return;
                Vector3 right = anchor.myTransform != null ? anchor.myTransform.right : Vector3.right;
                Vector3 gamePosition = anchor.SafePosition + right * 100f + Vector3.up * 30f;
                if (PlanetList.MainFrame != null)
                {
                    position = PlanetList.MainFrame.FramePositionToUniversalPosition(gamePosition);
                }
                if (anchor.myTransform != null) rotation = anchor.myTransform.rotation;
                if (anchor.GetTeam() != null && anchor.GetTeam().AppearsValid) team = anchor.GetTeam();
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to compute loaded craft spawn point: {ex.Message}");
            }
        }

        private static Blueprint LoadAdventureRaftBlueprint()
        {
            try
            {
                InstanceFaction faction = InstanceSpecification.i?.GetFirstActivePlayerFaction(true);
                var designs = faction?.FactionSpec?.Designs?.Designs;
                if (designs == null)
                {
                    designs = FactionSpecifications.i?.Factions?.FirstOrDefault()?.Designs?.Designs;
                }
                if (designs == null) return null;
                var raft = designs.FirstOrDefault(d => d != null && d.Name == "adventure raft")
                    ?? designs.FirstOrDefault(d => d != null && d.ConstructableType == enumConstructableTypes.vehicle);
                if (raft == null) return null;
                var file = raft.GetBlueprintFile();
                if (file == null || !file.Exists) return null;
                return file.Load();
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to load adventure raft blueprint: {ex.Message}");
                return null;
            }
        }

        private static void MakeBlueprintFullyAlive(Blueprint blueprint)
        {
            if (blueprint == null) return;
            if (blueprint.BlockState != null)
            {
                for (int i = 0; i < blueprint.BlockState.Length; i++)
                {
                    blueprint.BlockState[i] = DeadState.Alive;
                }
            }
            blueprint.AliveCount = blueprint.BlockCount;
            blueprint.NextBlockToRepair = 0;
            if (blueprint.SCs != null)
            {
                for (int i = 0; i < blueprint.SCs.Count; i++)
                {
                    MakeBlueprintFullyAlive(blueprint.SCs[i]);
                }
            }
        }
    }

    [HarmonyPatch(typeof(MainConstruct), "DestroyCompletely")]
    public static class WaveDefenseCraftDestructionPatch
    {
        static void Prefix(MainConstruct __instance)
        {
            try
            {
                WaveDefenseRespawn.CaptureBeforeDestruction(__instance);
            }
            catch
            {
            }
        }
    }
}
