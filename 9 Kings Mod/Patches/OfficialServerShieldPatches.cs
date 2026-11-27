using System;
using HarmonyLib;
using MultiplayerSystems;
using UnityEngine.Networking;
using _9_Kings_Mod.Gameplay;

namespace _9_Kings_Mod.Patches
{
    /// <summary>
    /// ALWAYS-ON Official 9 Kings Server Isolation Shield (5 layers).
    /// While NineKingsPvP is loaded via BepInEx, unconditionally blocks all official 9 Kings
    /// multiplayer backend calls (auth token fetch, outbound backend HTTP, run submission,
    /// mission saves, and modded Steam achievements) so modded players can NEVER contact or
    /// contaminate official servers — even if they accidentally click the official Multiplayer Hub.
    /// All 1v1 PvP networking runs exclusively over Steam P2P (steam_api64.dll).
    /// </summary>
    internal static class OfficialServerShieldPatches
    {
        private static string _cachedOfficialApiHost;

        private static bool IsOfficialBackendUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;

            if (_cachedOfficialApiHost == null)
            {
                try
                {
                    string probe = MultiplayerRoutes.SubmitRunUrl ?? MultiplayerRoutes.HealthUrl ?? string.Empty;
                    if (Uri.TryCreate(probe, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
                        _cachedOfficialApiHost = uri.Host;
                    else
                        _cachedOfficialApiHost = string.Empty;
                }
                catch
                {
                    _cachedOfficialApiHost = string.Empty;
                }
            }

            if (!string.IsNullOrEmpty(_cachedOfficialApiHost) &&
                url.IndexOf(_cachedOfficialApiHost, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            return url.IndexOf("/runs", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   url.IndexOf("/matchmaking", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   url.IndexOf("/leaderboard", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        [HarmonyPatch(typeof(Multiplayer), nameof(Multiplayer.TryGetAuthToken))]
        private static class BlockOfficialAuthTokenPatch
        {
            private static bool Prefix(ref string token, ref bool __result)
            {
                token = null;
                __result = false;
                Plugin.Log?.LogInfo("[PvP-Safety] Always-On Shield blocked Multiplayer.TryGetAuthToken.");
                return false;
            }
        }

        [HarmonyPatch(typeof(UnityWebRequest), nameof(UnityWebRequest.SendWebRequest))]
        private static class BlockOfficialWebRequestPatch
        {
            private static void Prefix(UnityWebRequest __instance)
            {
                if (__instance == null) return;

                string url = __instance.url ?? string.Empty;
                if (PvPMatchController.Instance.ShouldBlockOfficialServers || IsOfficialBackendUrl(url))
                {
                    Plugin.Log?.LogWarning($"[PvP-Safety] Always-On Shield ABORTED outbound HTTP request: {url}");
                    __instance.url = "http://127.0.0.1:1/ninekingspvp-blocked";
                    __instance.Abort();
                }
            }
        }

        [HarmonyPatch(typeof(MultiplayerManager), nameof(MultiplayerManager.SubmitMultiplayerRun))]
        private static class BlockSubmitMultiplayerRunPatch
        {
            private static bool Prefix()
            {
                Plugin.Log?.LogInfo("[PvP-Safety] Always-On Shield blocked MultiplayerManager.SubmitMultiplayerRun.");
                return false;
            }
        }

        [HarmonyPatch(typeof(MultiplayerManager), nameof(MultiplayerManager.SaveMissionSettings))]
        private static class BlockSaveMissionSettingsPatch
        {
            private static bool Prefix()
            {
                Plugin.Log?.LogInfo("[PvP-Safety] Always-On Shield blocked MultiplayerManager.SaveMissionSettings.");
                return false;
            }
        }

        [HarmonyPatch(typeof(Steamworks.Steam), nameof(Steamworks.Steam.UnlockAchievement))]
        private static class BlockModdedAchievementsPatch
        {
            private static int _lastLoggedWave = -1;

            private static bool Prefix()
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive)
                {
                    if (_lastLoggedWave != ctrl.CurrentWaveNumber)
                    {
                        _lastLoggedWave = ctrl.CurrentWaveNumber;
                        Plugin.Log?.LogInfo($"[PvP-Safety] Suppressed Steam achievement unlock(s) during modded 1v1 PvP Year {ctrl.CurrentWaveNumber}.");
                    }
                    return false;
                }
                return true;
            }
        }
    }
}

