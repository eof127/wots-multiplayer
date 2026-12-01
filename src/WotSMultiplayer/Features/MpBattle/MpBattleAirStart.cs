using System;
using System.Collections.Generic;
using UnityEngine;

namespace WotSMultiplayer.Features.MpBattle
{
    internal static partial class MpBattle
    {
        /// <summary>
        /// Host, campaign battles only (called from HostCapture, before the battle definition is sent and before the
        /// host's own InitialiseEngagement reads the groups): D59, aircraft near the other side's ships start at least
        /// [Battle] MpAirStrikeMinDistanceKm from them (AirStartRules). World units are 10 m.
        /// </summary>
        private static void HostApplyAirStart(EngagementData ed)
        {
            float km = Plugin.MpAirStrikeMinDistanceKm.Value;
            if (km <= 0f || ed == null || ed.unitGroups == null || ed.unitGroups.Count < 2) return;
            try
            {
                var data = new List<UnitGroupData>();
                var groups = new List<StartGroup>();
                foreach (string s in ed.unitGroups)
                {
                    UnitGroupData g = JsonUtility.FromJson<UnitGroupData>(s);
                    data.Add(g);
                    groups.Add(g == null ? new StartGroup(0f, 0f, false, -1)
                                         : new StartGroup(g.startPosition.x, g.startPosition.z, g.unitType == UnitType.Air, (int)g.faction));
                }
                var before = new List<Vector2>();
                foreach (StartGroup g in groups) before.Add(new Vector2(g.X, g.Z));

                int moved = AirStartRules.PushAirGroupsOut(groups, Mathf.Clamp(km, 1f, 40f) * 100f);
                if (moved == 0) return;
                for (int i = 0; i < groups.Count; i++)
                {
                    UnitGroupData g = data[i];
                    if (g == null || (Mathf.Approximately(groups[i].X, before[i].x) && Mathf.Approximately(groups[i].Z, before[i].y))) continue;
                    float from = before[i].magnitude, to = new Vector2(groups[i].X, groups[i].Z).magnitude;
                    g.startPosition = new Vector3(groups[i].X, g.startPosition.y, groups[i].Z);
                    ed.unitGroups[i] = JsonUtility.ToJson(g);
                    string name = g.unitPrefabs != null && g.unitPrefabs.Count > 0 ? g.unitPrefabs[0] : "?";
                    Plugin.Log.LogInfo($"MP battle: {(g.faction == Faction.Player ? "host" : "Player 2")} air group '{name}' x{(g.unitPrefabs != null ? g.unitPrefabs.Count : 0)} " +
                                       $"starts at least {km:0.#} km from the enemy ships (D59; {from / 100f:0.0} → {to / 100f:0.0} km from the battle centre)");
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("MP battle: air start distance (D59) skipped: " + e.Message);
            }
        }
    }
}
