using Assets.Scripts;
using BrilliantSkies.Core;
using BrilliantSkies.Core.Control.Tuning;
using BrilliantSkies.Core.Help;
using BrilliantSkies.Core.Id;
using BrilliantSkies.Core.Logger;
using BrilliantSkies.Core.Networking;
using BrilliantSkies.Core.Timing;
using BrilliantSkies.Core.Types;
using BrilliantSkies.Core.UniverseRepresentation;
using BrilliantSkies.Core.Widgets;
using BrilliantSkies.FromTheDepths.Planets;
using BrilliantSkies.Ftd.Constructs.Modules.All.FireDamage;
using BrilliantSkies.Ftd.Maps.Editors.Factions;
using BrilliantSkies.Ftd.Multiplayer.NetworkCommunication;
using BrilliantSkies.Ftd.Multiplayer.Requests;
using BrilliantSkies.Ftd.Planets;
using BrilliantSkies.Ftd.Planets.Factions;
using BrilliantSkies.Ftd.Planets.Factions.Designs;
using BrilliantSkies.Ftd.Planets.Instances;
using BrilliantSkies.Ftd.Planets.Instances.Factions;
using BrilliantSkies.Ftd.Terrain;
using BrilliantSkies.Localisation.Runtime.FileManagers.Files;
using BrilliantSkies.PlayerProfiles;
using BrilliantSkies.Ui.Special.InfoStore;
using BrilliantSkies.Ui.Tips;
using HarmonyLib;
using NetInfrastructure;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using UnityEngine;
using Quaternion = UnityEngine.Quaternion;
using Random = UnityEngine.Random;
using Vector3 = UnityEngine.Vector3;


namespace AdventurePatch
{
    public static class AdventurePatchUtils
    {
        public static string currentplanet = "";
        public static int clearEnemies()
        {
            AdvLogger.LogInfo("[AdventurePatch UTILS] Clearing all enemies. ");
            int count = 0;
            for (int i = StaticConstructablesManager.Constructables.Count - 1; i >= 0; i--)
            {
                var construct = StaticConstructablesManager.Constructables[i];
                if (construct != null && construct.GetTeam() != GAME_STATE.MyTeam)
                {
                    count++;
                    construct.DestroyCompletely(DestroyReason.Wiped, true);
                }
            }
            return count;
        }
        public static void RepairConstruct(AllConstruct C)
        {
            if (C.State == enumConstructableState.scrapping)
            {
                return;
            }

            for (int num = C.Main.FireRestricted.Fires.Count; num > 0; num--)
            {
                Fire fire = C.Main.FireRestricted.Fires[num - 1];
                fire.FuelInfo.Fuel = 0f;
            }

            List<Block> blocks = C.AllBasics.AliveAndDead.Blocks;
            for (int num2 = blocks.Count - 1; num2 >= 0; num2--)
            {
                Block block = blocks[num2];
                if (!block.IsAlive)
                {
                    block.RepairToBlock();
                    C.BlockRepairedSoPerformAllActions(block);
                }
                else if (block.GetCurrentHealth() != block.MaximumHealth)
                {
                    block.SetCurrentHealth(block.MaximumHealth);
                    block.ChunkStuff.RequestChunkColorOrVisibilityChange();
                    block.FireDamageFraction = 0f;
                }
            }

            foreach (SubConstruct subConstruct in C.AllBasics.SubConstructList)
            {
                RepairConstruct(subConstruct);
            }
        }
        public static int GetEnemyCount()
        {
            int count = 0;
            for (int i = 0; i < StaticConstructablesManager.Constructables.Count; i++)
            {
                var construct = StaticConstructablesManager.Constructables[i];
                if (construct != null && construct.GetTeam() != GAME_STATE.MyTeam)
                {
                    count++;
                }
            }
            return count;
        }
        public static int CalculatePlayerTeamCost()
        {
            float materialCost = 0f;
            int count = 0;
            for (int i = 0; i < StaticConstructablesManager.Constructables.Count; i++)
            {
                var construct = StaticConstructablesManager.Constructables[i];
                var force = construct?.GetForce();

                if (force == null) continue;
                if (force.Source == null) continue;
                if (force.FactionId != GAME_STATE.MyTeam)
                {
                    continue;
                }
                count++;
                materialCost += force.Source.GetResourceCost(ValueQueryType.AliveSub).Material;
            }
            return (int)materialCost;
        }
        public static int CalculateDifficulty(double materialCost)
        {
            // Base formula which is precise in mid ranges
            double baseDiff = 0.01648 * Math.Pow(materialCost, 0.6242);
            double correction = 1.0;
            
            if (materialCost < 50000)
            {
                // Lower range correction (brings difficulty down at very low costs)
                correction = 0.2 + 0.8 * (materialCost / 50000);
            }
            else if (materialCost > 1000000)
            {
                // Upper range correction (brings difficulty down at very high costs)
                correction = 1.0 - 0.15 * ((materialCost - 1000000) / 500000);
                correction = Math.Max(0.85, correction);
            }
            
            return (int)(baseDiff * correction);
        }



