using Assets.Scripts.Persistence;
using BrilliantSkies.Core;
using BrilliantSkies.Core.Constants;
using BrilliantSkies.Core.FilesAndFolders;
using BrilliantSkies.Core.FilesAndFolders.Depreciated;
using BrilliantSkies.Core.Logger;
using BrilliantSkies.Ftd.FleetAndForceSaveAndSynch;
using BrilliantSkies.Ftd.Persistence.PlanetFileSaving;
using BrilliantSkies.Ftd.Planets;
using BrilliantSkies.Ftd.Planets.Instances;
using BrilliantSkies.Ftd.Planets.LoadingAndSaving;
using BrilliantSkies.PlayerProfiles;
using BrilliantSkies.Ui.uGui;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using IFileSource = BrilliantSkies.Core.FilesAndFolders.IFileSource;

namespace AdventurePatch
{
    public static class AdventureQuickSaveSystem
    {
        private static string QuickSaveFolder
        {
            get
            {
                string path = Path.Combine(Get.ProfilePaths.GamestateDir().ToString(), "AdventurePatch", "QuickSaves");
                if (!Directory.Exists(path))
                    Directory.CreateDirectory(path);
                return path;
            }
        }

        private static string GetQuickSaveDir(int slot, string saveName)
        {
            return Path.Combine(QuickSaveFolder, $"QuickSave_{slot}_{saveName}");
        }

        public static bool QuickSave(string saveName = "QuickSave")
        {
            try
            {
                var instance = InstanceSpecification.i;
                if (instance == null || !instance.Header.IsAdventure)
                {
                    AdvLogger.LogInfo("[QuickSave] Cannot save - not in adventure mode");
                    return false;
                }

                int slot = instance.Header.Id.Id;
                string timestamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
                string fullSaveName = $"{saveName}_{timestamp}";

                AdvLogger.LogInfo($"[QuickSave] Starting save. Slot: {slot}, Name: {fullSaveName}");

                var planetFile = Planet.i?.File;
                if (planetFile == null)
                {
                    AdvLogger.LogInfo("[QuickSave] planetFile is null, aborting");
                    return false;
                }

                instance.Header.CommonSettings.ReferenceFrame = instance.Adventure.PrimaryForce.GetUniversalPositionOfForce(allowConstruct: true);

                // If this adventure has never been saved to its slot, a quick save alone would copy only
                // GameState files and create a quicksave missing header.state/designs.state. Restoring it
                // produces a broken "ghost" slot. Run the normal save command first so the slot is complete.
                if (!HasExistingSlotSave(planetFile, slot))
                {
                    AdvLogger.LogInfo("[QuickSave] Adventure has not been saved to its slot yet; running a normal save first.");
                    if (!RunNormalSave(planetFile, slot, instance.Header.Name.ToString()))
                    {
                        AdvLogger.LogInfo("[QuickSave] Normal save failed, aborting quick save.");
                        NetworkedInfoStore.Add("Quick save failed - could not save the adventure first.");
                        return false;
                    }
                }

                AdvLogger.LogInfo("[QuickSave] Writing game state...");
                if (!WriteGameState(planetFile, slot, instance.Header.Name.ToString()))
                {
                    AdvLogger.LogInfo("[QuickSave] Could not write game state, aborting");
                    NetworkedInfoStore.Add("Quick save failed - could not write game state.");
                    return false;
                }

                string gameStateFolder = Get.ProfilePaths.GamestateDir().ToString();
                AdvLogger.LogInfo($"[QuickSave] GameState folder: {gameStateFolder}");

                string quicksaveDir = GetQuickSaveDir(slot, fullSaveName);
                AdvLogger.LogInfo($"[QuickSave] Destination dir: {quicksaveDir}");

                if (!Directory.Exists(quicksaveDir))
                    Directory.CreateDirectory(quicksaveDir);
                else
                {
                    foreach (string file in Directory.GetFiles(quicksaveDir))
                        File.Delete(file);
                }
                int fileCount = 0;
                foreach (string file in Directory.GetFiles(gameStateFolder))
                {
                    string fileName = Path.GetFileName(file);
                    string destFile = Path.Combine(quicksaveDir, fileName);

                    if (fileName.StartsWith("~") || fileName.EndsWith(".tmp"))
                        continue;

                    File.Copy(file, destFile, true);
                    AdvLogger.LogInfo($"[QuickSave] Copied from GameState: {fileName}");
                    fileCount++;
                }

                string slotFolder = planetFile.GetSaveSlotFolder(slot, SaveFileType.Adventure).FullName;
                if (Directory.Exists(slotFolder))
                {
                    AdvLogger.LogInfo($"[QuickSave] Also copying from slot folder: {slotFolder}");
                    foreach (string file in Directory.GetFiles(slotFolder))
                    {
                        string fileName = Path.GetFileName(file);
                        string destFile = Path.Combine(quicksaveDir, fileName);

                        // Only copy if not already copied from GameState
                        if (!File.Exists(destFile))
                        {
                            File.Copy(file, destFile, true);
                            AdvLogger.LogInfo($"[QuickSave] Copied from slot: {fileName}");
                            fileCount++;
                        }
                    }
                }

                var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
                if (config != null)
                {
                    var saveData = AdventureSaveData.FromConfig(config);
                    string json = JsonConvert.SerializeObject(saveData, Formatting.Indented);
                    string settingsPath = Path.Combine(quicksaveDir, $"AdventurePatch_{slot}.json");
                    File.WriteAllText(settingsPath, json);
                    AdvLogger.LogInfo($"[QuickSave] Saved config: {settingsPath}");
                }

                AdvLogger.LogInfo($"[QuickSave] Save completed successfully: {fullSaveName} ({fileCount} files)");
                NetworkedInfoStore.Add($"Quick save completed: {fullSaveName} ({fileCount} files)");
                return true;
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[QuickSave] Failed to save: {ex.Message}\n{ex.StackTrace}");
                NetworkedInfoStore.Add($"Quick save failed: {ex.Message}");
                return false;
            }
        }

