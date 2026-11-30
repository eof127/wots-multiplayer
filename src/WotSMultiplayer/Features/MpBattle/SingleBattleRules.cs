using System.Collections.Generic;

namespace WotSMultiplayer.Features.MpBattle
{
    /// <summary>What kind of non-campaign battle is about to start on this PC (D58).</summary>
    internal enum SingleBattleKind : byte
    {
        Other = 0,       // museum and anything else: never shared
        Mission = 1,     // historical mission (SINGLE MISSION list)
        Custom = 2,      // custom battle (the CUSTOM BATTLE editor, vanilla SkirmishManager)
        SavedBattle = 3, // a battle saved mid-fight (Load in the mission list)
        Training = 4,    // training missions (tutorials)
    }

    internal enum SingleStartVerdict
    {
        SinglePlayer,   // nobody else in the room (or a kind that is never shared): vanilla, untouched
        Share,          // host with Player 2 ready: both play it
        RefuseNotReady, // host: Player 2 hasn't pressed Ready
        RefuseNotHost,  // Player 2 / a subordinate in a room: only the host starts battles
        RefuseSaved,    // saved battles can't be shared yet (C11)
        RefuseBusy,     // a multiplayer campaign or battle is already running
    }

    /// <summary>
    /// Single battles in multiplayer (D58), game-independent rules (tested in tests/RulesTests/SingleBattleTests.cs).
    /// </summary>
    internal static class SingleBattleRules
    {
        /// <param name="inRoom">someone else is connected (host: Player 2 or a subordinate; others: the host)</param>
        /// <param name="lobby">the room is at the setup stage (no MP campaign or battle running)</param>
        internal static SingleStartVerdict Decide(SingleBattleKind kind, bool inRoom, bool isHost, bool player2Connected,
                                                  bool player2Ready, bool lobby)
        {
            if (!inRoom) return SingleStartVerdict.SinglePlayer;
            if (kind == SingleBattleKind.Training || kind == SingleBattleKind.Other) return SingleStartVerdict.SinglePlayer;
            if (!isHost) return SingleStartVerdict.RefuseNotHost;
            if (!lobby) return SingleStartVerdict.RefuseBusy;
            if (kind == SingleBattleKind.SavedBattle) return SingleStartVerdict.RefuseSaved;
            if (!player2Connected || !player2Ready) return SingleStartVerdict.RefuseNotReady;
            return SingleStartVerdict.Share;
        }

        /// <summary>
        /// A mission file's lines after the first (the battle definition): "unitIndex=cellVariables" per pre-damaged ship, the
        /// index counting Map.allMapUnits. Parsed like vanilla (EngagementData.ApplyEngagementData): split on '=', exactly two
        /// parts, an integer index; anything else is skipped.
        /// </summary>
        internal static List<KeyValuePair<int, string>> ParsePreDamage(IList<string> lines)
        {
            var result = new List<KeyValuePair<int, string>>();
            if (lines == null) return result;
            foreach (string line in lines)
            {
                if (string.IsNullOrEmpty(line)) continue;
                string[] parts = line.Split('=');
                if (parts.Length != 2) continue;
                int index;
                if (!int.TryParse(parts[0].Trim(), out index) || index < 0) continue;
                result.Add(new KeyValuePair<int, string>(index, parts[1]));
            }
            return result;
        }

        /// <summary>The display title of a mission from the theatre's list ("file=Title=day,month,year=description"), or the file name.</summary>
        internal static string MissionTitle(IList<string> listLines, string file)
        {
            if (listLines != null && !string.IsNullOrEmpty(file))
            {
                foreach (string raw in listLines)
                {
                    if (raw == null) continue;
                    string line = raw.TrimStart('﻿');
                    if (!line.StartsWith(file + "=")) continue;
                    string[] parts = line.Split('=');
                    if (parts.Length > 1 && parts[1].Trim().Length > 0) return parts[1].Trim();
                }
            }
            return string.IsNullOrEmpty(file) ? "Single battle" : file;
        }
    }
}
