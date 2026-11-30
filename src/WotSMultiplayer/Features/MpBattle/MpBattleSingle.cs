using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using WotSMultiplayer.Core;
using WotSMultiplayer.Features.MpCampaign;
using WotSMultiplayer.Net;
using WotSMultiplayer.Ui;

namespace WotSMultiplayer.Features.MpBattle
{
    /// <summary>
    /// Single battles in multiplayer (D58, v0.29): historical missions (SINGLE MISSION) and custom battles (the CUSTOM BATTLE
    /// editor, vanilla SkirmishManager), fought live by both players with the campaign battles' machinery (MpBattle).
    ///   61 SingleBattleStart host→all {flags, terrain pixel coords, gzip(EngagementData JSON), mission pre-damage lines,
    ///      orders text, title}
    ///   62 SingleBattleQuit  Player 2→host {reason: 0 quit, 1 couldn't join}: the battle ends for both (C8)
    ///   63 LobbyStatus       host→others {text}: what the host is doing ("choosing a historical mission"...)
    /// Flow: in a room with Player 2 Ready, the host starts a mission or custom battle with the game's own screens. In a prefix
    /// of EngagementData.Setup (the mission file is loaded and the sides switched by then, so the host's own units are faction 0)
    /// the host turns multiplayer mode on and sends the battle; Player 2's copy leaves its menu and builds the same battle with
    /// sides swapped (MpBattle.ClientEnter). From there it is a normal MP battle: both press Start, snapshots, orders, speed
    /// votes, retreat rules, action report. Multiplayer mode is on only while the shared battle runs: the host's QuitMission
    /// (closing the report, Quit) ends it for both, back to the main menu (mission) or the editor (custom battle) for the host,
    /// the main menu for Player 2; the room stays open.
    /// </summary>
    internal static partial class MpBattle
    {
        private const byte MsgSingleStart = 61, MsgSingleQuit = 62, MsgLobbyStatus = 63;
        private const byte SingleFlagCustom = 1;
        private const int MaxPreDamageLines = 512;

        /// <summary>A shared single battle (historical mission or custom battle) is running on this PC.</summary>
        internal static bool SingleActive;
        internal static bool SingleIsCustom;
        internal static string SingleTitle = "";
        /// <summary>Not the host: what the host is doing (setup window).</summary>
        internal static string LobbyStatus = "";

        private static string hostLobbyStatus = "";
        private static List<KeyValuePair<int, string>> pendingPreDamage; // client: the mission's damaged ships, applied during setup
        private static bool clientLeavingByHost;  // client: QuitMission because the host ended the battle (no quit message back)
        private static bool showSetupAtMenu;      // back at the main menu after a single battle → setup window
        private static bool hostQuitPending;      // host: Player 2 quit, end the battle once it has finished loading
        private static float notAtMenuSince = -1f;

        private static void InitSingle()
        {
            NetSession s = Multiplayer.Session;
            s.OnGameMessage += OnSingleMessage;
            s.OnConnected += () => { if (Multiplayer.Session.IsHost) SendLobbyStatus(); else LobbyStatus = ""; };
            s.OnSubordinateConnected += SendLobbyStatus;
            s.OnDisconnected += OnSingleDisconnected;
        }

        // ---------- rules context ----------

        private static bool InRoom()
        {
            NetSession s = Multiplayer.Session;
            return s.IsHost ? s.IsConnected || s.HasSubordinates() : s.IsConnected;
        }

        private static bool Lobby() => MpCampaign.MpCampaign.Phase == MpPhase.Lobby && !ModState.MultiplayerActive;

