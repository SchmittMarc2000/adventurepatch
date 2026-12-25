using Assets.Scripts;
using BrilliantSkies.Core;
using BrilliantSkies.Core.Help;
using BrilliantSkies.Core.Id;
using BrilliantSkies.Core.Logger;
using BrilliantSkies.Core.Networking;
using BrilliantSkies.Core.Timing;
using BrilliantSkies.Core.Types;
using BrilliantSkies.FromTheDepths.Planets;
using BrilliantSkies.Ftd.Constructs;
using BrilliantSkies.Ftd.Constructs.Modules.All.FireDamage;
using BrilliantSkies.Ftd.DamageLogging;
using BrilliantSkies.Ftd.DamageModels;
using BrilliantSkies.Ftd.Planets;
using BrilliantSkies.Ftd.Planets.Factions;
using BrilliantSkies.Ftd.Planets.Instances;
using BrilliantSkies.Ftd.Terrain;
using BrilliantSkies.PlayerProfiles;
using BrilliantSkies.Ui.Special.InfoStore;
using HarmonyLib;
using NetInfrastructure;
using System;
using System.Linq;
using System.Reflection;

namespace AdventurePatch
{
    /// <summary>
    /// Reliable combat detection for the wave-mode kill quota timeout. Every damage application in the
    /// game (any weapon/damage type, any construct, any team, collisions, fire, explosions) goes through
    /// Block.ApplyDamage(IDamageDescription, float), so a postfix there marks combat as active.
    /// </summary>
    public static class CombatTracking
    {
        private static bool _patched;

        /// <summary>Hooks Block.ApplyDamage(IDamageDescription, float) on the given Harmony instance.</summary>
        public static void Patch(Harmony harmony)
        {
            if (_patched) return;
            try
            {
                MethodInfo target = typeof(Block)
                    .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .FirstOrDefault(m => m.Name == "ApplyDamage"
                                         && m.GetParameters().Length == 2
                                         && m.GetParameters()[1].ParameterType == typeof(float));
                if (target == null)
                {
                    AdvLogger.LogInfo("[AdventurePatch] CombatTracking: Block.ApplyDamage(IDamageDescription, float) not found.");
                    return;
                }
                harmony.Patch(target, postfix: new HarmonyMethod(typeof(CombatTracking), nameof(OnBlockDamaged)));
                _patched = true;
                AdvLogger.LogInfo("[AdventurePatch] CombatTracking hooked Block.ApplyDamage for wave-mode combat detection.");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] CombatTracking patch failed: {ex.Message}");
            }
        }

        private static FieldInfo _constructDamageLoggerForceField;

        // May be invoked from extra threads (Block.ApplyDamage is callable from them).
        public static void OnBlockDamaged(Block __instance, IDamageDescription __0)
        {
            SpawnWaveMode.NotifyCombatDamage();
            try
            {
                IDamageLogger logger = __0 != null ? __0.DamageLogger : null;
                if (logger == null) return;
                MainConstruct attacker = ResolveAttackerConstruct(logger);
                if (attacker == null) return;
                // Friendly fire / self damage does not count as dealing damage to the enemy.
                MainConstruct target = null;
                if (__instance != null)
                {
                    try { target = __instance.MainConstruct as MainConstruct; } catch { }
                    if (target == null)
                    {
                        try { target = __instance.GetConstructable() as MainConstruct; } catch { }
                    }
                }
                if (target != null && target.GetTeam() == GAME_STATE.MyTeam) return;
                SpawnWaveMode.NotifyPlayerDamageDealt(attacker);
            }
            catch
            {
                // Failure tracking must never break damage processing.
            }
        }

        private static MainConstruct ResolveAttackerConstruct(IDamageLogger logger)
        {
            for (int depth = 0; depth < 8 && logger != null; depth++)
            {
                try
                {
                    if (logger.GetType().Name == "ConstructDamageLogger")
                    {
                        if (_constructDamageLoggerForceField == null)
                        {
                            _constructDamageLoggerForceField = logger.GetType().GetField("_force", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                        }
                        object forceObject = _constructDamageLoggerForceField?.GetValue(logger);
                        Force force = forceObject as Force;
                        if (force != null && force.C != null) return force.C;
                        MainConstruct direct = forceObject as MainConstruct;
                        if (direct != null) return direct;
                    }
                    IDamageLogger next = logger.BaseLogger;
                    if (next == null || ReferenceEquals(next, logger)) break;
                    logger = next;
                }
                catch
                {
                    break;
                }
            }
            return null;
        }
    }
}