        private static bool HasExistingSlotSave(PlanetFile planetFile, int slot)
        {
            try
            {
                string slotFolder = planetFile.GetSaveSlotFolder(slot, SaveFileType.Adventure).FullName;
                return File.Exists(Path.Combine(slotFolder, "state.state"))
                    && File.Exists(Path.Combine(slotFolder, "header.state"))
                    && File.Exists(Path.Combine(slotFolder, "designs.state"));
            }
            catch
            {
                return false;
            }
        }

        private static bool RunNormalSave(PlanetFile planetFile, int slot, string name)
        {
            const System.Reflection.BindingFlags flags =
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            try
            {
                var saveLoad = new PlanetFileSaveLoad();
                var saveToSlotMethod = typeof(PlanetFileSaveLoad).GetMethod("SaveToSlot", flags);
                if (saveToSlotMethod == null)
                {
                    AdvLogger.LogInfo("[QuickSave] No SaveToSlot method found for the normal save");
                    return false;
                }
                object result = saveToSlotMethod.Invoke(saveLoad, new object[] { planetFile, slot, SaveFileType.Adventure, name });
                bool saved = true;
                if (result != null)
                {
                    var savedProp = result.GetType().GetProperty("Saved");
                    if (savedProp != null && savedProp.PropertyType == typeof(bool))
                    {
                        saved = (bool)savedProp.GetValue(result);
                    }
                    if (!saved)
                    {
                        var problemProp = result.GetType().GetProperty("Problem");
                        AdvLogger.LogInfo($"[QuickSave] Normal save failed: {problemProp?.GetValue(result)}");
                    }
                }
                AdvLogger.LogInfo($"[QuickSave] Normal save completed: {saved}");
                return saved;
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[QuickSave] Normal save failed: {(ex.InnerException ?? ex).Message}");
                return false;
            }
        }

