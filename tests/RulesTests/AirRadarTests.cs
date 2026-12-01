using System;
using System.Collections.Generic;
using WotSMultiplayer.Features.MpBattle;
using WotSMultiplayer.Features.MpCampaign;

/// <summary>Tests for v0.30: strike start distance (D59) and radar early warning (D60).</summary>
internal static class AirRadarTests
{
    private const float Km = 100f; // world units per km

    private static float D(StartGroup a, float x, float z) => (float)Math.Sqrt((a.X - x) * (a.X - x) + (a.Z - z) * (a.Z - z));

    public static void Run(Action<bool, string> check)
    {
        // --- D59 ---
        // the CAP case from the tester log: P2's ships at the origin, P2's CAP 1 km off, the host's bombers 2 km from the CAP
        var ships = new StartGroup(0f, 0f, false, 1);
        var cap = new StartGroup(0f, 1f * Km, true, 1);
        var strike = new StartGroup(0f, 3f * Km, true, 0);
        var list = new List<StartGroup> { ships, cap, strike };
        int moved = AirStartRules.PushAirGroupsOut(list, 15f * Km);
        check(moved == 1 && Math.Abs(D(strike, 0f, 0f) - 15f * Km) < 1f, "air start: strike 3 km from enemy ships → 15 km");
        check(Math.Abs(strike.X) < 0.01f && strike.Z > 0f, "air start: strike keeps its bearing (pushed straight out)");
        check(cap.X == 0f && cap.Z == 1f * Km, "air start: CAP over its own fleet stays put");
        check(ships.X == 0f && ships.Z == 0f, "air start: ship groups never move");

        // already far enough: nothing changes
        var far = new StartGroup(20f * Km, 0f, true, 0);
        list = new List<StartGroup> { new StartGroup(0f, 0f, false, 1), far };
        check(AirStartRules.PushAirGroupsOut(list, 15f * Km) == 0 && far.X == 20f * Km, "air start: strike 20 km out is left alone");

        // no enemy ships in the battle (plane vs plane only): nothing changes
        var a1 = new StartGroup(0f, 0f, true, 0);
        var a2 = new StartGroup(2f * Km, 0f, true, 1);
        list = new List<StartGroup> { a1, a2 };
        check(AirStartRules.PushAirGroupsOut(list, 15f * Km) == 0 && a2.X == 2f * Km, "air start: air vs air only → unchanged");

        // the attacker's own carrier is nearer than the enemy fleet → it is over its own fleet, stays
        var own = new StartGroup(-2f * Km, 0f, false, 0);
        var plane = new StartGroup(0f, 0f, true, 0);
        var enemyFleet = new StartGroup(6f * Km, 0f, false, 1);
        list = new List<StartGroup> { own, plane, enemyFleet };
        check(AirStartRules.PushAirGroupsOut(list, 15f * Km) == 0 && plane.X == 0f, "air start: planes nearer their own ships than the enemy's stay");

        // two enemy fleets: the strike ends up at least 15 km from both
        var e1 = new StartGroup(0f, 0f, false, 1);
        var e2 = new StartGroup(10f * Km, 0f, false, 1);
        var s2 = new StartGroup(4f * Km, 1f * Km, true, 0);
        list = new List<StartGroup> { e1, e2, s2 };
        AirStartRules.PushAirGroupsOut(list, 15f * Km);
        check(D(s2, e1.X, e1.Z) >= 15f * Km - 1f && D(s2, e2.X, e2.Z) >= 15f * Km - 1f, "air start: clear of every enemy ship group");

        // right on top of the ships: still moved out to 15 km (some direction)
        var top = new StartGroup(0f, 0f, true, 0);
        list = new List<StartGroup> { new StartGroup(0f, 0f, false, 1), top };
        AirStartRules.PushAirGroupsOut(list, 15f * Km);
        check(Math.Abs(D(top, 0f, 0f) - 15f * Km) < 1f, "air start: directly overhead → moved out to 15 km");

        // 0 = off
        var off = new StartGroup(1f * Km, 0f, true, 0);
        list = new List<StartGroup> { new StartGroup(0f, 0f, false, 1), off };
        check(AirStartRules.PushAirGroupsOut(list, 0f) == 0 && off.X == 1f * Km, "air start: distance 0 = off");

        // --- scouts (v0.30) ---
        var tf = new EncounterSide { IsAir = false, Count = 5 };
        var jake = new EncounterSide { IsAir = true, LeadIsScout = true, LeadIsAir = true, AllScouts = true, Count = 1 };
        var scouts3 = new EncounterSide { IsAir = true, LeadIsScout = true, LeadIsAir = true, AllScouts = true, Count = 3 };
        var lonePatrol = new EncounterSide { IsAir = true, LeadIsAir = true, Count = 1 };           // e.g. a modded PBY
        var fighters = new EncounterSide { IsAir = true, LeadIsAir = true, LeadIsFighter = true, Count = 12 };
        var bombers = new EncounterSide { IsAir = true, LeadIsAir = true, Count = 8 };
        check(EncounterRules.ScoutRule(tf, jake) == ScoutHandling.Ignore && EncounterRules.ScoutRule(jake, tf) == ScoutHandling.Ignore,
              "scouts: scout vs ships is ignored automatically, both directions");
        check(EncounterRules.ScoutRule(jake, scouts3) == ScoutHandling.Ignore, "scouts: scout vs scouts → ignored");
        check(EncounterRules.ScoutRule(bombers, lonePatrol) == ScoutHandling.Ignore, "scouts: a lone patrol plane counts as a scout");
        check(EncounterRules.ScoutRule(fighters, jake) == ScoutHandling.HostFightersIntercept, "scouts: host fighters intercept P2's scout");
        check(EncounterRules.ScoutRule(lonePatrol, fighters) == ScoutHandling.GuestFightersIntercept, "scouts: P2's fighters intercept the host's lone plane");
        check(EncounterRules.ScoutRule(tf, bombers) == ScoutHandling.None && EncounterRules.ScoutRule(fighters, bombers) == ScoutHandling.None,
              "scouts: no scouts → the normal two-player encounter");
        check(EncounterRules.ScoutsShotDown(12, 1) && !EncounterRules.ScoutsShotDown(4, 1) && EncounterRules.ScoutsShotDown(5, 1),
              "scouts: shot down when fighters outnumber them by more than 3 (vanilla rule)");

        // --- D60 ---
        check(RadarRules.RangeKm(0f, 1f, false, 0.5f) == 0f, "radar: no air-search radar → no range");
        check(Math.Abs(RadarRules.RangeKm(230f, 1f, false, 0.5f) - 230f) < 0.01f, "radar: full range in calm weather (no cap)");
        check(Math.Abs(RadarRules.RangeKm(90f, 0.8f, true, 0.5f) - 36f) < 0.01f, "radar: sea state 0.8 and rain 0.5 → 90 km becomes 36 km");
        check(RadarRules.IsNewContact(false, 0) && !RadarRules.IsNewContact(true, 5) && RadarRules.IsNewContact(true, 31),
              "radar: announced when first seen and again after 30 min off radar");
        check(!RadarRules.SlowsGame(1) && RadarRules.SlowsGame(2) && RadarRules.SlowsGame(12), "radar: lone planes don't slow the game, groups do");
        check(RadarRules.Compass(0f, 1f) == "north" && RadarRules.Compass(1f, 1f) == "northeast" && RadarRules.Compass(1f, 0f) == "east" &&
              RadarRules.Compass(0f, -1f) == "south" && RadarRules.Compass(-1f, -1f) == "southwest" && RadarRules.Compass(-1f, 0.1f) == "west",
              "radar: compass directions");
        float east, north;
        RadarRules.MapStep(0.44f, -0.05f, 0.45f, -0.06f, out east, out north); // Solomons area: a step east and south
        check(east > 0f && north < 0f && RadarRules.Compass(east, north) == "southeast", "radar: map step → southeast");
        check(RadarRules.Notice("SAG", 12, 84.6f, "southeast") == "Radar: SAG detects enemy aircraft 85 km to the southeast.", "radar: notice text (group)");
        check(RadarRules.Notice("TF 11", 1, 40f, "north") == "Radar: TF 11 detects a single enemy aircraft 40 km to the north.", "radar: notice text (lone plane)");
    }
}
