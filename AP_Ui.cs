using AdventurePatch;
using BrilliantSkies.Core;
using BrilliantSkies.Core.Logger;
using BrilliantSkies.Core.Networking;
using BrilliantSkies.Core.Timing;
using BrilliantSkies.Core.Types;
using BrilliantSkies.Core.UiSounds;
using BrilliantSkies.Core.Units;
using BrilliantSkies.Ftd.Autosave;
using BrilliantSkies.Ftd.Constructs.Modules.All.FireDamage;
using BrilliantSkies.Ftd.Multiplayer.NetworkCommunication;
using BrilliantSkies.Ftd.Planets;
using BrilliantSkies.Ftd.Planets.Instances;
using BrilliantSkies.Ftd.Planets.LoadingAndSaving;
using BrilliantSkies.Localisation;
using BrilliantSkies.PlayerProfiles;
using BrilliantSkies.PlayerProfiles._Modules._KeyMapping;
using BrilliantSkies.Ui.Consoles;
using BrilliantSkies.Ui.Consoles.Builders;
using BrilliantSkies.Ui.Consoles.Examples;
using BrilliantSkies.Ui.Consoles.Getters;
using BrilliantSkies.Ui.Consoles.Interpretters;
using BrilliantSkies.Ui.Consoles.Interpretters.Simple;
using BrilliantSkies.Ui.Consoles.Interpretters.Subjective;
using BrilliantSkies.Ui.Consoles.Interpretters.Subjective.Buttons;
using BrilliantSkies.Ui.Consoles.Interpretters.Subjective.Choices;
using BrilliantSkies.Ui.Consoles.Interpretters.Subjective.Numbers;
using BrilliantSkies.Ui.Consoles.Segments;
using BrilliantSkies.Ui.Consoles.Styles;
using BrilliantSkies.Ui.Examples.CampaignLaunching;
using BrilliantSkies.Ui.Examples.Credits;
using BrilliantSkies.Ui.Examples.OptionsMenu;
using BrilliantSkies.Ui.Layouts.DropDowns;
using BrilliantSkies.Ui.StyleEditing;
using BrilliantSkies.Ui.Tips;
using HarmonyLib;
using JetBrains.Annotations;
using NetInfrastructure;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Ui.Consoles.Examples;
using Ui.Displayer.Types.Examples;
using UnityEngine;

namespace AdventurePatch
{
    [HarmonyPatch(typeof(GameEvents), "__Update")]
    public static class GameEventsUpdatePatch
    {
        [HarmonyPostfix]
        static void Postfix()
        {
            // Check for rebinding input if UI is active
            if (AP_Ui.Instance != null)
            {
                AP_Ui.Instance.CheckRebinding();
            }
        }
    }

    public class AP_Ui : SuperScreen<AP_MConfig>
    {
        public AP_Ui(ConsoleWindow window, AP_MConfig config) : base(window, config)
        {
            Instance = this;
        }
        public static AP_Ui Instance { get; private set; }
        public static void PerformAdventureWarp(string gatetype = "alone", int difficultyoffset = 0)
        {
            if (!InstanceSpecification.i.Header.IsAdventure)
            {
                AdvLogger.LogInfo("AdventureWarp called in non-adventure mode, aborting warp.");
                return;
            }
            if (Net.IsClient) return;

            WarpGateType gateType;
            switch (gatetype)
            {
                case "alone": gateType = WarpGateType.Alone; break;
                case "easier": gateType = WarpGateType.Easier; break;
                case "harder": gateType = WarpGateType.Harder; break;
                default:
                    AdvLogger.LogInfo("Invalid warp gate type specified: " + gatetype);
                    return;
            }

            Vector3d position = InstanceSpecification.i.Adventure.PrimaryForceUniversePosition;
            if (Net.IsServer)
            {
                InstantComs.GetSingleton().SendRpc(new RpcRequest(delegate (INetworkIdentity n)
                {
                    ServerOutgoingRpcs.ChangeWarpPlane(n, gateType, position);
                }));
            }
            AdventureModeProgression.Common_DoWarp(gateType, position);
        }

        public static void spawnResourceZone()
        {
            if (InstanceSpecification.i.Header.IsAdventure)
            {
                AdvLogger.LogInfo("[Adventurepatch] Spawning a resource zone via harmony access tools.");
                Vector3d position = InstanceSpecification.i.Adventure.PrimaryForceUniversePosition;
                var spawnAnRzMethod = typeof(AdventureModeProgression).GetMethod(
                    "SpawnAnRz",
                    BindingFlags.NonPublic | BindingFlags.Static
                );

                spawnAnRzMethod?.Invoke(null, null); // no parameters
;
            }
            else
            {
                AdvLogger.LogInfo("Attempted to spawn resource zone outside of adventure mode.");
            }
        }

        internal static void DestroyAllEnemiesLocal()
        {
            int vehiclecount = StaticConstructablesManager.Constructables.Count;
            for (int i = 0; i < vehiclecount; i++)
            {
                bool flag4 = StaticConstructablesManager.Constructables[i].GetTeam() != GAME_STATE.MyTeam;
                if (flag4)
                {
                    StaticConstructablesManager.Constructables[i].DestroyCompletely(DestroyReason.Wiped, true);
                    i--;
                    vehiclecount--;
                }
            }
        }