        // Both save entry points are invoked through reflection on purpose: FTD changes their
        // signatures between updates (SaveToSlot went from void to SaveResult in 4.3.8) and a
        // statically bound call makes the *entire* method fail to JIT, even if it is never taken.
        private static bool WriteGameState(PlanetFile planetFile, int slot, string name)
        {
            const System.Reflection.BindingFlags flags =
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;

            var saveLoad = new PlanetFileSaveLoad();

            var saveToGameStateMethod = typeof(PlanetFileSaveLoad).GetMethod("SaveToGameState", flags);
            if (saveToGameStateMethod != null)
            {
                AdvLogger.LogInfo("[QuickSave] Calling SaveToGameState...");
                try
                {
                    saveToGameStateMethod.Invoke(saveLoad, new object[] { planetFile, SaveFileType.Adventure });
                    AdvLogger.LogInfo("[QuickSave] SaveToGameState completed");
                    return true;
                }
                catch (Exception ex)
                {
                    AdvLogger.LogInfo($"[QuickSave] SaveToGameState failed: {(ex.InnerException ?? ex).Message}");
                }
            }

            var saveToSlotMethod = typeof(PlanetFileSaveLoad).GetMethod("SaveToSlot", flags);
            if (saveToSlotMethod != null)
            {
                AdvLogger.LogInfo("[QuickSave] Calling SaveToSlot...");
                try
                {
                    object result = saveToSlotMethod.Invoke(saveLoad, new object[] { planetFile, slot, SaveFileType.Adventure, name });
                    AdvLogger.LogInfo($"[QuickSave] SaveToSlot completed ({result})");
                    return true;
                }
                catch (Exception ex)
                {
                    AdvLogger.LogInfo($"[QuickSave] SaveToSlot failed: {(ex.InnerException ?? ex).Message}");
                }
            }

            AdvLogger.LogInfo("[QuickSave] No usable save method found on PlanetFileSaveLoad");
            return false;
        }
        public static bool RestoreQuickSaveToSlot(string saveName)
        {
            try
            {
                string quicksaveDir = null;
                int sourceSlot = -1;

                string quicksaveRoot = QuickSaveFolder;
                foreach (string dir in Directory.GetDirectories(quicksaveRoot))
                {
                    string dirName = Path.GetFileName(dir);
                    if (dirName.StartsWith("QuickSave_"))
                    {
                        string[] parts = dirName.Split('_');
                        if (parts.Length >= 3)
                        {
                            int parsedSlot;
                            if (int.TryParse(parts[1], out parsedSlot))
                            {
                                string candidateName = string.Join("_", parts.Skip(2));
                                if (candidateName == saveName)
                                {
                                    quicksaveDir = dir;
                                    sourceSlot = parsedSlot;
                                    break;
                                }
                            }
                        }
                    }
                }

                if (quicksaveDir == null)
                {
                    AdvLogger.LogInfo($"[Restore] Quicksave not found: {saveName}");
                    NetworkedInfoStore.Add($"Quicksave '{saveName}' not found");
                    return false;
                }

                var planetFile = Planet.i?.File;
                if (planetFile == null)
                {
                    AdvLogger.LogInfo("[Restore] planetFile is null");
                    NetworkedInfoStore.Add("Restore failed: planet not loaded");
                    return false;
                }

                var freeSlotInfo = NewAdventureStuff.GetUnusedAdventureSlot();
                if (freeSlotInfo == null)
                {
                    AdvLogger.LogInfo("[Restore] No free adventure slots available");
                    NetworkedInfoStore.Add("No free adventure slots available — delete an adventure first.");
                    return false;
                }

                int destSlot = freeSlotInfo.Slot;
                string destFolder = planetFile.GetSaveSlotFolder(destSlot, SaveFileType.Adventure).FullName;
                AdvLogger.LogInfo($"[Restore] Restoring '{saveName}' (slot {sourceSlot}) to slot {destSlot} at {destFolder}");

                if (!Directory.Exists(destFolder))
                    Directory.CreateDirectory(destFolder);

                foreach (string file in Directory.GetFiles(destFolder))
                {
                    try { File.Delete(file); } catch { }
                }

                foreach (string file in Directory.GetFiles(quicksaveDir))
                {
                    string fileName = Path.GetFileName(file);
                    if (fileName.StartsWith("AdventurePatch_")) continue;
                    File.Copy(file, Path.Combine(destFolder, fileName), true);
                    AdvLogger.LogInfo($"[Restore] Copied: {fileName}");
                }

                // Carry the mod's settings/wave number over into the new adventure's ModData folder.
                string quickConfig = Path.Combine(quicksaveDir, $"AdventurePatch_{sourceSlot}.json");
                if (!File.Exists(quickConfig))
                {
                    string[] candidates = Directory.GetFiles(quicksaveDir, "AdventurePatch_*.json");
                    if (candidates.Length > 0) quickConfig = candidates[0];
                }
                if (File.Exists(quickConfig))
                {
                    string modDataFolder = Path.Combine(destFolder, "ModData");
                    Directory.CreateDirectory(modDataFolder);
                    string destConfig = Path.Combine(modDataFolder, $"AdventurePatch_{destSlot}.json");
                    File.Copy(quickConfig, destConfig, true);
                    AdvLogger.LogInfo($"[Restore] Copied mod config to ModData: {Path.GetFileName(destConfig)}");
                }

                string newAdventureName = $"Restored_{saveName}_from_slot_{sourceSlot}";

                foreach (string file in Directory.GetFiles(destFolder, "*.state"))
                {
                    PatchStateFile(file, sourceSlot, destSlot, newAdventureName);
                }

                AdvLogger.LogInfo($"[Restore] Successfully restored to slot {destSlot}");
                NetworkedInfoStore.Add($"Restored to slot {destSlot} as '{newAdventureName}'. Load it from the main menu.");
                return true;
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[Restore] Failed: {ex.Message}\n{ex.StackTrace}");
                NetworkedInfoStore.Add($"Restore failed: {ex.Message}");
                return false;
            }
        }
        private static void PatchStateFile(string filePath, int oldSlot, int newSlot, string newName)
        {
            string fileName = Path.GetFileName(filePath);
            try
            {
                JObject json;
                try
                {
                    json = JObject.Parse(File.ReadAllText(filePath));
                }
                catch
                {
                    // designs.state and friends are binary - never rewrite them as text.
                    AdvLogger.LogInfo($"[Restore] Skipping non-JSON file {fileName}");
                    return;
                }

                var header = json["Header"] as JObject;
                bool changed;

                if (header != null)
                {
                    // World state (state.state): only the adventure identity in the header is ours.
                    // Fleets, forces, constructs and spawn points keep their names - renaming every
                    // "Name" property used to rename the player's craft to the quicksave name.
                    changed = SetString(header, "Name", newName);

                    var id = header["Id"] as JObject;
                    var idProperty = id?.Property("Id");
                    if (idProperty != null && idProperty.Value.Type == JTokenType.Integer &&
                        (int)idProperty.Value == oldSlot)
                    {
                        idProperty.Value = newSlot;
                        AdvLogger.LogInfo($"[Restore] Replaced Header.Id.Id: {oldSlot} -> {newSlot}");
                        changed = true;
                    }
                }
                else
                {
                    // Save header (header.state): only the adventure name lives here.
                    changed = SetString(json, "Name", newName);
                }

                if (!changed)
                {
                    AdvLogger.LogInfo($"[Restore] No changes needed in {fileName}");
                    return;
                }

                File.WriteAllText(filePath, json.ToString(Formatting.Indented));
                AdvLogger.LogInfo($"[Restore] Patched {fileName}");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[Restore] Failed to patch {fileName}: {ex.Message}");
            }
        }

