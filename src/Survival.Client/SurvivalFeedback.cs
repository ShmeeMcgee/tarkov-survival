using System;
using Comfort.Common;
using EFT.Communications;
using EFT.UI;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Native Tarkov feedback for Survival actions: the game's own notification toasts and UI sounds instead of a plain
    // status box. Successes (built, fitted, placed, saved, gathered) get a normal toast and a confirming sound; refusals
    // and failures get Tarkov's warning toast and error sound. Neutral hints (selection, harvest progress) stay in the
    // on-screen notice. Every call is best-effort: if the game UI is not ready, the caller's own notice is used.
    internal static class SurvivalFeedback
    {
        internal enum Kind { Neutral, Success, Failure }

        private static readonly string[] FailureWords =
        {
            "failed", "can't", "cannot", "could not", "needs", "refused", "unavailable", "obstructed", "depleted",
            "occupied", "insufficient", "not enough", "aim at", "stand on", "see the bepinex log", "see the log", "only on"
        };

        internal static Kind Classify(string message)
        {
            if (string.IsNullOrEmpty(message)) return Kind.Neutral;
            string text = message.ToLowerInvariant();
            if (text.Contains("selected") || text.Contains("then build")) return Kind.Neutral;   // instructions, not results
            foreach (string word in FailureWords) if (text.Contains(word)) return Kind.Failure;
            if (text.Contains(" built.") || text.Contains("fitted.") || text.Contains("placed.") || text.Contains("saved.") ||
                text.StartsWith("gathered", StringComparison.Ordinal) || text.Contains("crafted") || text.Contains("demolished."))
                return Kind.Success;
            return Kind.Neutral;
        }

        // Shows a native toast + sound for successes and failures. Returns false for neutral messages (or when the
        // native UI is unavailable) so the caller keeps its own notice.
        internal static int Toasts;   // QA counter
        internal static bool Report(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return false;
            var kind = Classify(message);
            Toasts++;
            try
            {
                // Neutral information (piece selected, instructions) is a plain native notification with a soft click,
                // so nothing is drawn as a separate text box any more.
                if (kind == Kind.Neutral)
                {
                    NotificationManager.DisplayMessageNotification(message, ENotificationDurationType.Default, ENotificationIconType.Default, null);
                    Sound(EUISoundType.ButtonBottomBarClick);
                }
                else if (kind == Kind.Success)
                {
                    NotificationManager.DisplayMessageNotification(message, ENotificationDurationType.Default, ENotificationIconType.Default, null);
                    Sound(message.StartsWith("Gathered", StringComparison.Ordinal) ? EUISoundType.MenuStock :
                          message.StartsWith("Workbench", StringComparison.Ordinal) ? EUISoundType.RepairComplete : EUISoundType.MenuInstallModGear);
                }
                else
                {
                    NotificationManager.DisplayWarningNotification(message, ENotificationDurationType.Default);
                    Sound(EUISoundType.ErrorMessage);
                }
                return true;
            }
            catch (Exception) { return false; }
        }

        // In-world sounds from Tarkov's own clips, played through the game's 3D audio (BetterAudio, so the game's volume
        // settings apply): hammer hits when a piece is built, wood falling when one is demolished, old wooden door sounds.
        private static readonly System.Collections.Generic.Dictionary<string, AudioClip> clips = new System.Collections.Generic.Dictionary<string, AudioClip>(StringComparer.Ordinal);
        private static float nextClipScan;
        private static int hammerToggle;
        internal static string LastWorldSound;   // QA

        private static AudioClip Clip(string name)
        {
            if (clips.TryGetValue(name, out var clip) && clip != null) return clip;
            if (Time.realtimeSinceStartup < nextClipScan) return null;
            nextClipScan = Time.realtimeSinceStartup + 30f;
            foreach (var loaded in Resources.FindObjectsOfTypeAll<AudioClip>())
                if (loaded != null && !clips.ContainsKey(loaded.name) &&
                    (loaded.name.StartsWith("hammer_hit_wall", StringComparison.Ordinal) || loaded.name.StartsWith("door_wood_old_", StringComparison.Ordinal) ||
                     loaded.name.StartsWith("body_drop_wood_", StringComparison.Ordinal) || loaded.name == "doow_wood_break_fail" ||
                     loaded.name.StartsWith("amb_scary_wood_cracking_", StringComparison.Ordinal)))
                    clips[loaded.name] = loaded;
            return clips.TryGetValue(name, out clip) ? clip : null;
        }

        internal static void WorldSound(string clipName, Vector3 position, float volume = .8f)
        {
            try
            {
                var clip = Clip(clipName);
                if (clip == null || !Singleton<BetterAudio>.Instantiated) return;
                Singleton<BetterAudio>.Instance.PlayAtPoint(position, clip, 35f, BetterAudio.AudioSourceGroupType.Collisions, 35, volume);
                LastWorldSound = clipName;
            }
            catch (Exception) { }
        }

        // Chopping: Tarkov's wood-thump clips (a kicked wooden door, thin wood drops) for each hit; wood cracking when a tree goes.
        internal static void Chop(Vector3 position) => WorldSound((hammerToggle++ % 3) == 0 ? "doow_wood_break_fail" : "body_drop_wood_thin_0" + (1 + (hammerToggle % 4)), position, .85f);
        internal static void TreeCrack(Vector3 position) => WorldSound("amb_scary_wood_cracking_" + (1 + (hammerToggle++ % 7)), position, 1f);
        internal static void Hammer(Vector3 position) => WorldSound((hammerToggle++ & 1) == 0 ? "hammer_hit_wall1" : "hammer_hit_wall2", position);
        internal static void WoodFall(Vector3 position) => WorldSound("body_drop_wood_0" + (1 + (hammerToggle++ % 4)), position, .9f);
        internal static void Door(Vector3 position, bool open) => WorldSound(open ? "door_wood_old_open" : "door_wood_old_close", position, .7f);

        internal static void Sound(EUISoundType sound)
        {
            try { if (Singleton<GUISounds>.Instantiated) Singleton<GUISounds>.Instance.PlayUISound(sound); }
            catch (Exception) { }
        }
    }
}
