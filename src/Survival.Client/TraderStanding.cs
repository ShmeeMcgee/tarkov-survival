using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using BepInEx.Configuration;
using BepInEx.Logging;

namespace TarkovSurvival.Client
{
    // Trader standing (Dec 4, economy overhaul slice G - values need Shmees). Selling and bartering at a camp builds
    // standing with that trader: one point per PointsPerRoubles roubles sold (at least one per sale) and BarterPoints per
    // swap. Standing has four ranks (Stranger, Regular, Trusted, Partner); each rank above Stranger makes that trader
    // pay a little more for everything you sell him (the server applies the bonus and caps it below his own prices).
    // Standing is per trader and per profile, never goes down, and is kept in
    // BepInEx/config/TarkovSurvival/trader-standing.txt.
    internal static class TraderStanding
    {
        private static readonly string[] Ranks = { "Stranger", "Regular", "Trusted", "Partner" };
        private static ConfigEntry<bool> enabled;
        private static ConfigEntry<int> perRoubles, barterPoints, rank1, rank2, rank3;
        private static ManualLogSource log;
        private static Dictionary<string, long> points;
        private static string FilePath => Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "trader-standing.txt");

        internal static void Bind(ConfigFile config, ManualLogSource logger)
        {
            log = logger;
            enabled = config.Bind("TraderStanding", "Enabled", true,
                "Selling and bartering at a camp builds standing with that trader; higher standing means he pays more for what you sell.");
            perRoubles = config.Bind("TraderStanding", "PointsPerRoubles", 1000, "Roubles of sales for one standing point (100-100000). Every sale gives at least one.");
            barterPoints = config.Bind("TraderStanding", "BarterPoints", 5, "Standing points for one barter swap (0-100).");
            rank1 = config.Bind("TraderStanding", "RegularAt", 100, "Points to become a Regular.");
            rank2 = config.Bind("TraderStanding", "TrustedAt", 400, "Points to become Trusted.");
            rank3 = config.Bind("TraderStanding", "PartnerAt", 1000, "Points to become a Partner.");
        }

        internal static bool Enabled => enabled != null && enabled.Value;

        private static int[] Thresholds()
        {
            int a = Math.Max(1, rank1.Value), b = Math.Max(a + 1, rank2.Value), c = Math.Max(b + 1, rank3.Value);
            return new[] { a, b, c };
        }

        private static void Load()
        {
            if (points != null) return;
            points = new Dictionary<string, long>(StringComparer.Ordinal);
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    int cut = line.LastIndexOf('=');
                    if (cut > 0 && long.TryParse(line.Substring(cut + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) && value > 0)
                        points[line.Substring(0, cut)] = value;
                }
            }
            catch (Exception error) { log?.LogWarning("Trader standing could not be read: " + error.Message); }
        }

        internal static long Points(string profile, string trader)
        {
            if (!Enabled || string.IsNullOrEmpty(profile) || string.IsNullOrEmpty(trader)) return 0;
            Load();
            return points.TryGetValue(profile + "|" + trader, out long value) ? value : 0;
        }

        internal static string RankName(int rank) => Ranks[Math.Max(0, Math.Min(3, rank))];

        // 0 = Stranger ... 3 = Partner.
        internal static int Rank(string profile, string trader)
        {
            if (!Enabled) return 0;
            long have = Points(profile, trader); var at = Thresholds();
            return have >= at[2] ? 3 : have >= at[1] ? 2 : have >= at[0] ? 1 : 0;
        }

        internal static string Describe(string profile, string trader, float bonusPerRank)
        {
            if (!Enabled) return null;
            int rank = Rank(profile, trader); long have = Points(profile, trader); var at = Thresholds();
            string bonus = rank > 0 && bonusPerRank > 0f ? " (pays +" + Math.Round(rank * bonusPerRank * 100f) + "%)" : "";
            string next = rank < 3 ? "  -  " + (at[rank] - have) + " more to " + Ranks[rank + 1] : "";
            return "Standing: " + Ranks[rank] + bonus + next;
        }

        // Returns the new rank's name when this sale or swap moved you up a rank, else null.
        internal static string Earn(string profile, string trader, long roublesSold, bool barter)
        {
            if (!Enabled || string.IsNullOrEmpty(profile) || string.IsNullOrEmpty(trader)) return null;
            Load();
            int before = Rank(profile, trader);
            long gain = barter ? Math.Max(0, Math.Min(100, barterPoints.Value)) : Math.Max(1, roublesSold / Math.Max(100, Math.Min(100000, perRoubles.Value)));
            if (gain <= 0) return null;
            string key = profile + "|" + trader;
            points[key] = (points.TryGetValue(key, out long have) ? have : 0) + gain;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                string temp = FilePath + ".tmp";
                File.WriteAllLines(temp, points.Select(pair => pair.Key + "=" + pair.Value.ToString(CultureInfo.InvariantCulture)));
                if (File.Exists(FilePath)) File.Replace(temp, FilePath, null); else File.Move(temp, FilePath);
            }
            catch (Exception error) { log?.LogWarning("Trader standing could not be saved: " + error.Message); }
            int after = Rank(profile, trader);
            return after > before ? Ranks[after] : null;
        }
    }
}
