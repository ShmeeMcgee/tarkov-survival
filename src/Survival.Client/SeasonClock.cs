using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace TarkovSurvival.Client
{
    // Seasons & Atmosphere (Dec 7 2026, Shmees: 7 in-game days a season, everyone starts in summer, mild cold).
    // The season follows in-game time spent in the world (the same "seconds" count the ending screen shows, Tarkov's
    // clock runs 7x): summer -> autumn -> winter -> spring -> summer. The first time a character is seen, today's count
    // becomes its season start, so existing saves begin in summer. Settings live in config/TarkovSurvival/seasons.json
    // (written with the defaults when missing); each part can be switched off there.
    internal static class SeasonClock
    {
        internal static readonly string[] Names = { "Summer", "Autumn", "Winter", "Spring" };

        internal sealed class Settings
        {
            public bool Enabled = true;
            public double DaysPerSeason = 7;
            public string Force = "";          // "", or Summer/Autumn/Winter/Spring - fixes the season (filming, testing)
            public string Cold = "Mild";       // Off / Mild
            public bool DarkerNights = true;
            public bool MorningFog = true;      // server weather
            public bool RainFillsBarrels = true;
        }

        private static Settings cached; private static DateTime cachedAt;

        internal static Settings Load()
        {
            if (cached != null && (DateTime.UtcNow - cachedAt).TotalSeconds < 10) return cached;
            var path = Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "seasons.json");
            try
            {
                if (!File.Exists(path)) File.WriteAllText(path, JsonConvert.SerializeObject(new Settings(), Formatting.Indented));
                cached = JsonConvert.DeserializeObject<Settings>(File.ReadAllText(path)) ?? new Settings();
            }
            catch (Exception) { cached = cached ?? new Settings(); }
            cached.DaysPerSeason = Math.Max(.25, Math.Min(365, cached.DaysPerSeason));
            cachedAt = DateTime.UtcNow;
            return cached;
        }

        // Season index 0-3 and in-game days left in it; -1 when seasons are off or the character is not Survival.
        internal static int Current(string profileId, out double daysLeft)
        {
            daysLeft = 0;
            var s = Load();
            if (!s.Enabled || string.IsNullOrEmpty(profileId) || !SurvivalProfile.IsActive) return -1;
            int forced = Array.FindIndex(Names, n => string.Equals(n, s.Force?.Trim(), StringComparison.OrdinalIgnoreCase));
            Dictionary<string, long> counts;
            try { counts = SurvivalStory.ReadCounts(profileId); } catch (Exception) { counts = new Dictionary<string, long>(); }
            long seconds = counts.TryGetValue("seconds", out var v) ? v : 0;
            if (!counts.ContainsKey("season-start"))
            {
                try { SurvivalStory.AddCount(profileId, "season-start", Math.Max(1, seconds)); } catch (Exception) { }
                counts["season-start"] = Math.Max(1, seconds);
            }
            double days = Math.Max(0, seconds - counts["season-start"]) * 7.0 / 86400.0;
            daysLeft = s.DaysPerSeason - days % s.DaysPerSeason;
            if (forced >= 0) { daysLeft = s.DaysPerSeason; return forced; }
            return (int)Math.Floor(days / s.DaysPerSeason) % 4;
        }
    }
}