        public static Vector3d FindAPointInFrontOfPrimaryForce(float range, out Quaternion rotation)
        {
            // Get random horizontal angle (full 360 degrees)
            float horizontalAngle = Random.Range(0f, 360f);

            Quaternion quaternion = InstanceSpecification.i.Adventure.PrimaryForce.C.myTransform.rotation;
            quaternion = Angles.RemoveRollAndPitch(quaternion);

            Vector3d primaryForceUniversePosition = InstanceSpecification.i.Adventure.PrimaryForceUniversePosition;

            // Calculate direction on flat XZ plane only (no vertical component)
            Vector3 flatDirection = Quaternion.Euler(0f, horizontalAngle, 0f) * quaternion * new Vector3(0f, 0f, 1f);
            flatDirection.y = 0f;
            flatDirection.Normalize();

            // Position at exact range on the flat plane
            Vector3d vector3d = primaryForceUniversePosition + (Vector3d)(flatDirection * range);


            Vector3 forward = (primaryForceUniversePosition - vector3d).ToSingle();
            forward.y = 0f;
            rotation = Quaternion.LookRotation(forward, Vector3.up);
            return vector3d;
        }

        public static void TakeRedPortal()
        {
            if (Net.IsClient) return;
            AdventureModeProgression_Common_DoWarp_Patch.shouldRecordAndRestore = true;
            if (Net.IsServer)
            {
                InstantComs.GetSingleton().SendRpc(new RpcRequest(delegate (INetworkIdentity n)
                {
                    ServerOutgoingRpcs.ChangeWarpPlane(n, WarpGateType.Harder, InstanceSpecification.i.Adventure.PrimaryForceUniversePosition);
                }));
            }
            AdventureModeProgression.Common_DoWarp(WarpGateType.Harder, InstanceSpecification.i.Adventure.PrimaryForceUniversePosition);
        }
        /// <summary>One craft design that might spawn in the current cost range, with its selection data.</summary>
        public class WaveCandidate
        {
            public WorldSpecificationFactionDesign Design;
            public float ActualCost;
            public float EffectiveCost;
            public float ChancePenalty;
            public int Segment;
        }

        /// <summary>One predetermined wave spawn entry: the design and its blueprint material cost.</summary>
        public class WavePlanEntry
        {
            public WorldSpecificationFactionDesign Design;
            public float Cost;
        }

        private const int WaveSegmentCount = 8;
        private const float WaveSegmentOffset = 1.75f;

