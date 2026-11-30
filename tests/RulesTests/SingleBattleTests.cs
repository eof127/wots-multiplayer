using System;
using System.Collections.Generic;
using WotSMultiplayer.Features.MpBattle;

/// <summary>Tests for single battles in multiplayer (D58): who may start what, and mission file parsing.</summary>
internal static class SingleBattleTests
{
    public static void Run(Action<bool, string> check)
    {
        const SingleBattleKind M = SingleBattleKind.Mission, C = SingleBattleKind.Custom;

        // nobody in the room: always vanilla
        check(SingleBattleRules.Decide(M, inRoom: false, isHost: true, player2Connected: false, player2Ready: false, lobby: true) == SingleStartVerdict.SinglePlayer,
              "single: alone (or hosting an empty room) → single-player");
        check(SingleBattleRules.Decide(SingleBattleKind.SavedBattle, false, false, false, false, true) == SingleStartVerdict.SinglePlayer,
              "single: alone, a saved battle → single-player");

        // host in a room
        check(SingleBattleRules.Decide(M, true, true, true, true, true) == SingleStartVerdict.Share, "single: host + Player 2 ready → mission shared");
        check(SingleBattleRules.Decide(C, true, true, true, true, true) == SingleStartVerdict.Share, "single: host + Player 2 ready → custom battle shared");
        check(SingleBattleRules.Decide(M, true, true, true, false, true) == SingleStartVerdict.RefuseNotReady, "single: Player 2 not ready → refused");
        check(SingleBattleRules.Decide(C, true, true, false, false, true) == SingleStartVerdict.RefuseNotReady,
              "single: only subordinates in the room (no Player 2) → refused");
        check(SingleBattleRules.Decide(SingleBattleKind.SavedBattle, true, true, true, true, true) == SingleStartVerdict.RefuseSaved,
              "single: saved battles aren't shared yet (C11)");
        check(SingleBattleRules.Decide(M, true, true, true, true, false) == SingleStartVerdict.RefuseBusy,
              "single: a campaign/battle already running → refused");
        check(SingleBattleRules.Decide(SingleBattleKind.Training, true, true, true, true, true) == SingleStartVerdict.SinglePlayer,
              "single: training missions stay single-player");
        check(SingleBattleRules.Decide(SingleBattleKind.Other, true, true, true, true, true) == SingleStartVerdict.SinglePlayer,
              "single: museum/other stays single-player");

        // Player 2 / subordinates in a room
        check(SingleBattleRules.Decide(M, true, false, true, true, true) == SingleStartVerdict.RefuseNotHost, "single: Player 2 can't start a mission in a room");
        check(SingleBattleRules.Decide(C, true, false, true, false, true) == SingleStartVerdict.RefuseNotHost, "single: ... nor a custom battle");
        check(SingleBattleRules.Decide(SingleBattleKind.Training, true, false, true, false, true) == SingleStartVerdict.SinglePlayer,
              "single: Player 2 may still run a training mission");

        // mission pre-damage lines (vanilla format: unitIndex=cells, exactly one '=')
        var pd = SingleBattleRules.ParsePreDamage(new[]
        {
            "0=0,0,9|{\"isDestroyed\":true}|2,0,9|{\"isDestroyed\":true}",
            "",
            "3=1,1,1",
            "x=1",        // not a number
            "4=a=b",      // two '=' → skipped like vanilla
            "-1=2",       // negative
            " 7 =cells",
        });
        check(pd.Count == 3, "single: pre-damage keeps the 3 valid lines (got " + pd.Count + ")");
        check(pd.Count == 3 && pd[0].Key == 0 && pd[0].Value.StartsWith("0,0,9|") && pd[1].Key == 3 && pd[2].Key == 7 && pd[2].Value == "cells",
              "single: pre-damage index and cells parsed");
        check(SingleBattleRules.ParsePreDamage(null).Count == 0, "single: no pre-damage lines");

        // mission titles from the theatre list
        var list = new List<string>
        {
            "﻿sundastrait=Sunda Strait=1,3,1942=Allied cruisers stumble into a convoy.",
            "savoisland=Savo Island=8,8,1942=In response to US landings...",
            "savoisland2=Savo Island (part 2)=9,8,1942=...",
        };
        check(SingleBattleRules.MissionTitle(list, "savoisland") == "Savo Island", "single: mission title by file name");
        check(SingleBattleRules.MissionTitle(list, "sundastrait") == "Sunda Strait", "single: title on the first line (BOM)");
        check(SingleBattleRules.MissionTitle(list, "midway3") == "midway3", "single: unknown mission → file name");
        check(SingleBattleRules.MissionTitle(null, "") == "Single battle", "single: nothing known → generic title");
    }
}