        /// <summary>A button is about to start a non-campaign battle: refuse it (with a toast) when the room's rules say so.</summary>
        internal static bool SingleStartGate(SingleBattleKind kind)
        {
            NetSession s = Multiplayer.Session;
            SingleStartVerdict v = SingleBattleRules.Decide(kind, InRoom(), s.IsHost, s.IsConnected, MpCampaign.MpCampaign.ClientReady, Lobby());
            switch (v)
            {
                case SingleStartVerdict.RefuseNotReady:
                    Toasts.Show($"Waiting for {PeerLabel("Player 2")} to press Ready in the multiplayer setup window " +
                                "(MULTIPLAYER on the main menu). To play this battle alone, leave the room first.", 9f);
                    return false;
                case SingleStartVerdict.RefuseNotHost:
                    Toasts.Show("In a multiplayer room the host starts the battles; press Ready in the setup window and wait for them. " +
                                "To play alone, leave the room first.", 9f);
                    return false;
                case SingleStartVerdict.RefuseSaved:
                    Toasts.Show("Saved battles can't be played in multiplayer yet. To play this one alone, leave the room first.", 9f);
                    return false;
                case SingleStartVerdict.RefuseBusy:
                    Toasts.Show("A multiplayer campaign or battle is already running.", 6f);
                    return false;
                default:
                    if (v == SingleStartVerdict.Share) Plugin.Log.LogInfo($"MP single battle: {kind} will be shared with {PeerLabel("Player 2")}");
                    return true;
            }
        }

        /// <summary>What the battle being set up right now is (prefix of EngagementData.Setup).</summary>
        private static SingleBattleKind CurrentKind()
        {
            EngagementManager em = EngagementManager.instance;
            EngagementData ed = em != null ? em.engagementData : null;
            if (ed == null || ed.isCampaignEngagement) return SingleBattleKind.Other;
            if (!string.IsNullOrEmpty(em.saveDataPath)) return SingleBattleKind.SavedBattle;
            MenuSystem ms = MenuSystem.instance;
            SelectType st = ms != null ? ms.selectType : SelectType.Campaign;
            if (st == SelectType.Single) return SingleBattleKind.Mission; // (mission files may carry a stale isSkirmishEncounter)
            if (ed.isSkirmishEncounter) return SingleBattleKind.Custom;
            if (st == SelectType.Training) return SingleBattleKind.Training;
            if (st == SelectType.Load_Combat) return SingleBattleKind.SavedBattle;
            return SingleBattleKind.Other;
        }

        // ---------- host ----------

        /// <summary>Host, prefix of EngagementData.Setup: a historical mission or custom battle with Player 2 ready → share it.</summary>
        internal static void HostMaybeShareSingle()
        {
            NetSession s = Multiplayer.Session;
            if (!s.IsHost || HostActive || ClientActive || SingleActive) return;
            SingleBattleKind kind = CurrentKind();
            if (SingleBattleRules.Decide(kind, InRoom(), true, s.IsConnected, MpCampaign.MpCampaign.ClientReady, Lobby()) != SingleStartVerdict.Share)
                return; // refusals happen at the buttons (SingleStartGate); everything else is single-player
            try { HostShareSingle(kind); }
            catch (Exception e)
            {
                Plugin.Log.LogError("MP single battle: sharing the battle failed: " + e);
                Toasts.Show("Sharing the battle failed (" + e.Message + "); it runs as a single-player battle.", 10f);
                SingleActive = HostActive = false;
                ModState.MultiplayerActive = false;
            }
        }