        private static bool SetString(JObject obj, string propertyName, string value)
        {
            var property = obj.Property(propertyName);
            if (property == null || property.Value.Type != JTokenType.String) return false;
            if ((string)property.Value == value) return false;

            property.Value = value;
            AdvLogger.LogInfo($"[Restore] Replaced {propertyName} with {value}");
            return true;
        }

        // Quick load the most recent save
        public static bool QuickLoad()
        {
            try
            {
                var instance = InstanceSpecification.i;
                if (instance == null || !instance.Header.IsAdventure)
                {
                    AdvLogger.LogInfo("[QuickLoad] Cannot load - not in adventure mode");
                    return false;
                }

                int slot = instance.Header.Id.Id;

                string quicksaveDir = QuickSaveFolder;
                if (!Directory.Exists(quicksaveDir))
                    return false;

                var directories = Directory.GetDirectories(quicksaveDir);
                DateTime latest = DateTime.MinValue;
                string latestDir = null;

                foreach (string dir in directories)
                {
                    string dirName = Path.GetFileName(dir);
                    if (dirName.StartsWith($"QuickSave_{slot}_"))
                    {
                        DateTime dirTime;
                        string timeStr = dirName.Substring(($"QuickSave_{slot}_").Length);
                        if (DateTime.TryParseExact(timeStr, "yyyy-MM-dd_HH-mm-ss", null, System.Globalization.DateTimeStyles.None, out dirTime))
                        {
                            if (dirTime > latest)
                            {
                                latest = dirTime;
                                latestDir = dir;
                            }
                        }
                    }
                }

                if (latestDir != null)
                {
                    return LoadFromFolder(latestDir, slot);
                }

                AdvLogger.LogInfo("[QuickLoad] No quicksaves found");
                return false;
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[QuickLoad] Failed to load: {ex.Message}");
                return false;
            }
        }

