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
    // back a fixed amount of hydration; the barrel then needs a while to fill again (per barrel, for this raid only).
    internal static class RainBarrel
    {
        internal static ConfigEntry<bool> Enabled;
        internal const float Gives = 25f, RefillSeconds = 600f;
        private static readonly Dictionary<string, float> readyAt = new Dictionary<string, float>(StringComparer.Ordinal);
        internal static int Drinks;   // QA counter

        // A piece's root sits at the world origin with its parts placed in world space: tell barrels apart by their body.
        private static string Key(Transform barrel)
        {
            var body = barrel.Find("Barrel body");
            var at = body != null ? body.position : barrel.position;
            return Mathf.RoundToInt(at.x * 10) + ":" + Mathf.RoundToInt(at.y * 10) + ":" + Mathf.RoundToInt(at.z * 10);
        }

        internal static Transform Root(Transform hit)
        {
            for (var node = hit; node != null; node = node.parent)
                if (node.name == "Survival deployable barrel") return node;
            return null;
        }

        // Seconds until this barrel can be drunk from again (0 = now).
        internal static float Wait(Transform barrel) =>
            readyAt.TryGetValue(Key(barrel), out float at) ? Mathf.Max(0f, at - Time.realtimeSinceStartup) : 0f;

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
                health.ChangeHydration(Gives);
                readyAt[Key(barrel)] = Time.realtimeSinceStartup + RefillSeconds;
                var water = barrel.Find("Barrel water");
                if (water != null) (water.GetComponent<WaterLevel>() ?? water.gameObject.AddComponent<WaterLevel>()).Drunk(RefillSeconds);
                Drinks++;
                NotificationManager.DisplayMessageNotification("You drink from the rain barrel. Water +" + Mathf.RoundToInt(Gives) + ".", ENotificationDurationType.Default, ENotificationIconType.Default, null);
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
