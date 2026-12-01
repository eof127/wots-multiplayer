using System;
using System.Collections.Generic;

namespace WotSMultiplayer.Features.MpBattle
{
    /// <summary>One battle group's start position on the sea plane (world units, 10 m each).</summary>
    internal sealed class StartGroup
    {
        public float X, Z;
        public bool Air;
        public int Side;

        public StartGroup(float x, float z, bool air, int side) { X = x; Z = z; Air = air; Side = side; }
    }

    /// <summary>
    /// D59 (user, 2026-11-30): in multiplayer campaign battles, aircraft that start near the other side's ships start at
    /// least a minimum distance (default 15 km) from them, so the defender's CAP and AA have time to react (tester report:
    /// "dive bombers spawn right on top of my head"). That happened when a strike met the defender's CAP over its fleet
    /// (plane-vs-plane encounters only fire within ~9 km) or was launched close by. An air group is moved only if it is
    /// nearer to an enemy ship group than to any of its own side's ship groups, so CAP over its own fleet stays put. It is
    /// pushed straight out from the nearest enemy ship group, keeping its bearing. Pure geometry, no game types.
    /// </summary>
    internal static class AirStartRules
    {
        /// <summary>Moves the air groups that start too close to enemy ships; returns how many moved.</summary>
        internal static int PushAirGroupsOut(IList<StartGroup> groups, float minDistance)
        {
            if (groups == null || minDistance <= 0f) return 0;
            int moved = 0;
            foreach (StartGroup a in groups)
            {
                if (!a.Air) continue;
                StartGroup enemy = Nearest(groups, a, enemySide: true);
                if (enemy == null) continue;
                float dEnemy = Dist(a, enemy.X, enemy.Z);
                if (dEnemy >= minDistance) continue;
                StartGroup friend = Nearest(groups, a, enemySide: false);
                if (friend != null && Dist(a, friend.X, friend.Z) < dEnemy) continue; // over its own fleet (CAP, escort)

                float dx = a.X - enemy.X, dz = a.Z - enemy.Z;
                if (dx * dx + dz * dz < 1f)
                {
                    // right above the ships: away from the centre of all the enemy's ships, else due north
                    float cx, cz;
                    if (EnemyShipCentre(groups, a.Side, out cx, out cz)) { dx = a.X - cx; dz = a.Z - cz; }
                    if (dx * dx + dz * dz < 1f) { dx = 0f; dz = 1f; }
                }
                float len = (float)Math.Sqrt(dx * dx + dz * dz);
                a.X = enemy.X + dx / len * minDistance;
                a.Z = enemy.Z + dz / len * minDistance;

                // another enemy ship group may now be too close: step out from it as well (a few rounds are plenty)
                for (int round = 0; round < 6; round++)
                {
                    StartGroup e2 = Nearest(groups, a, enemySide: true);
                    float d2 = Dist(a, e2.X, e2.Z);
                    if (d2 >= minDistance - 0.01f) break;
                    float ex = a.X - e2.X, ez = a.Z - e2.Z;
                    if (ex * ex + ez * ez < 1f) { ex = dx; ez = dz; }
                    float l2 = (float)Math.Sqrt(ex * ex + ez * ez);
                    a.X = e2.X + ex / l2 * minDistance;
                    a.Z = e2.Z + ez / l2 * minDistance;
                }
                moved++;
            }
            return moved;
        }

        /// <summary>Nearest ship group of the other side (enemySide) or of the same side, or null.</summary>
        private static StartGroup Nearest(IList<StartGroup> groups, StartGroup a, bool enemySide)
        {
            StartGroup best = null;
            float bestD = float.MaxValue;
            foreach (StartGroup g in groups)
            {
                if (g == a || g.Air || (g.Side != a.Side) != enemySide) continue;
                float d = Dist(a, g.X, g.Z);
                if (d < bestD) { bestD = d; best = g; }
            }
            return best;
        }

        private static bool EnemyShipCentre(IList<StartGroup> groups, int side, out float cx, out float cz)
        {
            cx = cz = 0f;
            int n = 0;
            foreach (StartGroup g in groups)
                if (!g.Air && g.Side != side) { cx += g.X; cz += g.Z; n++; }
            if (n == 0) return false;
            cx /= n; cz /= n;
            return true;
        }

        private static float Dist(StartGroup a, float x, float z)
        {
            float dx = a.X - x, dz = a.Z - z;
            return (float)Math.Sqrt(dx * dx + dz * dz);
        }
    }
}