        // Load a specific quicksave by name
        public static bool LoadQuickSave(string saveName)
        {
            try
            {
                var instance = InstanceSpecification.i;
                if (instance == null || !instance.Header.IsAdventure)
                {
                    AdvLogger.LogInfo("[QuickLoad] Cannot load - not in adventure mode");
                    return false;
                }

                int slot = instance.Header.Id.Id;
                string quicksaveDir = GetQuickSaveDir(slot, saveName);

                if (Directory.Exists(quicksaveDir))
                {
                    return LoadFromFolder(quicksaveDir, slot);
                }

                AdvLogger.LogInfo($"[QuickLoad] Quicksave not found: {saveName}");
                return false;
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[QuickLoad] Failed to load: {ex.Message}");
                return false;
            }
        }
        private static Type FindType(string typeName)
        {
            return AppDomain.CurrentDomain.GetAssemblies()
                .SelectMany(a =>
                {
                    try { return a.GetTypes(); }
                    catch { return new Type[0]; }
                })
                .FirstOrDefault(t => t.Name == typeName);
        }
        private static object GetModeChanger()
        {
            try
            {
                var modeChangerType = FindType("ModeChanger");
                if (modeChangerType == null) return null;

                var instanceProperty = modeChangerType.GetProperty("Instance",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);

                return instanceProperty?.GetValue(null);
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[GetModeChanger] Error: {ex.Message}");
                return null;
            }
        }

        // Load from a specific folder
        private static bool LoadFromFolder(string folderPath, int slot)
        {
            try
            {
                var planetFile = Planet.i?.File;
                if (planetFile == null)
                {
                    AdvLogger.LogInfo("[QuickLoad] planetFile is null");
                    return false;
                }

                // Overwrite the slot folder with quicksave files
                string destFolder = planetFile.GetSaveSlotFolder(slot, SaveFileType.Adventure).FullName;
                AdvLogger.LogInfo($"[QuickLoad] Copying to slot folder: {destFolder}");

                if (!Directory.Exists(destFolder))
                    Directory.CreateDirectory(destFolder);

                foreach (string file in Directory.GetFiles(folderPath))
                {
                    string fileName = Path.GetFileName(file);
                    if (fileName.StartsWith("AdventurePatch_")) continue;
                    File.Copy(file, Path.Combine(destFolder, fileName), true);
                    AdvLogger.LogInfo($"[QuickLoad] Copied: {fileName}");
                }

                // Carry the mod's settings/wave number over into the slot's ModData folder.
                string quickConfig = Path.Combine(folderPath, $"AdventurePatch_{slot}.json");
                if (!File.Exists(quickConfig))
                {
                    string[] candidates = Directory.GetFiles(folderPath, "AdventurePatch_*.json");
                    if (candidates.Length > 0) quickConfig = candidates[0];
                }
                if (File.Exists(quickConfig))
                {
                    string modDataFolder = Path.Combine(destFolder, "ModData");
                    Directory.CreateDirectory(modDataFolder);
                    File.Copy(quickConfig, Path.Combine(modDataFolder, $"AdventurePatch_{slot}.json"), true);
                    AdvLogger.LogInfo($"[QuickLoad] Copied mod config to ModData: AdventurePatch_{slot}.json");
                }

                // Find ModeChanger via reflection
                var modeChangerType = FindType("ModeChanger");

                if (modeChangerType == null)
                {
                    AdvLogger.LogInfo("[QuickLoad] Could not find ModeChanger type");
                    NetworkedInfoStore.Add("Files copied to slot " + slot + " - please load from main menu");
                    return true;
                }

                AdvLogger.LogInfo($"[QuickLoad] Found ModeChanger in: {modeChangerType.FullName}");

                // Try to initiate the load
                var modeChanger = GetModeChanger();
                if (modeChanger != null)
                {
                    bool isStreamingWorld = planetFile.IsInThisFolderOrOneOfItsSubFolders(Get.PermanentPaths.StreamingWorldsDir().ToString());

                    var loadOptionsType = FindType("LoadGameOptions");
                    if (loadOptionsType != null)
                    {
                        try
                        {
                            var loadOptions = Activator.CreateInstance(loadOptionsType, planetFile, SaveFileType.Adventure, slot, isStreamingWorld);
                            var initiateMethod = modeChangerType.GetMethod("InitiateChangeSequence");

                            if (initiateMethod != null)
                            {
                                initiateMethod.Invoke(modeChanger, new object[] { loadOptions });
                                AdvLogger.LogInfo($"[QuickLoad] Triggered reload to slot {slot}");
                                return true;
                            }
                        }
                        catch (Exception ex)
                        {
                            AdvLogger.LogInfo($"[QuickLoad] Failed to initiate load: {ex.Message}");
                        }
                    }
                }

                NetworkedInfoStore.Add("Files copied to slot " + slot + " - please load from main menu");
                return true;
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[QuickLoad] Failed: {ex.Message}\n{ex.StackTrace}");
                return false;
            }
        }

