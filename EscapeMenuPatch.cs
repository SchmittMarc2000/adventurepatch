using BrilliantSkies.Core.Logger;
using BrilliantSkies.Ftd.Modes.MainMenu.Ui;
using BrilliantSkies.Ui.Consoles.Interpretters.Subjective.Buttons;
using BrilliantSkies.Ui.Consoles.Styles;
using HarmonyLib;
using System;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace AdventurePatch
{
    /// <summary>
    /// Adds the "Load Craft (pay materials)" entry to the Adventure tab of the escape menu,
    /// directly above the "Save vehicle" entry, whenever the mod is enabled.
    /// </summary>
    [HarmonyPatch(typeof(AdventureModeTab), "Build")]
    public static class EscapeMenuLoadCraftBuildResetPatch
    {
        static void Prefix()
        {
            EscapeMenuLoadCraftPatch.ResetBuildCounter();
        }
    }

    [HarmonyPatch(
        typeof(MainMenuAbstractTab),
        "B",
        new Type[] { typeof(string), typeof(string), typeof(Texture2D), typeof(Action<MainMenu>) })]
    public static class EscapeMenuLoadCraftPatch
    {
        private static int _bCalls;
        private static bool _addingLoadCraft;

        internal static void ResetBuildCounter()
        {
            _bCalls = 0;
            _addingLoadCraft = false;
        }

        static void Prefix(MainMenuAbstractTab __instance)
        {
            if (_addingLoadCraft) return;
            if (!(__instance is AdventureModeTab)) return;

            int callIndex = _bCalls++;
            // Call order in AdventureModeTab.Build: 0 = Resume adventure, 1 = Save vehicle.
            if (callIndex != 1) return;

            try
            {
                _addingLoadCraft = true;
                var button = __instance.B(
                    "Load vehicle (pay materials)",
                    "Load a vehicle from a blueprint file. Its material cost is paid automatically from commodities, then stocked material in allied craft. Unaffordable blueprints are greyed out and cannot be selected.",
                    R_Icons.MenuLoadVehicle.Get(),
                    (MainMenu I) => AP_SettingsSections.OpenLoadCraftPicker());

                MethodInfo buttonMethod = typeof(MainMenuAbstractTab)
                    .GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                    .FirstOrDefault(m => m.Name == "Button" && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1);
                if (buttonMethod != null)
                {
                    buttonMethod.MakeGenericMethod(button.GetType()).Invoke(__instance, new object[] { button });
                }
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to add Load Craft entry to escape menu: {ex.Message}");
            }
            finally
            {
                _addingLoadCraft = false;
            }
        }
    }
}