        /// <summary>
        /// Evaluates which craft might possibly spawn for the given cost range and returns them as an
        /// array. The count of this array is also the ceiling for the number of enemies a wave can plan.
        /// </summary>
        public static List<WaveCandidate> BuildWaveCandidates(float min, float max)
        {
            List<WaveCandidate> candidates = new List<WaveCandidate>();
            if (max <= min) return candidates;
            List<string> exceptions = new List<string> { "Scrapper", "Piraiba", "Panjandrum", "Pandemonium" };
            float segmentWidth = (max - min) / WaveSegmentCount;
            IEnumerable<WorldSpecificationFactionDesign> fullEnemyList = (from t in FactionSpecifications.i.Factions
                                                                          where t.InstanceOfFaction.eController == FactionController.AI_General
                                                                          select t).SelectMany((FactionSpecificationFaction t) => t.Designs.Designs);
            foreach (WorldSpecificationFactionDesign design in fullEnemyList)
            {
                if (design == null) continue;
                if (!design.IsTypeIncludedInAdventure(AdventureModeProgression.AdventuringType)) continue;

                float actualCost = (float)design.GetBlueprintFile().MaterialCost;
                int enemyspawncost = (int)actualCost;
                if (enemyspawncost < 50000 && design.CSI.TopSpeed > 120) continue; // fast fliers be damned
                float chancePenalty = 1f;
                if (enemyspawncost < 100000 && (design.CSI.MeleePower > 4 || (design.CSI.TotalFirepower < 1 && enemyspawncost > 5000)))
                {
                    // nuke or rammer
                    if (!exceptions.Contains(design.Name))
                    {
                        if (enemyspawncost < 25000) continue;
                        if (enemyspawncost < 35000)
                        {
                            enemyspawncost *= 2;
                            chancePenalty *= 0.5f;
                        }
                        else
                        {
                            enemyspawncost *= 2;
                            chancePenalty *= 0.25f;
                        }
                    }
                }
                if (design.BlueprintType == enumBlueprintType.Spacecraft)
                {
                    enemyspawncost *= 2;
                    chancePenalty *= 0.5f;
                }
                if (enemyspawncost <= min || enemyspawncost >= max) continue;

                int segment = Mathf.Clamp(Mathf.FloorToInt((actualCost - min) / segmentWidth), 0, WaveSegmentCount - 1);
                candidates.Add(new WaveCandidate
                {
                    Design = design,
                    ActualCost = actualCost,
                    EffectiveCost = enemyspawncost,
                    ChancePenalty = chancePenalty,
                    Segment = segment
                });
            }
            return candidates;
        }

        private static int GetTargetSegment()
        {
            int targetSegment = WaveSegmentCount / 2;
            if (SpawnWaveMode.lastSpawnSegments != null && SpawnWaveMode.lastSpawnSegments.Count > 0)
            {
                int historyCount = Mathf.Min(SpawnWaveMode.lastSpawnSegments.Count, 3);
                float avgSegment = 0f;
                for (int idx = 0; idx < historyCount; idx++)
                {
                    avgSegment += SpawnWaveMode.lastSpawnSegments[idx];
                }
                avgSegment /= historyCount;
                if (avgSegment < (2f + WaveSegmentOffset)) targetSegment = WaveSegmentCount - 2; // was low, go high
                else if (avgSegment > WaveSegmentCount - (3f + WaveSegmentOffset)) targetSegment = 1; // was high, go low
                else targetSegment = (WaveSegmentCount - 1) - Mathf.RoundToInt(avgSegment); // opposite side
            }
            return targetSegment;
        }

        private static float GetCandidateWeight(WaveCandidate candidate, int targetSegment, float difficultyFactor, bool waveMode)
        {
            float chanceFactor = 1f;
            if (waveMode)
            {
                if (SpawnWaveMode.encounteredEnemies.Contains(candidate.Design.Name))
                {
                    chanceFactor *= 0.1f;
                }
                if (SpawnWaveMode.detectedSubmarine && candidate.Design.BlueprintType == enumBlueprintType.Submarine)
                {
                    chanceFactor *= 10f;
                }
            }
            int distanceToTarget = Mathf.Abs(candidate.Segment - targetSegment);
            float segmentMultiplier = 1f;
            if (distanceToTarget == 0) segmentMultiplier = 4f;
            else if (distanceToTarget == 1) segmentMultiplier = 3f;
            else if (distanceToTarget == 2) segmentMultiplier = 2f;
            else if (distanceToTarget > 2) segmentMultiplier = 3f / distanceToTarget;

            float difficultyBias = 1f;
            if (difficultyFactor < 1f)
            {
                difficultyBias = 1f + (1f - difficultyFactor) * (candidate.Segment / (float)WaveSegmentCount);
            }
            else if (difficultyFactor > 1f)
            {
                difficultyBias = 1f - (difficultyFactor - 1f) * (1f - candidate.Segment / (float)WaveSegmentCount);
                difficultyBias = Mathf.Max(0.5f, difficultyBias);
            }
            return 0.13f * candidate.Design.AdventureModeChance * candidate.ChancePenalty * chanceFactor * difficultyBias * segmentMultiplier;
        }