        // Delete a quicksave
        public static bool DeleteQuickSave(string saveName)
        {
            return DeleteQuickSave(saveName, -1);
        }

        public static bool DeleteQuickSave(string saveName, int slot)
        {
            try
            {
                string quicksaveDir;

                if (slot >= 0)
                {
                    // Delete from specific slot
                    quicksaveDir = GetQuickSaveDir(slot, saveName);
                }
                else
                {
                    // Try to find which slot this quicksave belongs to
                    quicksaveDir = FindQuickSaveDirectory(saveName);
                }

                if (string.IsNullOrEmpty(quicksaveDir) || !Directory.Exists(quicksaveDir))
                {
                    AdvLogger.LogInfo($"[QuickSave] Quicksave not found: {saveName}");
                    return false;
                }

                Directory.Delete(quicksaveDir, true);
                AdvLogger.LogInfo($"[QuickSave] Deleted: {saveName} from {quicksaveDir}");
                return true;
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[QuickSave] Failed to delete {saveName}: {ex.Message}");
                return false;
            }
        }

        public static bool DeleteQuickSaveByFullPath(string fullPath)
        {
            try
            {
                if (Directory.Exists(fullPath))
                {
                    Directory.Delete(fullPath, true);
                    AdvLogger.LogInfo($"[QuickSave] Deleted by path: {fullPath}");
                    return true;
                }
                return false;
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[QuickSave] Failed to delete by path {fullPath}: {ex.Message}");
                return false;
            }
        }

        public static void DeleteAllQuickSaves()
        {
            try
            {
                string quicksaveDir = QuickSaveFolder;
                if (Directory.Exists(quicksaveDir))
                {
                    foreach (string dir in Directory.GetDirectories(quicksaveDir))
                    {
                        try
                        {
                            Directory.Delete(dir, true);
                            AdvLogger.LogInfo($"[QuickSave] Deleted: {Path.GetFileName(dir)}");
                        }
                        catch (Exception ex)
                        {
                            AdvLogger.LogInfo($"[QuickSave] Failed to delete {Path.GetFileName(dir)}: {ex.Message}");
                        }
                    }
                }
                AdvLogger.LogInfo("[QuickSave] All quicksaves cleared");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[QuickSave] Failed to clear all quicksaves: {ex.Message}");
            }
        }

