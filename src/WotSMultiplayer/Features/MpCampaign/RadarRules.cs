using System;

namespace WotSMultiplayer.Features.MpCampaign
{
    /// <summary>
    /// D60 (user, 2026-11-30): radar early warning on the campaign map, pure parts. A task force with air-search radar sees
    /// enemy aircraft within its full radar range (user choice: no cap), reduced like vanilla's campaign radar
    /// (CampaignManager.CheckMobileEncounters: air radar strength × the sea state's radar modifier, × the rain penalty).
    /// </summary>
    internal static class RadarRules
    {
        /// <summary>Game minutes after which an air group that dropped off radar counts as a new contact again.</summary>
        internal const double ForgetMinutes = 30.0;

        /// <summary>Radar range in km against aircraft (0 = no air-search radar).</summary>
        internal static float RangeKm(float airRadarStrength, float seaStateModifier, bool rainOrStorm, float rainPenalty)
        {
            if (airRadarStrength <= 0f) return 0f;
            float r = airRadarStrength * Clamp01(seaStateModifier);
            if (rainOrStorm) r *= Clamp01(rainPenalty);
            return r;
        }

        /// <summary>A contact is announced when first seen, or again after it was off every radar of that side for a while.</summary>
        internal static bool IsNewContact(bool seenBefore, double minutesSinceLastSeen) => !seenBefore || minutesSinceLastSeen > ForgetMinutes;

        /// <summary>Lone planes (scouts) get a notice but don't slow the game; groups of 2+ do.</summary>
        internal static bool SlowsGame(int planes) => planes >= 2;

        /// <summary>One of 8 compass directions ("north", "northeast", ...) for a vector given as east and north parts.</summary>
        internal static string Compass(float east, float north)
        {
            if (Math.Abs(east) < 1e-9f && Math.Abs(north) < 1e-9f) return "overhead";
            double deg = Math.Atan2(east, north) * 180.0 / Math.PI;
            if (deg < 0) deg += 360.0;
            string[] names = { "north", "northeast", "east", "southeast", "south", "southwest", "west", "northwest" };
            return names[(int)Math.Floor((deg + 22.5) / 45.0) % 8];
        }

        /// <summary>
        /// East and north parts of a step on the campaign map (WMSK map coordinates: x = longitude / 360, y = latitude / 180),
        /// in the same unit, for Compass: east is shortened by cos(latitude).
        /// </summary>
        internal static void MapStep(float x0, float y0, float x1, float y1, out float east, out float north)
        {
            double lat = (y0 + y1) * 0.5 * 180.0 * Math.PI / 180.0;
            east = (float)((x1 - x0) * 360.0 * Math.Cos(lat));
            north = (y1 - y0) * 180f;
        }

        /// <summary>The notice text.</summary>
        internal static string Notice(string taskForce, int planes, float km, string direction)
        {
            string what = planes <= 1 ? "a single enemy aircraft" : "enemy aircraft";
            string where = direction == "overhead" || km < 1f ? "overhead" : $"{km:0} km to the {direction}";
            return $"Radar: {taskForce} detects {what} {where}.";
        }

        private static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;
    }
}
