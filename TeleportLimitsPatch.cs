using BrilliantSkies.Ftd.Avatar;
using BrilliantSkies.PlayerProfiles;
using HarmonyLib;

namespace AdventurePatch
{
    /// <summary>
    /// Removes the 30m avatar reach limit for chairs and teleport pads when the
    /// "Disable teleport restrictions" toggle is enabled. AvatarReach.CanOurAvatarReach still
    /// requires an existing avatar; only the distance check is bypassed.
    /// </summary>
    [HarmonyPatch(typeof(AvatarReach), nameof(AvatarReach.IsWithinReach))]
    public static class AvatarReachNoLimitPatch
    {
        static bool Prefix(ref bool __result)
        {
            var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
            if (config != null && config.disableTeleportLimits)
            {
                __result = true;
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Allows warping/teleporting to a craft from the control menu in adventure mode. Vanilla
    /// Force.GetWarpOptions() returns none when the instance's WarpAbility is Off, and adventure
    /// mode sets WarpAbility = Off. With the toggle enabled we ignore that check and return the
    /// usual state-based warp option (chair / teleporter / constructable / force / camera).
    /// </summary>
    [HarmonyPatch(typeof(Force), nameof(Force.GetWarpOptions))]
    public static class ForceWarpOptionsIgnoreAdventurePatch
    {
        static bool Prefix(Force __instance, ref enumWarpOptions __result)
        {
            var config = ProfileManager.Instance?.GetModule<AP_MConfig>();
            if (config == null || !config.disableTeleportLimits) return true;

            var clientInterface = ClientInterface.GetInterface();
            if (clientInterface == null) return true;
            var avatar = clientInterface.Get_I_client_cAvatar();
            if (avatar == null)
            {
                __result = enumWarpOptions.none;
                return false;
            }
            if (!avatar.AvatarExists)
            {
                __result = enumWarpOptions.camera;
                return false;
            }
            if (__instance == null || !__instance.Exists)
            {
                __result = enumWarpOptions.none;
                return false;
            }
            if (__instance.State == enumForceState.InPlay)
            {
                var construct = __instance.C;
                if (construct == null)
                {
                    __result = enumWarpOptions.none;
                    return false;
                }
                if (construct.iBlockTypeStorage.ChairStore.Count > 0)
                {
                    __result = enumWarpOptions.chair;
                    return false;
                }
                if (construct.iBlockTypeStorage.AvatarTeleporterStore.Count > 0)
                {
                    __result = enumWarpOptions.teleporter;
                    return false;
                }
                __result = enumWarpOptions.constructable;
                return false;
            }
            if (__instance.State == enumForceState.OutOfPlay)
            {
                __result = enumWarpOptions.force;
                return false;
            }
            __result = enumWarpOptions.none;
            return false;
        }
    }
}
