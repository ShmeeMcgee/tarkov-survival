using System;
using Comfort.Common;
using EFT;
using EFT.HealthSystem;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Seasons in the building plugin (Dec 7 2026): the season chip on the HUD, winter cold and darker nights.
    // Winter cold (Shmees: mild): in winter, at night, outdoors and away from a fire, you slowly lose energy and water.
    // It never kills - it stops while energy or water is low - and a campfire you built (within 6 m) or any roof over
    // your head stops it at once. Darker nights lower the sky's night light and ambient so flashlights matter; the
    // game's own values are kept and put back when the setting is off or the map changes.
    internal static class SurvivalSeasons
    {
        private const float FireReach = 6f, TickSeconds = 10f, EnergyPerTick = .6f, WaterPerTick = .35f, Floor = 15f;
        private const float NightAmbient = .55f, NightLight = .7f, NightColour = .8f;

        internal static int Season = -1;            // QA: last season worked out
        internal static double DaysLeft;
        internal static bool Cold, Sheltered, NearFire, Raining;   // QA
        internal static float ColdDrained;          // QA: energy taken this session

        private static float nextCheck, nextTick, nextToast, coldSince = -1f;
        private static GUIStyle chip, plateTitle, plateLine;

        // Darker nights: the sky object of the current map and its untouched night values.
        private static TOD_Sky sky; private static int skyMap;
        private static float ambient0, light0, colour0; private static bool darkened;

        internal static void Update()
        {
            if (Time.time < nextCheck) return;
            nextCheck = Time.time + 1f;
            var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            var player = world?.MainPlayer;
            if (player == null || !SurvivalProfile.Matches(player.ProfileId)) { Season = -1; Cold = false; return; }
            var settings = SeasonClock.Load();
            Season = SeasonClock.Current(player.ProfileId, out DaysLeft);
            int hour = 12;
            try { if (world.GameDateTime != null) hour = world.GameDateTime.Calculate().Hour; } catch (Exception) { }
            bool night = hour >= 21 || hour < 6;
            Nights(world, settings.DarkerNights && Season >= 0);
            try
            {
                Raining = EFT.Weather.WeatherController.Instance != null && EFT.Weather.WeatherController.Instance.WeatherCurve != null &&
                          EFT.Weather.WeatherController.Instance.WeatherCurve.Rain > .1f;
                if (Raining && settings.RainFillsBarrels && Season >= 0) RainBarrel.Rain(1f);
            }
            catch (Exception) { Raining = false; }
            ColdTick(player, settings, night);
        }

        private static void ColdTick(Player player, SeasonClock.Settings settings, bool night)
        {
            bool was = Cold;
            Cold = false; Sheltered = false; NearFire = false;
            if (Season != 2 || !night || !string.Equals(settings.Cold, "Mild", StringComparison.OrdinalIgnoreCase)) { coldSince = -1f; return; }
            if (!(player.HealthController is ActiveHealthController health) || !health.IsAlive) return;
            var head = player.Position + Vector3.up * 1.7f;
            Sheltered = Physics.Raycast(head, Vector3.up, 15f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            NearFire = CampfireRest.NearFire(player.Position, FireReach);
            if (Sheltered || NearFire) { coldSince = -1f; return; }
            Cold = true;
            if (!was)
            {
                coldSince = Time.time; nextTick = Time.time + TickSeconds;
                if (Time.time >= nextToast) { nextToast = Time.time + 300f; SurvivalFeedback.Report("It's freezing out here. Get to a fire or under a roof."); }
            }
            if (Time.time < nextTick) return;
            nextTick = Time.time + TickSeconds;
            try
            {
                if (health.Energy.Current > Floor) { health.ChangeEnergy(-EnergyPerTick); ColdDrained += EnergyPerTick; }
                if (health.Hydration.Current > Floor) health.ChangeHydration(-WaterPerTick);
            }
            catch (Exception) { }
        }

        private static void Nights(GameWorld world, bool on)
        {
            int map = world.GetInstanceID();
            if (map != skyMap) { sky = null; darkened = false; skyMap = map; }
            if (sky == null) { sky = UnityEngine.Object.FindObjectOfType<TOD_Sky>(); if (sky == null) return; ambient0 = sky.Night.AmbientMultiplier; light0 = sky.Night.LightIntensity; colour0 = sky.Night.ColorMultiplier; }
            if (on == darkened) return;
            sky.Night.AmbientMultiplier = on ? ambient0 * NightAmbient : ambient0;
            sky.Night.LightIntensity = on ? light0 * NightLight : light0;
            sky.Night.ColorMultiplier = on ? colour0 * NightColour : colour0;
            darkened = on;
        }

        // Called from the building plugin's OnGUI.
        internal static void Draw()
        {
            if (Event.current.type != EventType.Repaint || Season < 0 || !Redeploy.Services.RespawnSessionState.IsInRaid) return;
            if (chip == null)
            {
                chip = new GUIStyle(SurvivalSkin.Notice) { fontSize = 13, alignment = TextAnchor.MiddleCenter };
                plateTitle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
                plateLine = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter };
            }
            int left = Math.Max(1, (int)Math.Ceiling(DaysLeft));
            string text = SeasonClock.Names[Season].ToUpperInvariant() + "  ·  " + left + (left == 1 ? " day left" : " days left");
            chip.normal.textColor = Season == 2 ? new Color(.72f, .86f, 1f) : Season == 1 ? new Color(1f, .74f, .45f) : Season == 3 ? new Color(.7f, .95f, .6f) : new Color(1f, .9f, .55f);
            float w = Mathf.Max(170, chip.CalcSize(new GUIContent(text)).x + 24);
            GUI.Box(new Rect(Screen.width * .5f - 80 - 10 - w, 14, w, 24), text, chip);
            if (!Cold || coldSince < 0f) return;
            float scale = Screen.height / 1080f, alpha = Mathf.Clamp01((Time.time - coldSince) / .6f);
            plateTitle.fontSize = Mathf.RoundToInt(17 * scale); plateLine.fontSize = Mathf.RoundToInt(14 * scale);
            var plate = new Rect(Screen.width * .5f - 210 * scale, Screen.height - 196 * scale, 420 * scale, 62 * scale);
            var previous = GUI.color;
            GUI.color = new Color(0, 0, 0, .55f * alpha); GUI.DrawTexture(plate, Texture2D.whiteTexture);
            GUI.color = new Color(.55f, .78f, 1f, alpha); GUI.DrawTexture(new Rect(plate.x, plate.y, plate.width, 2 * scale), Texture2D.whiteTexture);
            GUI.color = new Color(.78f, .9f, 1f, alpha);
            GUI.Label(new Rect(plate.x, plate.y + 6 * scale, plate.width, 26 * scale), "COLD", plateTitle);
            GUI.color = new Color(.88f, .88f, .9f, alpha);
            GUI.Label(new Rect(plate.x, plate.y + 32 * scale, plate.width, 24 * scale), "Losing energy and water - find a fire or a roof", plateLine);
            GUI.color = previous;
        }
    }
}
