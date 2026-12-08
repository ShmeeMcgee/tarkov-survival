using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using EFT;
using EFT.HealthSystem;
using EFT.Communications;
using EFT.UI;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // The water barrel is more than dressing: look at it from close by and press the door key to drink. One drink gives
    // back a fixed amount of hydration; the barrel then needs a while to fill again (per barrel; the time is saved, so a restart does not refill it).
    internal static class RainBarrel
    {
        internal static ConfigEntry<bool> Enabled;
        // Edition balance (Dec 3): the Soft edition keeps the generous barrel; the standard (hardcore) edition still
        // drinks, but less per drink and the barrel takes longer to fill, so it supports a base without replacing water.
        internal static float Gives => SurvivalProfile.IsSoft ? 25f : 15f;
        internal static float RefillSeconds => SurvivalProfile.IsSoft ? 600f : 900f;
        // When each barrel is full again, in real (UTC) seconds, kept on disk (Dec 3) so a restart does not refill it.
        private static Dictionary<string, double> readyAt;
        private static string ReadyPath => System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "barrels.txt");
        private static double Now => (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        // Seasons (Dec 7): while it rains, barrels that are filling fill twice as fast (each second of rain takes one
        // extra second off their wait). Saved at most once a minute.
        private static float rainSaveAt;
        internal static int RainFilled;   // QA: seconds taken off by rain
        internal static void Rain(float seconds)
        {
            var ready = Ready(); double now = Now; bool changed = false;
            foreach (var key in new List<string>(ready.Keys))
                if (ready[key] > now) { ready[key] = Math.Max(now, ready[key] - seconds); changed = true; RainFilled += (int)seconds; }
            if (changed && Time.realtimeSinceStartup >= rainSaveAt) { rainSaveAt = Time.realtimeSinceStartup + 60f; SaveReady(); }
        }

        private static Dictionary<string, double> Ready()
        {
            if (readyAt != null) return readyAt;
            readyAt = new Dictionary<string, double>(StringComparer.Ordinal);
            try
            {
                if (System.IO.File.Exists(ReadyPath))
                    foreach (var line in System.IO.File.ReadAllLines(ReadyPath))
                    {
                        int split = line.LastIndexOf('=');
                        if (split > 0 && double.TryParse(line.Substring(split + 1), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double at))
                            readyAt[line.Substring(0, split)] = at;
                    }
            }
            catch (Exception) { }
            return readyAt;
        }
        private static void SaveReady()
        {
            try
            {
                double now = Now; var lines = new List<string>();
                foreach (var pair in Ready()) if (pair.Value > now) lines.Add(pair.Key + "=" + pair.Value.ToString("F0", System.Globalization.CultureInfo.InvariantCulture));
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(ReadyPath));
                string temp = ReadyPath + ".tmp";
                System.IO.File.WriteAllLines(temp, lines);
                if (System.IO.File.Exists(ReadyPath)) System.IO.File.Delete(ReadyPath);
                System.IO.File.Move(temp, ReadyPath);
            }
            catch (Exception) { }
        }
        internal static int Drinks;   // QA counter

        // A piece's root sits at the world origin with its parts placed in world space: tell barrels apart by their body
        // (and by map, now that the times are saved).
        private static string Key(Transform barrel)
        {
            var body = barrel.Find("Barrel body");
            var at = body != null ? body.position : barrel.position;
            string map = "";
            try { map = Comfort.Common.Singleton<GameWorld>.Instance?.LocationId ?? ""; } catch (Exception) { }
            return map + ":" + Mathf.RoundToInt(at.x * 10) + ":" + Mathf.RoundToInt(at.y * 10) + ":" + Mathf.RoundToInt(at.z * 10);
        }

        internal static Transform Root(Transform hit)
        {
            for (var node = hit; node != null; node = node.parent)
                if (node.name == "Survival deployable barrel") return node;
            return null;
        }

        // Seconds until this barrel can be drunk from again (0 = now).
        internal static float Wait(Transform barrel) =>
            Ready().TryGetValue(Key(barrel), out double at) ? (float)Math.Max(0d, at - Now) : 0f;

        internal static bool On => Enabled == null || Enabled.Value;

        // Called when the door key goes down outside build mode.
        internal static void TryDrink(Player player)
        {
            try
            {
                if (!On || player == null || !(player.HealthController is ActiveHealthController health) || !health.IsAlive) return;
                var camera = RaidAim.CameraFor(player);
                if (camera == null || !RaidAim.TryHit(RaidAim.CenterRay(camera), player, 3f, out var hit)) return;
                var barrel = Root(hit.collider.transform);
                if (barrel == null) return;
                float wait = Wait(barrel);
                if (wait > 0f)
                {
                    SurvivalFeedback.Report("The barrel is empty - it needs about " + Mathf.CeilToInt(wait / 60f) + " min to fill again.");
                    return;
                }
                if (health.Hydration.Current >= health.Hydration.Maximum - 1f)
                {
                    NotificationManager.DisplayMessageNotification("You are not thirsty.", ENotificationDurationType.Default, ENotificationIconType.Default, null);
                    return;
                }
                float gives = Gives, refill = RefillSeconds;
                health.ChangeHydration(gives);
                Ready()[Key(barrel)] = Now + refill;
                SaveReady();
                var water = barrel.Find("Barrel water");
                if (water != null) (water.GetComponent<WaterLevel>() ?? water.gameObject.AddComponent<WaterLevel>()).Drunk(refill);
                Drinks++;
                NotificationManager.DisplayMessageNotification("You drink from the water barrel. Water +" + Mathf.RoundToInt(gives) + ".", ENotificationDurationType.Default, ENotificationIconType.Default, null);
                SurvivalFeedback.Sound(EUISoundType.MenuStock);
            }
            catch (Exception) { }
        }
    }

    // The water in a barrel: a pale sky reflection when full; right after a drink the barrel shows its dark empty
    // inside, which brightens back to water over the refill time. (The barrel's top is closed, so the level cannot sink.)
    internal sealed class WaterLevel : MonoBehaviour
    {
        internal static readonly Color Full = new Color(.24f, .32f, .36f), Empty = new Color(.035f, .028f, .022f);
        private float from, until; private MaterialPropertyBlock block;
        internal void Drunk(float refill) { from = Time.realtimeSinceStartup; until = from + refill; enabled = true; Paint(0f); }
        // After a load: a barrel still filling picks up where its saved time says.
        private void Start()
        {
            try
            {
                var root = RainBarrel.Root(transform);
                float wait = root != null ? RainBarrel.Wait(root) : 0f;
                if (wait <= 0f) { enabled = false; return; }
                float refill = Mathf.Max(wait, RainBarrel.RefillSeconds);
                until = Time.realtimeSinceStartup + wait; from = until - refill;
                Paint(Mathf.Clamp01(1f - wait / refill));
            }
            catch (Exception) { enabled = false; }
        }
        private void Paint(float t)
        {
            var renderer = GetComponent<Renderer>(); if (renderer == null) return;
            block = block ?? new MaterialPropertyBlock();
            block.SetColor("_Color", Color.Lerp(Empty, Full, t * t));
            renderer.SetPropertyBlock(block);
        }
        private void Update()
        {
            float t = Mathf.Clamp01((Time.realtimeSinceStartup - from) / Mathf.Max(1f, until - from));
            Paint(t);
            if (t >= 1f) enabled = false;
        }
    }
}
