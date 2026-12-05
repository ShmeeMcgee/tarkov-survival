using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TarkovSurvival.Server;

// Wanted board (Dec 3, 2026, economy overhaul slice F - values need Shmees). Every camp trader wants a few items
// from his own themed list at a better price, and the picks change every RotationMinutes (real time). The picks are
// a pure function of the trader and the period, so nothing is stored. Rules live in wanted-board.json beside the
// server mod (written with the defaults when missing; edit freely). The multiplier is capped so that selling a wanted
// item can never pay more than a camp charges for it (camp prices are at least the handbook value, selling pays
// SellFraction of it).
public static class WantedBoard
{
    public sealed record Rules(int Schema, bool Enabled, int ItemsPerTrader, decimal Multiplier, int RotationMinutes,
        Dictionary<string, string[]> Pools, decimal StandingBonusPerLevel = 0.05m);

    public sealed record Board(string[] Wanted, decimal Multiplier, long SecondsLeft, decimal StandingBonusPerLevel = 0m);

    public static readonly Board None = new(Array.Empty<string>(), 1m, 0);

    public const decimal MaximumMultiplier = 2.5m;   // 0.35 x 2.5 = 0.875 of the handbook value: below every camp price
    // Trader standing (slice G): each rank (0-3, told by the client) adds this share to what the trader pays. Whatever
    // the wanted multiplier and standing add up to, a sale never pays more than MaximumShare of the handbook value.
    public const int MaximumStanding = 3;
    public const decimal MaximumStandingBonus = 0.10m;
    public const decimal MaximumShare = 0.95m;

    private const string Defaults = """
{
  "Schema": 1,
  "Enabled": true,
  "ItemsPerTrader": 3,
  "Multiplier": 2.0,
  "RotationMinutes": 60,
  "StandingBonusPerLevel": 0.05,
  "Pools": {
    "54cb50c76803fa8b248b4571": ["61bf7b6302b3924be92fa8c3", "590c31c586f774245e3141b2", "57347c1124597737fb1379e3", "5733279d245977289b77ec24", "590c5a7286f7747884343aea", "5d1c819a86f774771b0acd6c", "57347c5b245977448d35f6e1", "59e35cbb86f7741778269d83"],
    "54cb57776803fa99248b456e": ["5d1b3a5d86f774252167ba22", "5d1b3f2d86f774253763b735", "59e3606886f77417674759a5", "59e3556c86f7741776641ac2", "5c13cd2486f774072c757944", "5c13cef886f774072e618e82", "57347c93245977448d35f6e3", "5d1b385e86f774252167b98a"],
    "579dc571d53a0658a154fbec": ["57347c1124597737fb1379e3", "590c31c586f774245e3141b2", "59e35cbb86f7741778269d83", "5d1b392c86f77425243e98fe", "5c06782b86f77426df5407d2", "5c13cef886f774072e618e82", "5734795124597738002c6176", "57347b8b24597737dd42e192"],
    "58330581ace78e27b8b10cee": ["5734779624597737e04bf329", "57347c2e24597744902c94a1", "59e36c6f86f774176c10a2a7", "5d1b309586f77425227d1676", "5c06779c86f77426e00dd782", "590a3b0486f7743954552bdb", "56742c2e4bdc2d95058b456d", "57347cd0245977445a2d6ff1"],
    "5935c25fb3acc3127c3d8cd9": ["6389c70ca33d8c4cdf4932c6", "590a391c86f774385a33c404", "57347cd0245977445a2d6ff1", "5d1b392c86f77425243e98fe", "5734795124597738002c6176", "5c06782b86f77426df5407d2", "590a3b0486f7743954552bdb", "59e36c6f86f774176c10a2a7"],
    "5a7c2eca46aef81a7ca2145d": ["57347c5b245977448d35f6e1", "57347c77245977448d35f6e2", "59e35ef086f7741777737012", "61bf7b6302b3924be92fa8c3", "5c06779c86f77426e00dd782", "590a3c0a86f774385a33c450", "590a3b0486f7743954552bdb", "5c06782b86f77426df5407d2", "590c2d8786f774245b1f03f3"],
    "5ac3b934156ae10c4430e83c": ["5e2af47786f7746d404f3aaa", "5e2af4a786f7746d3f3c3400", "5e2af41e86f774755a234b67", "5e2af4d286f7746d4159f07a", "5c12688486f77426843c7d32", "57347c1124597737fb1379e3", "5c13cd2486f774072c757944"],
    "5c0647fdd443bc2504c2d371": ["57347b8b24597737dd42e192", "5e2af2bc86f7746d3f3c33fc", "56742c284bdc2d98058b456d", "590c5bbd86f774785762df04", "5d1b371186f774253763a656", "5d1b385e86f774252167b98a", "590c31c586f774245e3141b2", "5c12688486f77426843c7d32"]
  }
}
""";

    public static string PathIn(string folder) => Path.Combine(folder, "wanted-board.json");

    public static Rules Load(string folder)
    {
        string path = PathIn(folder);
        if (!File.Exists(path)) File.WriteAllText(path, Defaults);
        return JsonSerializer.Deserialize<Rules>(File.ReadAllText(path)) ?? throw new InvalidDataException("Missing wanted-board rules.");
    }

    // What this trader wants right now. Never throws: a broken file just means nothing is wanted.
    public static Board For(string folder, string traderId, long nowUnixSeconds)
    {
        try { return For(Load(folder), traderId, nowUnixSeconds); }
        catch (Exception error) when (error is IOException or JsonException or InvalidDataException or UnauthorizedAccessException) { return None; }
    }

    public static Board For(Rules rules, string traderId, long nowUnixSeconds)
    {
        decimal standing = rules.Schema == 1 ? Math.Clamp(rules.StandingBonusPerLevel, 0m, MaximumStandingBonus) : 0m;
        if (rules.Schema != 1 || !rules.Enabled || rules.ItemsPerTrader < 1 || rules.Pools == null ||
            !rules.Pools.TryGetValue(traderId, out var pool) || pool == null) return new Board(Array.Empty<string>(), 1m, 0, standing);
        long length = Math.Clamp(rules.RotationMinutes, 5, 1440) * 60L;
        long period = nowUnixSeconds / length;
        decimal multiplier = Math.Clamp(rules.Multiplier, 1m, MaximumMultiplier);
        var wanted = pool.Where(template => !string.IsNullOrEmpty(template)).Distinct(StringComparer.Ordinal)
            .OrderBy(template => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(traderId + "|" + period + "|" + template))), StringComparer.Ordinal)
            .Take(Math.Min(rules.ItemsPerTrader, 8)).ToArray();
        return new Board(wanted, multiplier, (period + 1) * length - nowUnixSeconds, standing);
    }
}