        private static void HostShareSingle(SingleBattleKind kind)
        {
            string[] preDamage = new string[0];
            string orders = "", title = "Custom battle";
            MenuSystem ms = MenuSystem.instance;
            if (kind == SingleBattleKind.Mission && ms != null)
            {
                string theatre = ms.theatreFolderNames[ms.currentTheatre];
                string file = ms.selectionFileNames[ms.currentSelectedIndex];
                string[] lines = AssetLoader.instance.ImportText("missions/" + theatre + "/" + file + ".txt");
                if (lines != null && lines.Length > 1)
                {
                    int n = Math.Min(lines.Length - 1, MaxPreDamageLines);
                    preDamage = new string[n];
                    Array.Copy(lines, 1, preDamage, 0, n);
                }
                if (ms.currentSelectedIndex < ms.selectionTextDescriptions.Count) orders = ms.selectionTextDescriptions[ms.currentSelectedIndex] ?? "";
                try { title = SingleBattleRules.MissionTitle(AssetLoader.instance.ImportText("language/missions/" + theatre + ".txt"), file); }
                catch (Exception) { title = file; }
            }

            // multiplayer mode from here on: the MP battle patches (no AI for Player 2's units, neutral difficulty...) apply
            // while vanilla sets the battle up
            ModState.MultiplayerActive = true;
            SingleActive = true;
            SingleIsCustom = kind == SingleBattleKind.Custom;
            SingleTitle = title;
            hostQuitPending = false;
            HostActive = true;
            pendingCapture = false;
            hostReady = guestReady = false;
            TeamLocks.BattleReset();
            DcReset();
            GuestRulesReset();
            ControlEchoReset();
            RetreatReset();
            ReportReset();

            EngagementData ed = EngagementManager.instance.engagementData;
            JObject j = MiniJson.ParseObject(JsonUtility.ToJson(ed));
            SnapshotCodec.StripObjectRefs(j);
            byte[] packed = SnapshotCodec.Pack(MiniJson.Write(j));
            int[] px = TerrainTiles.instance != null && TerrainTiles.instance.xyPixelCoord != null ? TerrainTiles.instance.xyPixelCoord : new int[0];
            byte flags = SingleIsCustom ? SingleFlagCustom : (byte)0;
            SendBattleAll(MsgSingleStart, Protocol.Build(w =>
            {
                w.Write(flags);
                w.Write(px.Length);
                foreach (int v in px) w.Write(v);
                w.Write(packed.Length);
                w.Write(packed);
                w.Write(preDamage.Length);
                foreach (string line in preDamage) w.Write(line ?? "");
                w.Write(orders);
                w.Write(title);
            }));
            MpCampaign.MpCampaign.ClientReady = false; // C10: Player 2 presses Ready again before the next battle
            MpCampaign.MpCampaign.MarkDirty();
            SetHostLobbyStatus("The host started: " + title);
            MpSetupWindow.Visible = false;
            Plugin.Log.LogInfo($"MP single battle: shared '{title}' ({kind}, {ed.unitGroups.Count} groups, {packed.Length / 1024} KB, " +
                               $"{preDamage.Length} pre-damage line(s))");
            Toasts.Show($"Multiplayer battle: {title}. {PeerLabel("Player 2")} commands the other side. Press Start when ready: the battle " +
                        "begins when both players have pressed it.", 10f);
        }

