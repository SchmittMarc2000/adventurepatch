using BrilliantSkies.Core.Logger;
using BrilliantSkies.Core.Timing;
using BrilliantSkies.Core.Widgets;
using BrilliantSkies.Ftd.Planets.Factions;
using BrilliantSkies.Ftd.Planets.Factions.Designs;
using BrilliantSkies.Modding;
using BrilliantSkies.Modding.Helper;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;


using BrilliantSkies.Ftd.Planets.Instances;
using BrilliantSkies.Ftd.Planets.Instances.Factions;
using BrilliantSkies.Ftd.Terrain;
using BrilliantSkies.PlayerProfiles;
using BrilliantSkies.Ui.Tips;
using System.Linq;


namespace AdventurePatch { 
    public class AdventurePatch : GamePlugin
    {
        // Version is generated from version.txt and auto-incremented on every build (see AdventurePatch.csproj).
        public static readonly Version ModVersion = new Version(ModBuildInfo.VersionString);
        public void OnLoad()
        {
            string text = Assembly.GetExecutingAssembly().Location;
            string directoryName = Path.GetDirectoryName(text);
            while (Path.GetFileName(directoryName) != "Mods")
            {
                text = directoryName;
                directoryName = Path.GetDirectoryName(text);
            }
            string ModPath = text;
            ModProblems.AddModProblem($"Adventurepatch active, version {ModVersion}, compiled {ModBuildInfo.CompileDate}", ModPath, string.Empty, false);
            Harmony HarmonyPatches = new Harmony("Adventurepatch");
            HarmonyPatches.PatchAll();
            CombatTracking.Patch(HarmonyPatches);
            EnemyDropManager.ApplyEnemyDropSettings();
            AdventureModeProgression_RunAdventureMode_Patch.updateSettings();
            CustomBindingManager.Initialize();
            CustomBindingManager.Update();
            AP_SyncRpc.EnsureRegistered();
        }
        public void OnStart()
        {

        }
        public void OnSave()
        {
        }

        public string name
        {
            get { return "Adventurepatch"; }
        }

        public Version version
        {
            get { return ModVersion; }
        }
    }
}