        internal static void SpawnEnemyLocal()
        {
            AdventureModeProgression.SpawnAForce();
        }

        private bool _isRebinding = false;
        private string _rebindingAction = "";

        private void StartRebinding(string action)
        {
            _isRebinding = true;
            _rebindingAction = action;
        }

        public void CheckRebinding()
        {
            if (!_isRebinding) return;

            // Check for any key press
            foreach (KeyCode key in Enum.GetValues(typeof(KeyCode)))
            {
                if (InputWrapper.GetKeyDown(key))
                {
                    var config = ProfileManager.Instance.GetModule<AP_MConfig>();

                    if (_rebindingAction == "StartWave")
                    {
                        config.StartWaveKey = key;
                    }
                    else if (_rebindingAction == "StopWave")
                    {
                        config.StopWaveKey = key;
                    }

                    _isRebinding = false;
                    _rebindingAction = "";

                    TriggerScreenRebuild();
                    break;
                }
            }
        }

        public override Content Name => new Content("AdventurePatch", new ToolTip("Options for the AdventurePatch mod."));
        public override void Build()
        {
            AdvLogger.LogInfo("Building Adventurepatch options screen");
            AP_MConfig config = _focus;

            // Status ribbon: mod version + which players are in the session and whether their mod matches
            ScreenSegmentTable statusRibbon = CreateTableSegment(1, 2);
            statusRibbon.SqueezeTable = false;
            statusRibbon.NameWhereApplicable = "AdventurePatch Status";
            statusRibbon.SpaceBelow = 20f;
            statusRibbon.BackgroundStyleWhereApplicable = ConsoleStyles.Instance.Styles.Segments.OptionalSegmentDarkBackgroundWithHeader.Style;
            statusRibbon.AddInterpretter(new SubjectiveDisplay<AP_MConfig>(
                config,
                M.m((AP_MConfig I) => AP_SyncRpc.GetRibbonText())));

            AP_SettingsSections.BuildModeSelection(this, config, true, "Mode Selection");
            AP_SettingsSections.BuildQolSettings(this, config, "QOL Settings");
            AP_SettingsSections.BuildWaveSettings(this, config, waveTable =>
            {
                waveTable.AddInterpretter(SubjectiveButton<AP_MConfig>.Quick(config, "Load Craft (pay materials)", new ToolTip("Pick a blueprint to spawn as a new allied craft. Payment is automatic: commodities if they cover the cost, otherwise stocked material in allied craft. Unaffordable blueprints are greyed out and cannot be selected."), (AP_MConfig I) => AP_SettingsSections.OpenLoadCraftPicker()));
                waveTable.AddInterpretter(SubjectiveButton<AP_MConfig>.Quick(config, "Repair All Allied Craft", new ToolTip("Repairs and reloads all allied craft using materials."), (AP_MConfig I) => AP_SyncRpc.TriggerActivation(AP_Activation.WaveRepair)));
                waveTable.AddInterpretter(SubjectiveButton<AP_MConfig>.Quick(config, "Stop Current wave", new ToolTip("Stops the current wave without handing out rewards."), (AP_MConfig I) => AP_SyncRpc.TriggerActivation(AP_Activation.WaveStop)));
                waveTable.AddInterpretter(SubjectiveButton<AP_MConfig>.Quick(config,
                    $"Rebind Start Wave ({ProfileManager.Instance.GetModule<AP_MConfig>().StartWaveKey.ToString()})",
                    new ToolTip("Click, then press a key to rebind Start Wave."),
                    (AP_MConfig I) => StartRebinding("StartWave")));
                waveTable.AddInterpretter(SubjectiveButton<AP_MConfig>.Quick(config,
                    $"Rebind Stop Wave ({ProfileManager.Instance.GetModule<AP_MConfig>().StopWaveKey.ToString()})",
                    new ToolTip("Click, then press a key to rebind Stop Wave."),
                    (AP_MConfig I) => StartRebinding("StopWave")));
                waveTable.AddInterpretter(new SubjectiveDisplay<AP_MConfig>(
                    config,
                    M.m((AP_MConfig I) => _isRebinding ? $"Press any key for {_rebindingAction}..." : "")));
            });
            AP_SettingsSections.BuildResourceZoneSettings(this, config);
            AP_SettingsSections.BuildChallengeSettings(this, config);
            AP_SettingsSections.BuildEnemySettings(this, config);
            AP_SettingsSections.BuildAdventureOverrides(this, config);

            // Multiplayer Sync Section
            ScreenSegmentTable mpSyncSection = CreateTableSegment(3, 15);
            mpSyncSection.SqueezeTable = false;
            mpSyncSection.NameWhereApplicable = "Multiplayer Sync";
            mpSyncSection.SpaceBelow = 40f;
            mpSyncSection.BackgroundStyleWhereApplicable = ConsoleStyles.Instance.Styles.Segments.OptionalSegmentDarkBackgroundWithHeader.Style;
            mpSyncSection.SetConditionalDisplay(() => !Net.IsClient);

            mpSyncSection.AddInterpretter(new SubjectiveDisplay<AP_MConfig>(
                config,
                M.m((AP_MConfig I) => Net.IsConnected
                    ? $"Players running AdventurePatch: {AP_SyncRpc.ModdedPlayerCount} | Child lock: {(I.childLock ? "on" : "off")}"
                    : "Settings are sent automatically when players join your game.")));

            mpSyncSection.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Child lock (players cannot change settings)",
                "Blocks other modded players from changing your settings; their changes are reverted. Off: they can change settings for everyone.",
                (AP_MConfig I, bool b) =>
                {
                    I.childLock = b;
                    AP_SyncRpc.SendSettingsToClients();
                },
                (AP_MConfig I) => I.childLock));

