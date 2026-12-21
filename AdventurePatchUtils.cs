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
        // Multiple player craft are weaker than a single craft of the same total cost (each needs its
        // own weapons, armour, ...), so the effective team cost is reduced for each additional craft.
        // The reduction is weighted by how similar the craft costs are: at equal cost each additional
        // craft gives a deduction scaled by the normalized Shannon entropy of the cost shares. A fleet
        // dominated by one large craft (e.g. 80/10/6/4%) gets a lower reduction than 4x25%.
        private const float MultipleCraftCostFactorPerExtraCraft = 0.85f;
        private const float MultipleCraftCostReductionFloor = 0.6f;

        /// <summary>Effective team cost after the similarity-weighted multiple-craft reduction.</summary>
        public static float GetEffectiveTeamCost(IList<float> craftCosts)
        {
            if (craftCosts == null || craftCosts.Count == 0) return 0f;
            int craftCount = craftCosts.Count;
            float rawCost = 0f;
            for (int i = 0; i < craftCount; i++)
            {
                if (craftCosts[i] > 0f) rawCost += craftCosts[i];
            }
            if (craftCount <= 1 || rawCost <= 0f) return rawCost;

            // Normalized entropy of the cost shares: 1 when all craft cost the same, lower when the
            // fleet is dominated by one (or a few) expensive craft.
            double entropy = 0.0;
            int positiveCount = 0;
            for (int i = 0; i < craftCount; i++)
            {
                float cost = craftCosts[i];
                if (cost <= 0f) continue;
                positiveCount++;
                double share = cost / rawCost;
                entropy -= share * Math.Log(share);
            }
            double maxEntropy = positiveCount > 1 ? Math.Log(positiveCount) : 0.0;
            double similarity = maxEntropy > 0.0 ? entropy / maxEntropy : 1.0;
            similarity = Math.Min(1.0, Math.Max(0.0, similarity));

            float equalCostFactor = (float)Math.Pow(MultipleCraftCostFactorPerExtraCraft, craftCount - 1);
            equalCostFactor = Math.Max(MultipleCraftCostReductionFloor, equalCostFactor);
            float reduction = (1f - equalCostFactor) * (float)similarity;
            return rawCost * (1f - reduction);
        }

        /// <summary>
        /// Sums up the alive material cost of every player craft and applies the multiple-craft
        /// reduction. Returns the effective team cost; rawCost and craftCount are provided separately.
        /// </summary>
        public static float CalculatePlayerTeamCost(out int craftCount, out float rawCost)
        {
            float materialCost = 0f;
            List<float> craftCosts = new List<float>();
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
                float cost = force.Source.GetResourceCost(ValueQueryType.AliveSub).Material;
                craftCosts.Add(cost);
                materialCost += cost;
            }
            craftCount = craftCosts.Count;
            rawCost = materialCost;
            return GetEffectiveTeamCost(craftCosts);
        }

        public static int CalculatePlayerTeamCost()
        {
            return (int)CalculatePlayerTeamCost(out _, out _);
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
            public int Segment;
        }

        private const int WaveSegmentCount = 8;
        // First-order Markov transition matrix over the 8 cost segments: SegmentTransition[prev, next].
        // Symmetric and doubly stochastic (uniform stationary distribution -> every segment is equally
        // likely over time), with affinity to segments on the opposite side of the range:
        // generated from A(i,j) = exp(-((i+j-7)^2)/(2*2.4^2)) + 0.08 and Sinkhorn-balanced.
        private static readonly float[,] SegmentTransition =
        {
            { 0.0271f, 0.0299f, 0.0422f, 0.0682f, 0.1114f, 0.1708f, 0.2403f, 0.3101f },
            { 0.0299f, 0.0393f, 0.0600f, 0.0935f, 0.1368f, 0.1817f, 0.2185f, 0.2403f },
            { 0.0422f, 0.0600f, 0.0883f, 0.1233f, 0.1562f, 0.1774f, 0.1817f, 0.1708f },
            { 0.0682f, 0.0935f, 0.1233f, 0.1490f, 0.1615f, 0.1562f, 0.1368f, 0.1114f },
            { 0.1114f, 0.1368f, 0.1562f, 0.1615f, 0.1490f, 0.1233f, 0.0935f, 0.0682f },
            { 0.1708f, 0.1817f, 0.1774f, 0.1562f, 0.1233f, 0.0883f, 0.0600f, 0.0422f },
            { 0.2403f, 0.2185f, 0.1817f, 0.1368f, 0.0935f, 0.0600f, 0.0393f, 0.0299f },
            { 0.3101f, 0.2403f, 0.1708f, 0.1114f, 0.0682f, 0.0422f, 0.0299f, 0.0271f }
        };

        private static readonly string[] WaveSpawnPenaltyExceptions = { "Scrapper", "Piraiba", "Panjandrum", "Pandemonium" };

        private static bool IsFastFlierDesign(WorldSpecificationFactionDesign design, int blueprintCost)
        {
            return blueprintCost < 50000 && design.CSI.TopSpeed > 120;
        }

        private static bool IsNukeOrRammerDesign(WorldSpecificationFactionDesign design, int blueprintCost)
        {
            if (blueprintCost >= 100000) return false;
            if (design.CSI.MeleePower <= 4 && !(design.CSI.TotalFirepower < 1 && blueprintCost > 5000)) return false;
            return Array.IndexOf(WaveSpawnPenaltyExceptions, design.Name) < 0;
        }

        private static bool IsSpacecraftDesign(WorldSpecificationFactionDesign design)
        {
            return design.BlueprintType == enumBlueprintType.Spacecraft;
        }

        /// <summary>
        /// Designs the legacy selection nerfs applied to nukes, rammers, fast fliers and spacecraft.
        /// With the "spawn dangerous enemies twice as far away" flag enabled these are selected normally
        /// and spawned at twice the normal distance instead.
        /// </summary>
        private static bool IsDangerousWaveSpawnDesign(WorldSpecificationFactionDesign design, int blueprintCost)
        {
            return IsFastFlierDesign(design, blueprintCost)
                || IsNukeOrRammerDesign(design, blueprintCost)
                || IsSpacecraftDesign(design);
        }

        /// <summary>
        /// Evaluates which craft might possibly spawn for the given cost range and returns them as an
        /// array. The count of this array is also the ceiling for the number of enemies a wave can plan.
        /// </summary>
        public static List<WaveCandidate> BuildWaveCandidates(float min, float max)
        {
            List<WaveCandidate> candidates = new List<WaveCandidate>();
            if (max <= min) return candidates;
            var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
            bool dangerousEnemiesFar = config != null && config.spawnDangerousEnemiesFar;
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
                float chancePenalty = 1f;
                if (!dangerousEnemiesFar)
                {
                    if (enemyspawncost < 50000 && design.CSI.TopSpeed > 120) continue; // fast fliers be damned
                    if (enemyspawncost < 100000 && (design.CSI.MeleePower > 4 || (design.CSI.TotalFirepower < 1 && enemyspawncost > 5000)))
                    {
                        // nuke or rammer
                        if (Array.IndexOf(WaveSpawnPenaltyExceptions, design.Name) < 0)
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

        /// <summary>Segment of the most recently picked enemy (-1 when there is no history yet).</summary>
        private static int GetPreviousSegment()
        {
            if (SpawnWaveMode.lastSpawnSegments != null && SpawnWaveMode.lastSpawnSegments.Count > 0)
            {
                return Mathf.Clamp(SpawnWaveMode.lastSpawnSegments[0], 0, WaveSegmentCount - 1);
            }
            return -1;
        }

        private static float GetCandidateWeight(WaveCandidate candidate, int previousSegment, float difficultyFactor, bool waveMode)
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
            // Markov transition weight from the previously picked segment to this candidate's segment.
            float transitionWeight = previousSegment >= 0
                ? SegmentTransition[previousSegment, candidate.Segment]
                : 1f;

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
            return 0.13f * candidate.Design.AdventureModeChance * candidate.ChancePenalty * chanceFactor * difficultyBias * transitionWeight;
        }

        private static WaveCandidate PickWeighted(List<WaveCandidate> candidates, int previousSegment, float difficultyFactor, bool waveMode)
        {
            if (candidates.Count == 0) return null;
            double total = 0.0;
            double[] weights = new double[candidates.Count];
            for (int i = 0; i < candidates.Count; i++)
            {
                double w = GetCandidateWeight(candidates[i], previousSegment, difficultyFactor, waveMode);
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
                int previousSegment = GetPreviousSegment();
                WaveCandidate pick = PickWeighted(remaining, previousSegment, difficultyFactor, waveMode);
                if (pick == null) break;
                plan.Add(new WavePlanEntry { Design = pick.Design, Cost = pick.ActualCost, Segment = pick.Segment });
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
            AdvLogger.LogInfo("[AdventurePatch UTILS] Assembling spawn queue:");
            for (int i = 0; i < plan.Count; i++)
            {
                WavePlanEntry entry = plan[i];
                string designName = entry.Design != null && !string.IsNullOrEmpty(entry.Design.Name) ? entry.Design.Name : "?";
                AdvLogger.LogInfo($"[AdventurePatch UTILS] {i + 1}. bucket {entry.Segment + 1} {designName}");
            }
            return plan;
        }

        private static void LogDistributionTest(List<WaveCandidate> candidates, float min, float max)
        {
            try
            {
                int[] segmentCounts = new int[WaveSegmentCount];
                Dictionary<string, int> nameCounts = new Dictionary<string, int>();
                List<WaveCandidate> pool = new List<WaveCandidate>(candidates);
                float difficultyFactor = SpawnWaveMode.getDifficultyFactor();
                bool waveMode = ProfileManager.Instance.GetModule<AP_MConfig>().waveMode;
                int picks = 0;
                int previousSegment = -1;
                for (int i = 0; i < 25000; i++)
                {
                    WaveCandidate pick = PickWeighted(pool, previousSegment, difficultyFactor, waveMode);
                    if (pick == null) break;
                    picks++;
                    segmentCounts[pick.Segment]++;
                    string name = pick.Design.Name ?? "?";
                    nameCounts[name] = nameCounts.TryGetValue(name, out int c) ? c + 1 : 1;
                    previousSegment = pick.Segment;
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
            int previousSegment = GetPreviousSegment();
            WaveCandidate pick = PickWeighted(candidates, previousSegment, SpawnWaveMode.getDifficultyFactor(), config.waveMode);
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
                if (config.spawnDangerousEnemiesFar)
                {
                    int blueprintCost = (int)design.GetBlueprintFile().MaterialCost;
                    if (IsDangerousWaveSpawnDesign(design, blueprintCost))
                    {
                        spawnrange *= 2f;
                        AdvLogger.LogInfo($"[AdventurePatch UTILS] Dangerous enemy '{design.Name}' spawns twice as far away. new spawnrange: {spawnrange}");
                    }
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
                SpawnWaveMode.NotifyEnemySpawnedCost((float)design.GetBlueprintFile().MaterialCost);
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
