using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using WotSMultiplayer.Core;

namespace WotSMultiplayer.Features.MpCampaign
{
    // In a multiplayer campaign the Enemy side is the other human, so the strategic AI must not act for it
    // (PLAN.md §3). These run on both machines while ModState.MultiplayerActive; single-player is untouched.
    // Entry points from docs/GAME_INTERNALS.md (CampaignAI list).

    /// <summary>
    /// Every overload of CampaignAI.CheckCarrierLaunchAirstrikeOnMobile, whatever its parameters: 1.09a has two (one with a
    /// leading string), other builds differ, and a fixed signature that doesn't exist made the whole AI-off class fail.
    /// </summary>
    [HarmonyPatch]
    internal static class CarrierStrikeAiOffPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (MethodInfo m in typeof(CampaignAI).GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                if (m.Name == "CheckCarrierLaunchAirstrikeOnMobile") yield return m;
        }

        private static bool Prefix() => !ModState.MultiplayerActive;
    }

    [HarmonyPatch]
    internal static class CampaignAiOffPatches
    {
        [HarmonyPrefix]
        [HarmonyPatch(typeof(CampaignAI), nameof(CampaignAI.CreateStandingMissions))]
        [HarmonyPatch(typeof(CampaignAI), nameof(CampaignAI.MakeStrategicDecision))]
        [HarmonyPatch(typeof(CampaignAI), nameof(CampaignAI.CheckRecreateMissions))]
        [HarmonyPatch(typeof(CampaignAI), nameof(CampaignAI.CheckStrategicBombing))]
        [HarmonyPatch(typeof(CampaignAI), nameof(CampaignAI.CheckAirfieldLaunchAirstrikeOnMobile))]
        [HarmonyPatch(typeof(CampaignAI), nameof(CampaignAI.CheckCarrierLaunchAirstrikeOnLocation))]
        [HarmonyPatch(typeof(CampaignAI), nameof(CampaignAI.OnPlayerSpotted))]
        [HarmonyPatch(typeof(CampaignAI), nameof(CampaignAI.CheckUnsafeLocations))]
        [HarmonyPatch(typeof(CampaignManager), nameof(CampaignManager.CheckAISeaIntercept))]
        private static bool SkipVoid() => !ModState.MultiplayerActive;

        // CreateAIMobileSea: the AI's task forces themselves. Besides the AI's own decisions (already off above), vanilla
        // CampaignManager.TakeOverMapLocation also calls it when the player takes one of the AI's primary targets (a
        // "PrimaryLost" counter-attack force). In MP that gave Player 2 a free, unnamed 9-ship task force when the host
        // captured such a base (user test 2026-11-29). Blocking the creation itself covers every caller.
        [HarmonyPrefix]
        [HarmonyPatch(typeof(CampaignAI), nameof(CampaignAI.CheckAirfieldLaunchFighterAirSupport))]
        [HarmonyPatch(typeof(CampaignAI), nameof(CampaignAI.OnRequestAirCover))]
        [HarmonyPatch(typeof(CampaignAI), nameof(CampaignAI.CreateAIMobileSea))]
        private static bool SkipBool(ref bool __result)
        {
            if (!ModState.MultiplayerActive) return true;
            __result = false;
            return false;
        }
    }
}