            mpSyncSection.AddInterpretter(SubjectiveButton<AP_MConfig>.Quick(config,
                "Send settings to other players",
                new ToolTip("Sends your mod settings to all players. Vanilla players are unaffected."),
                (AP_MConfig I) => AP_SyncRpc.SendSettingsToClients()));

            mpSyncSection.AddInterpretter(SubjectiveButton<AP_MConfig>.Quick(config,
                "Send game constants to other players",
                new ToolTip("Sends this game's GameConstants (detection ranges, conversions, ...) to modded players."),
                (AP_MConfig I) => AP_SyncRpc.SendGameConstantsToClients()));

            // Debugging section
            ScreenSegmentTable sandBoxSettings = CreateTableSegment(3, 15);
            sandBoxSettings.SqueezeTable = false;
            sandBoxSettings.NameWhereApplicable = "Debugging Section";
            sandBoxSettings.SpaceBelow = 40f;
            sandBoxSettings.BackgroundStyleWhereApplicable = ConsoleStyles.Instance.Styles.Segments.OptionalSegmentDarkBackgroundWithHeader.Style;
            sandBoxSettings.SetConditionalDisplay(() => config.AllowSandboxing && !Net.IsClient);

            sandBoxSettings.AddInterpretter(SubjectiveButton<AP_MConfig>.Quick(config, "Enter a Blue Portal", new ToolTip("This button will send you through a Blue Portal."), (AP_MConfig I) => AP_SyncRpc.TriggerActivation(AP_Activation.PortalBlue)));
            sandBoxSettings.AddInterpretter(SubjectiveButton<AP_MConfig>.Quick(config, "Enter a Green Portal", new ToolTip("This button will send you through a Green Portal."), (AP_MConfig I) => AP_SyncRpc.TriggerActivation(AP_Activation.PortalGreen)));
            sandBoxSettings.AddInterpretter(SubjectiveButton<AP_MConfig>.Quick(config, "Enter a Red Portal", new ToolTip("This button will send you through a Red Portal."), (AP_MConfig I) => AP_SyncRpc.TriggerActivation(AP_Activation.PortalRed)));
            sandBoxSettings.AddInterpretter(SubjectiveButton<AP_MConfig>.Quick(config, "Spawn a Resource Zone", new ToolTip("Spawns a resource zone."), (AP_MConfig I) => AP_SyncRpc.TriggerActivation(AP_Activation.SpawnResourceZone)));
            sandBoxSettings.AddInterpretter(SubjectiveButton<AP_MConfig>.Quick(config, "Spawn an Enemy", new ToolTip("Instantly spawns an enemy."), (AP_MConfig I) => AP_SyncRpc.TriggerActivation(AP_Activation.SpawnEnemy)));
            sandBoxSettings.AddInterpretter(SubjectiveButton<AP_MConfig>.Quick(config, "Destroy All Enemies", new ToolTip("Instantly removes all enemies."), (AP_MConfig I) => AP_SyncRpc.TriggerActivation(AP_Activation.DestroyAllEnemies)));
            sandBoxSettings.AddInterpretter(SubjectiveButton<AP_MConfig>.Quick(config, "Repair All Allied Craft", new ToolTip("Repairs all allied vehicles for free."), (AP_MConfig I) => AP_SyncRpc.TriggerActivation(AP_Activation.FreeRepairAll)));

            sandBoxSettings.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Allow enemy spawning menu",
                "Allows the x-menu to open in all game modes",
                (AP_MConfig I, bool b) => I.AllowEnemySpawnUI = b,
                (AP_MConfig I) => I.AllowEnemySpawnUI));

            sandBoxSettings.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Block enemy spawns",
                "Blocks naturally occurring enemy spawns. The Adventure Bell and forced spawns still work.",
                (AP_MConfig I, bool b) => I.BlockRandomSpawns = b,
                (AP_MConfig I) => I.BlockRandomSpawns));

            sandBoxSettings.AddInterpretter(SubjectiveToggle<AP_MConfig>.Quick(config,
                "Show spawn range debug panel",
                "Shows the wave spawn range, last enemy cost and next spawn countdown on the left of the HUD.",
                (AP_MConfig I, bool b) => I.showDebugPanel = b,
                (AP_MConfig I) => I.showDebugPanel));

            AdvLogger.LogInfo("Adventurepatch options screen built successfully");
        }
    }
}
