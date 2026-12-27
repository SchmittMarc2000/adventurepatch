using Assets.Scripts.Gui;
using Assets.Scripts.Persistence;
using BrilliantSkies.Core;
using BrilliantSkies.Core.JsonPlus.Converters;
using BrilliantSkies.Core.Logger;
using BrilliantSkies.Ui.Special.InfoStore;
using BrilliantSkies.Ui.Special.PopUps;
using BrilliantSkies.Ui.TreeSelection;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AdventurePatch
{
    /// <summary>
    /// Blueprint picker for the "Load Craft (pay materials)" entry. Affordability is checked against
    /// commodities + material stocked in allied craft; unaffordable blueprints are greyed out with a
    /// "too expensive" description and cannot be selected. Payment source is chosen automatically by
    /// the host (commodities first, then stocked material).
    /// </summary>
    public static class LoadCraftMenu
    {
        private static double _cachedCommodities;
        private static double _cachedStocked;
        private static float _lastAvailabilityRefresh = -999f;

        public static void Open()
        {
            try
            {
                BlueprintFolder root = GameFolders.GetCombinedBlueprintFolder(saving: false);
                RefreshAvailability(force: true);
                TreeSelectorGuiElement<BlueprintFile, BlueprintFolder> tree =
                    new TreeSelectorGuiElement<BlueprintFile, BlueprintFolder>(
                        root,
                        GetLoadCraftDisplayString,
                        (BlueprintFolder folder) => folder.Name,
                        (BlueprintFolder folder) => folder.GetFiles(allowAsyncLoad: true),
                        (BlueprintFolder folder) => folder.GetFolders().Cast<BlueprintFolder>(),
                        (List<BlueprintFile> files) => files.Sort((x, y) => y.ModifiedTime.CompareTo(x.ModifiedTime)));

                tree.ScaleTheUi = false;
                tree.SetOnSelectionChangedCallback(file =>
                {
                    if (file == null) return;
                    if (!CanAfford(file, out double cost, out double available))
                    {
                        tree.ClearSelection();
                        string msg = $"Too expensive: '{file.Name}' costs {cost:F0} materials, but only {available:F0} are available.";
                        AdvLogger.LogInfo($"[AdventurePatch LoadCraft] {msg}");
                        NetworkedInfoStore.Add(msg, 4f);
                    }
                });

                GuiPopUp.Instance.Add(new PopupTreeView(
                    "Load craft (materials will be paid automatically)",
                    tree,
                    (string selectedPath, bool accepted) =>
                    {
                        if (!accepted || string.IsNullOrEmpty(selectedPath)) return;
                        if (Net.IsClient)
                        {
                            Blueprint blueprint;
                            double materialCost;
                            string craftName;
                            if (!NewAdventureStartingCraftPatch.TryLoadBlueprintForSpawning(selectedPath, out blueprint, out materialCost, out craftName))
                            {
                                string fail = $"Could not load craft blueprint '{selectedPath}'.";
                                NetworkedInfoStore.Add(fail, 6f);
                                return;
                            }
                            try
                            {
                                string blueprintJson = JsonConvert.SerializeObject(blueprint, Formatting.None, JsonConverters.Converters);
                                AP_SyncRpc.RequestLoadCraftFromHost(blueprintJson, craftName);
                            }
                            catch (Exception ex)
                            {
                                string fail = $"Could not send craft blueprint '{craftName}' to host: {ex.Message}";
                                AdvLogger.LogInfo($"[AdventurePatch LoadCraft] {fail}");
                                NetworkedInfoStore.Add(fail, 6f);
                            }
                        }
                        else
                        {
                            SpawnWaveMode.HostTryLoadCraft(selectedPath);
                        }
                    }));
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[AdventurePatch] Failed to open load craft picker: {ex.Message}");
            }
        }

        private static void RefreshAvailability(bool force = false)
        {
            if (!force && Time.unscaledTime - _lastAvailabilityRefresh < 0.25f) return;
            _lastAvailabilityRefresh = Time.unscaledTime;
            _cachedCommodities = SpawnWaveMode.GetPlayerCommodityMaterials();
            _cachedStocked = SpawnWaveMode.GetPlayerStockedMaterials();
        }

        private static bool CanAfford(BlueprintFile file, out double cost, out double available)
        {
            RefreshAvailability();
            cost = file != null ? file.MaterialCost : 0.0;
            available = _cachedCommodities + _cachedStocked;
            if (cost <= 0.001) return true;
            return available + 0.001 >= cost;
        }

        private static string GetLoadCraftDisplayString(BlueprintFile file)
        {
            string normal = FtdGuiUtils.GetDisplayStringFor(file);
            if (file == null || CanAfford(file, out double cost, out double available)) return normal;
            return $"<color=grey>{file.Name}\nToo expensive - costs {cost:F0} materials\nOnly {available:F0} available ({_cachedCommodities:F0} commodities + {_cachedStocked:F0} stocked)</color>";
        }
    }
}
