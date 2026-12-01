using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using WorldMapStrategyKit;
using WotSMultiplayer.Core;
using WotSMultiplayer.Features.TimeControl;

namespace WotSMultiplayer.Features.MpCampaign
{
    /// <summary>
    /// D60 (user, 2026-11-30; tester request "if ships have AS Radar ... detect aircraft inbound with it so they can either
    /// change course or put up CAP"): on the campaign map, a task force with air-search radar spots enemy air groups within
    /// its radar range (RadarRules.RangeKm, full range). The group shows on that side's map like any spotted contact
    /// (vanilla spotted timer: trackAirForSeconds, refreshed while in range), the side gets a notice with distance and
    /// direction plus vanilla's "spotted aircraft" sound, and a group of 2+ planes slows the game to the default speed (60x).
    /// It never starts a battle: encounters keep vanilla's ranges. Vanilla has no such step: forces only spot each other
    /// when an encounter fires, and bases spot around themselves (CheckLandSpotMobileObject).
    /// Host only (it runs the campaign), MP campaign only, after vanilla's 1-minute check; [Campaign] MpRadarEarlyWarning.
    /// </summary>
    internal static class MpRadarWarning
    {
        // per side (0 = host, 1 = Player 2): enemy air group → game time it was last on that side's radar
        private static readonly Dictionary<GameObjectAnimator, DateTime>[] lastSeen =
            { new Dictionary<GameObjectAnimator, DateTime>(), new Dictionary<GameObjectAnimator, DateTime>() };

        internal static void Reset()
        {
            lastSeen[0].Clear();
            lastSeen[1].Clear();
        }

        internal static void HostScan()
        {
            CampaignManager cm = CampaignManager.instance;
            CampaignInterface ci = CampaignInterface.instance;
            if (cm == null || ci == null || cm.campaignData == null || WeatherManager.instance == null || Config.instance == null) return;
            DateTime now = ci.dateTime;
            bool slow = false;
            for (int side = 0; side < 2; side++)
            {
                List<GameObjectAnimator> own = side == 0 ? cm.playerMobile : cm.otherMobile;
                List<GameObjectAnimator> enemy = side == 0 ? cm.otherMobile : cm.playerMobile;
                foreach (GameObjectAnimator air in enemy)
                {
                    if (air == null || air.mobileMapObject == null) continue;
                    MobileMapObject a = air.mobileMapObject;
                    if (a.type != 1 || a.unitPrefabs == null || a.unitPrefabs.Count == 0) continue;
                    if (a.postEngagementTimer > 0f) continue; // just fought: fades out first (vanilla, D54)

                    GameObjectAnimator by = null;
                    float byKm = float.MaxValue;
                    foreach (GameObjectAnimator ship in own)
                    {
                        if (ship == null || ship.mobileMapObject == null) continue;
                        MobileMapObject s = ship.mobileMapObject;
                        if (s.type != 0 || s.airDetectionBaseRange <= 0f) continue;
                        float range = RangeAt(s, ship.currentMap2DLocation);
                        if (range <= 0f) continue;
                        float km = cm.GetDistanceInMetresBetweenMapObjects(ship.currentMap2DLocation, air.currentMap2DLocation) / 1000f;
                        if (km <= range && km < byKm) { byKm = km; by = ship; }
                    }
                    if (by == null) continue;

                    Spot(cm, ci, a);
                    DateTime last;
                    bool seen = lastSeen[side].TryGetValue(air, out last);
                    lastSeen[side][air] = now;
                    if (!RadarRules.IsNewContact(seen, seen ? (now - last).TotalMinutes : 0.0)) continue;

                    float east, north;
                    RadarRules.MapStep(by.currentMap2DLocation.x, by.currentMap2DLocation.y, air.currentMap2DLocation.x, air.currentMap2DLocation.y, out east, out north);
                    string msg = RadarRules.Notice(by.mobileMapObject.mobileName, a.unitPrefabs.Count, byKm, RadarRules.Compass(east, north));
                    TimeControlDriver.NoticeForTeam(side, msg, "SpottedAir");
                    Plugin.Log.LogInfo($"MP radar (D60): {(side == 0 ? "host" : "Player 2")}'s '{by.mobileMapObject.mobileName}' detects " +
                                       $"'{a.mobileName}' ({a.unitPrefabs.Count} planes) at {byKm:0} km");
                    if (RadarRules.SlowsGame(a.unitPrefabs.Count)) slow = true;
                }
            }
            if (slow) TimeControlDriver.CampaignRules.SlowToDefaultAfterInterruption("Radar: enemy aircraft");

            if (lastSeen[0].Count + lastSeen[1].Count > 64)
                foreach (var d in lastSeen)
                {
                    var stale = new List<GameObjectAnimator>();
                    foreach (var kv in d) if (kv.Key == null || (now - kv.Value).TotalMinutes > RadarRules.ForgetMinutes * 4) stale.Add(kv.Key);
                    foreach (var k in stale) d.Remove(k);
                }
        }

        /// <summary>The force's radar range against aircraft (km) in the weather at its position (vanilla modifiers).</summary>
        private static float RangeAt(MobileMapObject s, Vector2 pos)
        {
            WeatherManager wm = WeatherManager.instance;
            int idx = wm.GetMapObjectWeatherCellIndex(pos);
            if (idx < 0 || idx >= wm.weatherCells.Count) return RadarRules.RangeKm(s.airDetectionBaseRange, 1f, false, 1f);
            WeatherCell c = wm.weatherCells[idx];
            float[] mods = Config.instance.seaStateRadarModifier;
            float mod = mods != null && c.seaState >= 0 && c.seaState < mods.Length ? mods[c.seaState] : 1f;
            return RadarRules.RangeKm(s.airDetectionBaseRange, mod, c.isRaining || c.isSnowing || c.isStorm, Config.instance.rainRadarMaxPenalty);
        }

        /// <summary>Vanilla SpotContact's bookkeeping without its pause, message and AI hooks.</summary>
        private static void Spot(CampaignManager cm, CampaignInterface ci, MobileMapObject a)
        {
            a.spottedTimer = Mathf.Max(a.spottedTimer, Utilities.GetMaxSpotTime(a));
            if (!cm.spottedContacts.Contains(a)) cm.spottedContacts.Add(a);
            if (a.currentFaction != 0) ci.SetContactColor(a);
        }
    }

    /// <summary>Host: radar early warning after vanilla's 1-minute campaign check (D60).</summary>
    [HarmonyPatch(typeof(CampaignManager), "Check1Min")]
    internal static class MpRadarWarningPatch
    {
        private static void Postfix()
        {
            if (!CampaignSync.IsHostRunning || !Plugin.MpRadarEarlyWarning.Value) return;
            try { MpRadarWarning.HostScan(); }
            catch (Exception e) { Plugin.Log.LogWarning("MP radar warning failed: " + e.Message); }
        }
    }
}