        private static string FindQuickSaveDirectory(string saveName)
        {
            try
            {
                string quicksaveRoot = QuickSaveFolder;
                if (!Directory.Exists(quicksaveRoot))
                    return null;

                // Search all subdirectories for a match
                foreach (string dir in Directory.GetDirectories(quicksaveRoot))
                {
                    string dirName = Path.GetFileName(dir);
                    // Extract the save name part (after the slot prefix)
                    int underscoreIndex = dirName.IndexOf('_');
                    if (underscoreIndex >= 0)
                    {
                        int secondUnderscore = dirName.IndexOf('_', underscoreIndex + 1);
                        string candidate;
                        if (secondUnderscore >= 0)
                        {
                            candidate = dirName.Substring(secondUnderscore + 1);
                        }
                        else
                        {
                            candidate = dirName.Substring(underscoreIndex + 1);
                        }

                        if (candidate == saveName)
                        {
                            return dir;
                        }
                    }
                }

                return null;
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[QuickSave] FindQuickSaveDirectory error: {ex.Message}");
                return null;
            }
        }
        public static List<QuickSaveInfo> GetQuickSaveListWithDetails()
        {
            var saves = new List<QuickSaveInfo>();

            try
            {
                string quicksaveRoot = QuickSaveFolder;
                if (!Directory.Exists(quicksaveRoot))
                    return saves;

                foreach (string dir in Directory.GetDirectories(quicksaveRoot))
                {
                    string dirName = Path.GetFileName(dir);
                    // Parse format: QuickSave_{slot}_{saveName}
                    if (dirName.StartsWith("QuickSave_"))
                    {
                        string[] parts = dirName.Split('_');
                        if (parts.Length >= 3)
                        {
                            int slot;
                            if (int.TryParse(parts[1], out slot))
                            {
                                string saveName = string.Join("_", parts.Skip(2));
                                var info = new QuickSaveInfo
                                {
                                    Slot = slot,
                                    SaveName = saveName,
                                    FullPath = dir,
                                    CreatedTime = Directory.GetCreationTime(dir),
                                    FileCount = Directory.GetFiles(dir).Length
                                };

                                // Try to read adventure name from header
                                string headerPath = Path.Combine(dir, "header.state");
                                if (File.Exists(headerPath))
                                {
                                    try
                                    {
                                        string headerContent = File.ReadAllText(headerPath);
                                        var headerJson = JObject.Parse(headerContent);
                                        info.AdventureName = headerJson["Name"]?.ToString();
                                    }
                                    catch { }
                                }

                                saves.Add(info);
                            }
                        }
                    }
                }

                saves = saves.OrderByDescending(s => s.CreatedTime).ToList();
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[QuickSave] GetQuickSaveListWithDetails error: {ex.Message}");
            }

            return saves;
        }
        public static string[] GetQuickSaveList()
        {
            return GetQuickSaveListWithDetails().Select(s => s.SaveName).ToArray();
        }
        public class QuickSaveInfo
        {
            public int Slot { get; set; }
            public string SaveName { get; set; }
            public string FullPath { get; set; }
            public DateTime CreatedTime { get; set; }
            public int FileCount { get; set; }
            public string AdventureName { get; set; }

            public string DisplayName
            {
                get
                {
                    //string name = string.IsNullOrEmpty(AdventureName) ? SaveName : $"{AdventureName} - {SaveName}";
                    string name = SaveName;
                    //return $"[Slot {Slot}] {name} ({CreatedTime:yyyy-MM-dd HH:mm:ss})";
                    return $"[Slot {Slot}] {name}";
                }
            }
        }
        // Clear all quicksaves for current adventure
        public static void ClearAllQuickSaves()
        {
            try
            {
                var instance = InstanceSpecification.i;
                if (instance == null || !instance.Header.IsAdventure)
                    return;

                int slot = instance.Header.Id.Id;
                string quicksaveDir = QuickSaveFolder;

                if (Directory.Exists(quicksaveDir))
                {
                    foreach (string dir in Directory.GetDirectories(quicksaveDir))
                    {
                        string dirName = Path.GetFileName(dir);
                        if (dirName.StartsWith($"QuickSave_{slot}_"))
                        {
                            Directory.Delete(dir, true);
                        }
                    }
                }

                AdvLogger.LogInfo("[QuickSave] All quicksaves cleared");
            }
            catch (Exception ex)
            {
                AdvLogger.LogInfo($"[QuickSave] Failed to clear: {ex.Message}");
            }
        }
    }
}