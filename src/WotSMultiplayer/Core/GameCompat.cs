using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace WotSMultiplayer.Core
{
    /// <summary>
    /// Is the installed game the build this mod supports? GitHub report 2026-11-28: two players on another game build (their
    /// Assembly-CSharp.dll differed from 1.09a, most likely the previous version 1.08h5 that Steam's "betas" tab keeps for
    /// mod users) got one failed Harmony target, which aborted PatchAll (17 of 152 patches applied: the AI kept running
    /// Player 2's forces), and Player 2's map never updated (a member that is private in their build). Now:
    ///   - every patch class is applied on its own (Plugin.ApplyPatches) and failures are collected here;
    ///   - on a build whose hash isn't known, CompatScanner lists the members we use that the game lacks;
    ///   - any failure switches multiplayer off with an explanation (MULTIPLAYER window, a toast at the main menu);
    ///     single-player keeps whatever loaded. A new, unknown build with no problems found is allowed, with a note.
    /// </summary>
    internal static class GameCompat
    {
        /// <summary>The game version players need (shown in messages).</summary>
        internal const string SupportedVersion = "1.09a";

        /// <summary>SHA256 of Assembly-CSharp.dll builds this mod version was made and tested with → their version name.</summary>
        private static readonly Dictionary<string, string> KnownBuilds = new Dictionary<string, string>
        {
            { "A51D4F345EF4EB6CA49D5C1DA489B963E50C7BD8D0196F20755B562F4D46BC9C", "1.09a" }, // Steam live since 2026-03-27
        };

        internal static readonly List<string> FailedPatches = new List<string>();
        internal static readonly List<string> MissingMembers = new List<string>();
        private static bool mainMenuSeen;

        internal static bool KnownBuild => Plugin.GameAssemblyHash != null && KnownBuilds.ContainsKey(Plugin.GameAssemblyHash);

        /// <summary>Parts of the mod failed to load on this game build: multiplayer is off.</summary>
        internal static bool Incompatible => FailedPatches.Count > 0 || MissingMembers.Count > 0;

        /// <summary>The game's own version text (main menu), or null before the menu exists / if unreadable.</summary>
        internal static string GameVersion
        {
            get
            {
                try { return ReadGameVersion(); }
                catch (Exception) { return null; } // a build without the field: the exception comes when ReadGameVersion is compiled
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string ReadGameVersion() => MenuSystem.instance != null ? MenuSystem.instance.versionString : null;

        internal static void RecordPatchFailure(Type patchClass, Exception e)
        {
            Exception inner = e;
            while (inner.InnerException != null) inner = inner.InnerException;
            FailedPatches.Add(patchClass.Name + ": " + inner.Message);
        }

        /// <summary>After patching (Plugin.Awake): scan unknown builds and log the verdict.</summary>
        internal static void CheckAfterPatching()
        {
            string testDir = LaunchOptions.CompatManagedDir; // test option: check against an altered copy
            if (!KnownBuild || testDir != null)
            {
                try
                {
                    float t0 = Time.realtimeSinceStartup;
                    string managed = testDir ?? Path.Combine(Application.dataPath, "Managed");
                    MissingMembers.AddRange(CompatScanner.Scan(typeof(Plugin).Assembly.Location, managed));
                    Plugin.Log.LogInfo($"Game compatibility scan: {MissingMembers.Count} problem(s) in {(Time.realtimeSinceStartup - t0) * 1000f:0} ms");
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning("Game compatibility scan failed: " + e.Message);
                }
            }
            if (Incompatible)
            {
                Plugin.Log.LogError($"UNSUPPORTED GAME BUILD (Assembly-CSharp SHA256 {Plugin.GameAssemblyHash}). This mod version needs " +
                    $"War on the Sea {SupportedVersion}. Multiplayer is switched off; single-player keeps what loaded. " +
                    $"{FailedPatches.Count} patch group(s) failed, {MissingMembers.Count} game member(s) missing or not public:");
                foreach (string f in FailedPatches) Plugin.Log.LogError("  patch: " + f);
                int shown = 0;
                foreach (string m in MissingMembers)
                {
                    if (++shown > 60) { Plugin.Log.LogError($"  ... and {MissingMembers.Count - 60} more"); break; }
                    Plugin.Log.LogError("  member: " + m);
                }
            }
            else if (!KnownBuild)
                Plugin.Log.LogWarning($"Untested game build (Assembly-CSharp SHA256 {Plugin.GameAssemblyHash}); no problems found, multiplayer stays on. " +
                    $"This mod version was made for War on the Sea {SupportedVersion}.");
            else
                Plugin.Log.LogInfo($"Game build: War on the Sea {KnownBuilds[Plugin.GameAssemblyHash]} (supported).");
        }

        /// <summary>Main menu reached (the MULTIPLAYER button exists): log the game's version text, warn once if incompatible.</summary>
        internal static void OnMainMenu()
        {
            if (mainMenuSeen) return;
            mainMenuSeen = true;
            Plugin.Log.LogInfo($"Game version text: {GameVersion ?? "(unknown)"}");
            if (Incompatible)
                Ui.Toasts.Show("WotS Multiplayer: this War on the Sea build isn't supported, so multiplayer is switched off " +
                               "(single-player is unaffected). Open MULTIPLAYER for details.", 12f);
        }

        /// <summary>Why multiplayer is off, for the MULTIPLAYER window and toasts.</summary>
        internal static string IncompatibleMessage()
        {
            string version = GameVersion;
            return $"Multiplayer is switched off: this mod version needs War on the Sea {SupportedVersion} (the current Steam " +
                   $"version), but your game{(string.IsNullOrEmpty(version) ? "" : " (version " + version + ")")} is a different build, " +
                   $"so {FailedPatches.Count + MissingMembers.Count} part(s) of the mod could not load (listed in BepInEx\\LogOutput.log). " +
                   "Single-player is unaffected.\n\n" +
                   "To fix it: in Steam, right-click War on the Sea → Properties → Betas and choose \"None\" (the current version). " +
                   "If you use mods that replace Assembly-CSharp.dll, restore the original (Properties → Installed Files → " +
                   "Verify integrity of game files). Every player needs the same game version.";
        }

        /// <summary>Note for an unknown build that passed the scan (null when the build is known or incompatible).</summary>
        internal static string UntestedNote()
        {
            if (KnownBuild || Incompatible) return null;
            string version = GameVersion;
            return $"Untested War on the Sea build{(string.IsNullOrEmpty(version) ? "" : " (version " + version + ")")}: this mod " +
                   $"version was made for {SupportedVersion}. Everyone needs the same game version.";
        }

        /// <summary>Gate for hosting / joining: false (with a toast) when multiplayer is off.</summary>
        internal static bool MayPlayMultiplayer()
        {
            if (!Incompatible) return true;
            Ui.Toasts.Show("Multiplayer is switched off: this War on the Sea build isn't supported. Open MULTIPLAYER for details.", 8f);
            return false;
        }
    }
}