        private static WaveCandidate PickWeighted(List<WaveCandidate> candidates, int targetSegment, float difficultyFactor, bool waveMode)
        {
            if (candidates.Count == 0) return null;
            double total = 0.0;
            double[] weights = new double[candidates.Count];
            for (int i = 0; i < candidates.Count; i++)
            {
                double w = GetCandidateWeight(candidates[i], targetSegment, difficultyFactor, waveMode);
                if (double.IsNaN(w) || double.IsInfinity(w) || w < 0) w = 0;
                weights[i] = w;
                total += w;
            }
            if (total <= 0)
            {
                return candidates[0];
            }
            double roll = UnityEngine.Random.value * total;
            double cumulative = 0.0;
            for (int i = 0; i < candidates.Count; i++)
            {
                cumulative += weights[i];
                if (roll < cumulative) return candidates[i];
            }
            return candidates[candidates.Count - 1];
        }

        /// <summary>
        /// <summary>
        /// Predetermines the enemies spawned in a kill quota wave. The candidate array (the craft which
        /// might possibly spawn) is evaluated once; the planned enemies are then picked up front with
        /// the usual weighted RNG. The plan is always filled to the requested count: when the candidate
        /// pool is narrower than the quota, entries are picked again (the same enemy can repeat in the
        /// list, but not back-to-back if another craft is available).
        /// </summary>
        public static List<WavePlanEntry> BuildWaveSpawnPlan(float min, float max, int maxCount, out int candidateCount)
        {
            List<WaveCandidate> candidates = BuildWaveCandidates(min, max);
            candidateCount = candidates.Count;
            List<WavePlanEntry> plan = new List<WavePlanEntry>();
            if (candidates.Count == 0 || maxCount <= 0) return plan;

            bool waveMode = ProfileManager.Instance.GetModule<AP_MConfig>().waveMode;
            if (waveMode && ProfileManager.Instance.GetModule<AP_MConfig>().testDistribution)
            {
                LogDistributionTest(candidates, min, max);
            }

            float difficultyFactor = SpawnWaveMode.getDifficultyFactor();
            if (SpawnWaveMode.lastSpawnSegments == null) SpawnWaveMode.lastSpawnSegments = new List<int>();

            List<WaveCandidate> remaining = new List<WaveCandidate>(candidates);
            for (int i = 0; i < maxCount; i++)
            {
                if (remaining.Count == 0)
                {
                    // Candidate pool narrower than the quota: refill it (repeats allowed) but avoid
                    // picking the same enemy twice in a row while another option exists.
                    remaining = new List<WaveCandidate>(candidates);
                    if (remaining.Count > 1 && plan.Count > 0)
                    {
                        string lastName = plan[plan.Count - 1].Design?.Name;
                        List<WaveCandidate> filtered = remaining.Where(c => c.Design == null || c.Design.Name != lastName).ToList();
                        if (filtered.Count > 0) remaining = filtered;
                    }
                }
                int targetSegment = GetTargetSegment();
                WaveCandidate pick = PickWeighted(remaining, targetSegment, difficultyFactor, waveMode);
                if (pick == null) break;
                plan.Add(new WavePlanEntry { Design = pick.Design, Cost = pick.ActualCost });
                remaining.Remove(pick);
                SpawnWaveMode.lastSpawnSegments.Insert(0, pick.Segment);
                if (SpawnWaveMode.lastSpawnSegments.Count > 5)
                {
                    SpawnWaveMode.lastSpawnSegments.RemoveAt(SpawnWaveMode.lastSpawnSegments.Count - 1);
                }
                if (waveMode)
                {
                    SpawnWaveMode.encounteredEnemies.Add(pick.Design.Name);
                }
            }
            AdvLogger.LogInfo($"[AdventurePatch UTILS] Predetermined {plan.Count} wave enemies from {candidates.Count} candidate craft (requested {maxCount}).");
            return plan;
        }