        /// <summary>Host, message 62: Player 2 quit the battle (or couldn't join) → it ends for both (C8).</summary>
        private static void HostOnSingleQuit(byte reason)
        {
            if (!SingleActive || !HostActive) return;
            string who = PeerLabel("Player 2");
            EngagementAI ai = EngagementAI.instance;
            if (ai != null && ai.combatOver) return; // already over: the host closes its own report
            Toasts.Show(reason == 1 ? $"{who} couldn't join the battle (not at the main menu), so it ends."
                                    : $"{who} quit the battle, so it ends for both players.", 10f);
            Plugin.Log.LogInfo($"MP single battle: Player 2 {(reason == 1 ? "couldn't join" : "quit")}, ending the battle");
            hostQuitPending = true; // SingleUpdate ends it once vanilla's setup has finished
        }

        private static void SetHostLobbyStatus(string text)
        {
            if (text == hostLobbyStatus) return;
            hostLobbyStatus = text ?? "";
            SendLobbyStatus();
        }

        private static void SendLobbyStatus()
        {
            NetSession s = Multiplayer.Session;
            if (!s.IsHost) return;
            byte[] p = Protocol.Build(w => w.Write(hostLobbyStatus ?? ""));
            if (s.IsConnected) s.SendGame(MsgLobbyStatus, p);
            s.SendGameToSubordinates(MsgLobbyStatus, p);
        }

        /// <summary>Host: a vanilla battle screen opened (mission list / custom battle editor) while someone is in the room.</summary>
        internal static void HostOpenedBattleScreen(bool custom)
        {
            if (!Multiplayer.Session.IsHost || !InRoom() || !Lobby()) return;
            SetHostLobbyStatus(custom ? "The host is building a custom battle." : "The host is choosing a historical mission.");
        }

        // ---------- client ----------

        private static void OnSingleMessage(byte type, byte[] payload)
        {
            if (type < MsgSingleStart || type > MsgLobbyStatus) return;
            try
            {
                using (var r = Protocol.Reader(payload))
                {
                    if (Multiplayer.Session.IsHost)
                    {
                        if (type == MsgSingleQuit) HostOnSingleQuit(r.ReadByte());
                        return;
                    }
                    if (type == MsgLobbyStatus)
                    {
                        LobbyStatus = CleanText(r.ReadString(), 200);
                        if (LobbyStatus.Length > 0) MpSetupWindow.ShowSingleTab();
                        return;
                    }
                    if (type != MsgSingleStart) return;
                    byte flags = r.ReadByte();
                    int n = r.ReadInt32();
                    if (n < 0 || n > 16) throw new ArgumentException("bad pixel-coordinate count " + n);
                    var px = new int[n];
                    for (int i = 0; i < n; i++) px[i] = r.ReadInt32();
                    int len = r.ReadInt32();
                    if (len < 0 || len > Protocol.MaxFrameBytes) throw new ArgumentException("bad battle definition size " + len);
                    byte[] packed = r.ReadBytes(len);
                    int lines = r.ReadInt32();
                    if (lines < 0 || lines > MaxPreDamageLines) throw new ArgumentException("bad pre-damage line count " + lines);
                    var pre = new string[lines];
                    for (int i = 0; i < lines; i++) pre[i] = r.ReadString();
                    string orders = CleanText(r.ReadString(), 4000);
                    string title = CleanText(r.ReadString(), 200);
                    ClientEnterSingle(flags, px, SnapshotCodec.Unpack(packed), pre, orders, title);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("MP single battle message " + type + " failed: " + e);
            }
        }

        /// <summary>Text from the other PC shown in the UI: no rich-text tags or control characters, bounded length.</summary>
        private static string CleanText(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var b = new System.Text.StringBuilder(Math.Min(s.Length, max));
            foreach (char c in s)
            {
                if (b.Length >= max) break;
                if (c == '<' || c == '>') b.Append(c == '<' ? '(' : ')');
                else if (c == '\n' || !char.IsControl(c)) b.Append(c);
            }
            return b.ToString();
        }

        private static bool AtAnyMenu()
        {
            MenuSystem ms = MenuSystem.instance;
            return ms != null && ms.gameObject.activeInHierarchy;
        }

        private static void ClientEnterSingle(byte flags, int[] px, string json, string[] preDamage, string orders, string title)
        {
            NetSession s = Multiplayer.Session;
            if (ClientActive || SingleActive || ModState.MultiplayerActive || MpCampaign.MpCampaign.Phase != MpPhase.Lobby || !AtAnyMenu())
            {
                Plugin.Log.LogWarning($"MP single battle: can't join '{title}' here (not at a menu, or already in a game)");
                Toasts.Show($"The host started a battle ({title}), but you are not at the main menu: you can join the next one.", 10f);
                if (!s.IsSubordinate) s.SendGame(MsgSingleQuit, Protocol.Build(w => w.Write((byte)1)));
                return;
            }
            ModState.MultiplayerActive = true;
            SingleActive = true;
            SingleIsCustom = (flags & SingleFlagCustom) != 0;
            SingleTitle = title;
            clientLeavingByHost = false;
            MpCampaign.MpCampaign.ClientReady = false; // C10 (the host cleared its copy)
            MpSetupWindow.Visible = false;
            LobbyStatus = "";
            MenuSystem ms = MenuSystem.instance;
            try
            {
                // what vanilla's Start does before a battle from the menus (MenuSystem.StartSelection)
                if (ms.manualDownload != null) ms.manualDownload.SetActive(false);
                if (ms.campaignSettings != null) ms.campaignSettings.SetActive(false);
                if (ms.videoPlayer != null) ms.videoPlayer.Stop();
            }
            catch (Exception e) { Plugin.Log.LogWarning("MP single battle: leaving the menu: " + e.Message); }
            // a neutral selection type: vanilla's mission / tutorial / museum / saved-battle branches of the battle setup read
            // MenuSystem's own lists, which on this copy belong to whatever was browsed last
            ms.selectType = SelectType.Campaign;
            pendingPreDamage = SingleBattleRules.ParsePreDamage(preDamage);
            ClientEnter(json, px, single: true);
            if (CombatInterface.instance != null && CombatInterface.instance.ordersText != null) CombatInterface.instance.ordersText.text = orders;
        }

        /// <summary>
        /// Client, prefix of Map.SortPlayerUnits (the end of vanilla's battle setup): a historical mission's pre-damaged ships,
        /// like vanilla does on the host at the same step (EngagementData.ApplyEngagementData, mission file lines 2+).
        /// </summary>
        internal static void ClientApplyPreDamage()
        {
            List<KeyValuePair<int, string>> list = pendingPreDamage;
            if (list == null || !ClientActive || !SingleActive) return;
            Map map = Map.instance;
            EngagementData ed = EngagementData.instance;
            if (map == null || ed == null || map.allMapUnits == null || map.allMapUnits.Count == 0) return; // units not created yet
            pendingPreDamage = null;
            int applied = 0;
            foreach (KeyValuePair<int, string> kv in list)
            {
                if (kv.Key >= map.allMapUnits.Count) continue;
                try
                {
                    Unit u = map.allMapUnits[kv.Key] != null ? map.allMapUnits[kv.Key].thisUnit : null;
                    if (u == null || u.damageableSea == null) continue;
                    ed.ApplyLoadedCellVariables(u.damageableSea, kv.Value);
                    applied++;
                }
                catch (Exception e) { Plugin.Log.LogWarning($"MP single battle: pre-damage of unit {kv.Key} failed: {e.Message}"); }
            }
            if (list.Count > 0) Plugin.Log.LogInfo($"MP single battle: applied the mission's damage to {applied} of {list.Count} ship(s)");
        }

        /// <summary>Prefix of CombatInterface.QuitMission(false): Player 2 leaving a battle that isn't over → it ends for both (C8).</summary>
        internal static void SingleQuitting()
        {
            if (!SingleActive || !ClientActive || clientLeavingByHost || Multiplayer.Session.IsSubordinate) return;
            EngagementAI ai = EngagementAI.instance;
            if (ai != null && ai.combatOver) return; // closing the report after the battle: nothing to tell
            Multiplayer.Session.SendGame(MsgSingleQuit, Protocol.Build(w => w.Write((byte)0)));
            Toasts.Show("You quit the battle, so it ends for both players.", 8f);
            Plugin.Log.LogInfo("MP single battle: quit by Player 2");
        }

        private static void OnSingleDisconnected(string reason)
        {
            if (!SingleActive) return;
            if (Multiplayer.Session.IsHost)
            {
                if (HostActive)
                    Toasts.Show($"{PeerLabel("Player 2")} disconnected ({reason}). Their ships keep their last orders; quit the battle when you like.", 12f);
                return;
            }
            if (!ClientActive) { SingleEnded(); return; }
            if (ActionReport.instance != null && ActionReport.instance.gameObject.activeSelf)
            {
                Toasts.Show("The connection to the host ended (" + reason + "). Press Continue on your report to return to the main menu.", 10f);
                clientLeavingByHost = true;
                return;
            }
            Toasts.Show("The connection to the host ended (" + reason + "): back to the main menu.", 10f);
            clientLeavingByHost = true;
            try { CombatInterface.instance.QuitMission(false); }
            catch (Exception e) { Plugin.Log.LogError("MP single battle: leaving after the disconnect failed: " + e); SingleEnded(); }
        }

        // ---------- both ----------

        /// <summary>The shared battle is over on this PC (MpBattle.HostEnded / ClientCleanup, from QuitMission): MP mode off.</summary>
        private static void SingleEnded()
        {
            if (!SingleActive) return;
            SingleActive = false;
            hostQuitPending = false;
            pendingPreDamage = null;
            ModState.MultiplayerActive = false;
            MpCampaign.MpCampaign.ClientReady = false;
            MpCampaign.MpCampaign.MarkDirty();
            showSetupAtMenu = true;
            if (Multiplayer.Session.IsHost) SetHostLobbyStatus("");
            Plugin.Log.LogInfo("MP single battle: over; multiplayer mode is off until the next battle");
        }

        /// <summary>Every frame (Plugin.Update), also outside multiplayer mode: the lobby side of single battles.</summary>
        internal static void SingleUpdate()
        {
            NetSession s = Multiplayer.Session;
            if (hostQuitPending && HostActive && SingleActive && SetupDepth == 0 && LoadScreen.loadComplete)
            {
                hostQuitPending = false;
                try { CombatInterface.instance.QuitMission(false); }
                catch (Exception e) { Plugin.Log.LogError("MP single battle: ending the battle failed: " + e); }
            }
            if (SingleActive) return;
            bool atMenu = MpCampaign.MpCampaign.AtMainMenu();
            if (showSetupAtMenu && atMenu)
            {
                showSetupAtMenu = false;
                if (InRoom())
                {
                    MpSetupWindow.Visible = true;
                    MpSetupWindow.ShowSingleTab();
                }
            }
            if (s.IsHost && hostLobbyStatus.Length > 0 && atMenu) SetHostLobbyStatus("");
            // Player 2: Ready counts only while at the main menu (C10), so nobody is pulled into a battle from another screen
            if (!s.IsHost && !s.IsSubordinate && s.IsConnected && MpCampaign.MpCampaign.ClientReady && MpCampaign.MpCampaign.Phase == MpPhase.Lobby)
            {
                if (atMenu) notAtMenuSince = -1f;
                else if (notAtMenuSince < 0f) notAtMenuSince = Time.realtimeSinceStartup;
                else if (Time.realtimeSinceStartup - notAtMenuSince > 1f)
                {
                    notAtMenuSince = -1f;
                    MpCampaign.MpCampaign.ClientSetReady(false);
                    Toasts.Show("You are not ready any more: you left the main menu. Press Ready in the multiplayer setup window when you are back.", 9f);
                }
            }
            else notAtMenuSince = -1f;
        }
    }

    // ---------- patches ----------

    /// <summary>Host: share a historical mission or custom battle when it is set up (D58).</summary>
    [HarmonyPatch(typeof(EngagementData), nameof(EngagementData.Setup))]
    internal static class MpSingleSharePatch
    {
        private static void Prefix() => MpBattle.HostMaybeShareSingle();
    }

    /// <summary>The mission list's Start (and Load): the room's rules for single battles (D58, C11).</summary>
    [HarmonyPatch(typeof(MenuSystem), nameof(MenuSystem.StartSelection))]
    internal static class MpSingleMenuGatePatch
    {
        private static bool Prefix(MenuSystem __instance)
        {
            SelectType t = __instance.selectType;
            if (t != SelectType.Single && t != SelectType.Load_Combat) return true;
            return MpBattle.SingleStartGate(t == SelectType.Single ? SingleBattleKind.Mission : SingleBattleKind.SavedBattle);
        }
    }

    /// <summary>The custom battle editor's start (GenerateEngagement(enterWorld: false) only saves the setup).</summary>
    [HarmonyPatch(typeof(SkirmishManager), nameof(SkirmishManager.GenerateEngagement))]
    internal static class MpSingleCustomGatePatch
    {
        private static bool Prefix(bool enterWorld) => !enterWorld || MpBattle.SingleStartGate(SingleBattleKind.Custom);
    }

    /// <summary>Host: tell the others which battle screen the host is on.</summary>
    [HarmonyPatch]
    internal static class MpSingleLobbyStatusPatches
    {
        [HarmonyPostfix]
        [HarmonyPatch(typeof(MenuSystem), nameof(MenuSystem.OpenMission))]
        private static void Missions(bool training)
        {
            if (!training) MpBattle.HostOpenedBattleScreen(custom: false);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(SkirmishManager), nameof(SkirmishManager.StartSkirmish))]
        private static void Custom() => MpBattle.HostOpenedBattleScreen(custom: true);
    }

    /// <summary>Client: a historical mission's pre-damaged ships (vanilla applies them on the host at this step).</summary>
    [HarmonyPatch(typeof(Map), nameof(Map.SortPlayerUnits))]
    internal static class MpSinglePreDamagePatch
    {
        private static void Prefix() => MpBattle.ClientApplyPreDamage();
    }

    /// <summary>Player 2's Quit in a single battle ends it for both (C8).</summary>
    [HarmonyPatch(typeof(CombatInterface), nameof(CombatInterface.QuitMission))]
    internal static class MpSingleQuitPatch
    {
        private static void Prefix(bool confirm)
        {
            if (!confirm) MpBattle.SingleQuitting();
        }
    }
}