        private static void LogDistributionTest(List<WaveCandidate> candidates, float min, float max)
        {
            try
            {
                int[] segmentCounts = new int[WaveSegmentCount];
                Dictionary<string, int> nameCounts = new Dictionary<string, int>();
                List<WaveCandidate> pool = new List<WaveCandidate>(candidates);
                List<int> history = new List<int>();
                float difficultyFactor = SpawnWaveMode.getDifficultyFactor();
                bool waveMode = ProfileManager.Instance.GetModule<AP_MConfig>().waveMode;
                int picks = 0;
                for (int i = 0; i < 1000; i++)
                {
                    int targetSegment = history.Count > 0
                        ? ((WaveSegmentCount - 1) - history[0])
                        : WaveSegmentCount / 2;
                    WaveCandidate pick = PickWeighted(pool, targetSegment, difficultyFactor, waveMode);
                    if (pick == null) break;
                    picks++;
                    segmentCounts[pick.Segment]++;
                    string name = pick.Design.Name ?? "?";
                    nameCounts[name] = nameCounts.TryGetValue(name, out int c) ? c + 1 : 1;
                    history.Insert(0, pick.Segment);
                    if (history.Count > 3) history.RemoveAt(history.Count - 1);
                }
                AdvLogger.LogInfo($"[AdventurePatch UTILS] TEST distribution: {picks} simulated picks from {candidates.Count} candidates in {min:F0}..{max:F0}");
                for (int i = 0; i < WaveSegmentCount; i++)
                {
                    AdvLogger.LogInfo($"[AdventurePatch UTILS] TEST segment {i}: {segmentCounts[i]} ({(picks > 0 ? segmentCounts[i] * 100f / picks : 0f):F1}%)");
                }
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch UTILS] Distribution test failed: {ex.Message}");
            }
        }

        private static bool CanSpawnWithinLimits()
        {
            uint enemycount = 0;
            float enemyvolume = 0f;
            for (int i = 0; i < StaticConstructablesManager.Constructables.Count; i++)
            {
                MainConstruct mainConstruct = StaticConstructablesManager.Constructables[i];
                if (mainConstruct != null && mainConstruct.GetTeam() != GAME_STATE.MyTeam)
                {
                    enemycount++;
                    enemyvolume += mainConstruct.AllBasics.VolumeAliveUsed;
                }
            }
            var config = ProfileManager.Instance.GetModule<AP_MConfig>();
            return enemycount < config.MaxEnemyCount && enemyvolume < config.MaxEnemyVolume;
        }

        /// <summary>
        /// Spawns one enemy whose blueprint cost lies within the given range by selecting a candidate
        /// live (used by survive mode). Returns true when a spawn was issued.
        /// </summary>
        public static bool SpawnEnemyCostRange(float min, float max)
        {
            if (!CanSpawnWithinLimits()) return false;
            var config = ProfileManager.Instance.GetModule<AP_MConfig>();
            if (config.waveMode && SpawnWaveMode.detectedSubmarine)
            {
                min *= 1.3f;
                max *= 1.3f;
                AdvLogger.LogInfo("[AdventurePatch UTILS] increased min/max cost by 30% because the player uses submarines ");
            }
            List<WaveCandidate> candidates = BuildWaveCandidates(min, max);
            if (candidates.Count == 0)
            {
                AdvLogger.LogInfo("[AdventurePatch UTILS] no candidate craft in the current cost range.");
                return false;
            }
            if (SpawnWaveMode.lastSpawnSegments == null) SpawnWaveMode.lastSpawnSegments = new List<int>();
            int targetSegment = GetTargetSegment();
            WaveCandidate pick = PickWeighted(candidates, targetSegment, SpawnWaveMode.getDifficultyFactor(), config.waveMode);
            if (pick == null) return false;
            SpawnWaveMode.lastSpawnSegments.Insert(0, pick.Segment);
            if (SpawnWaveMode.lastSpawnSegments.Count > 5)
            {
                SpawnWaveMode.lastSpawnSegments.RemoveAt(SpawnWaveMode.lastSpawnSegments.Count - 1);
            }
            if (config.waveMode)
            {
                SpawnWaveMode.encounteredEnemies.Add(pick.Design.Name);
            }
            return SpawnEnemyDesign(pick.Design, min, max);
        }

        /// <summary>Issues the spawn for an already selected design (used by the wave plan and live selection).</summary>
        public static bool SpawnEnemyDesign(WorldSpecificationFactionDesign design, float min, float max)
        {
            if (design == null) return false;
            if (!CanSpawnWithinLimits())
            {
                AdvLogger.LogInfo("[AdventurePatch UTILS] spawn blocked by enemy count or volume limit.");
                return false;
            }
            try
            {
                var config = ProfileManager.Instance.GetModule<AP_MConfig>();
                ObjectId Faction = design.Id.FactionId;
                if (config.waveMode)
                {
                    if (SpawnWaveMode.factionToSpawn == null)
                    {
                        SpawnWaveMode.factionToSpawn = design.Id.FactionId;
                    }
                    else
                    {
                        Faction = SpawnWaveMode.factionToSpawn;
                    }
                }
                AdvLogger.LogInfo($"[AdventurePatch UTILS] An enemy has been selected. the cost is: {design.GetBlueprintFile().MaterialCost:F2} with min: {min:F2} and max: {max:F2}.");
                float bonusDistance = config.SpawnBonusDistance;
                float minimumSpawnRange = config.MinimumSpawnrange;
                float spawnrange = Mathf.Max(design.DesiredEngagementRange + bonusDistance, minimumSpawnRange);
                Quaternion r = InstanceSpecification.i.Adventure.PrimaryForce.C.myTransform.rotation;
                r = Angles.RemoveRollAndPitch(r);
                int enemies = GetEnemyCount();
                int multiplier = Math.Max(10 + enemies * 5, 20);
                if (design.CSI.TopSpeed * multiplier > spawnrange)
                {
                    spawnrange = design.CSI.TopSpeed * multiplier * 1.5f;
                    spawnrange = Math.Min(spawnrange, 4000);
                    AdvLogger.LogInfo($"[AdventurePatch UTILS] A fast craft has been shifted back, to allow the player some more breathing room. new spawnrange: {spawnrange}");
                }
                if (config.waveMode)
                {
                    SpawnWaveMode.NotifyEnemySpawnRange(spawnrange);
                }
                Vector3d spawnPosition = FindAPointInFrontOfPrimaryForce(spawnrange, out r);
                spawnPosition.y = (double)design.GetRandomSpawnPointOffset().y;
                if (AdventureModeProgression.AdventuringType == AdventureType.Land)
                {
                    spawnPosition.y += (double)StaticTerrainAltitude.AltitudeForUniversalPosition(spawnPosition);
                    AdvLogger.LogInfo("[AdventurePatch UTILS] Land adventure height offset applied. ");
                }
                SpawnInstructions spawnInstructions = SpawnInstructions.IgnoreDamage | SpawnInstructions.Creative;
                AdvLogger.LogInfo($"[AdventurePatch UTILS] issuing spawnrequest. factiondesignid: ({design.Id}), factionid: ({design.Id.FactionId}), instancename:{design.Id.FactionId.FactionInst().FactionSpec.Name}");
                if (Net.IsConnected)
                {
                    SpawnRequest spawnRequest = SpawnRequest.CreatePlanetRequest(
                        design.Id,
                        spawnPosition,
                        r,
                        Faction,
                        SpawnInstructions.None);
                    spawnRequest.SpawningInstructions = spawnInstructions;
                    spawnRequest.SetSilent(true);
                    SpawnRequestManager.Instance.NewSpawnRequest(spawnRequest);
                }
                else
                {
                    LoadHelper.SpawnAndInitialiseResourcesBlueprint(
                        design.Id,
                        spawnPosition,
                        r,
                        Faction,
                        new NetworkIdentityId(),
                        spawnInstructions,
                        null,
                        null);
                }
                return true;
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch UTILS] SpawnEnemyDesign failed: {ex.Message}");
                return false;
            }
        }
    }
}
