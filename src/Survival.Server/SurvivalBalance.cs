using System.Collections;
using System.Reflection;
using System.Text.Json;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Services;
using Path = System.IO.Path;

namespace TarkovSurvival.Server;

// Hardcore-but-fun balance (Claude, 2026-11-23, user: "look through game values, penetrations, armor protection ...
// EVERYTHING ... make it hard core but fun" and "make sure bosses, normal scavs, literally everything is based on those
// balancing values"). Multiplies the game's own values once at server start from balance.json: ammo, armour inserts,
// meds, global survival effects and stamina, and (optionally) bot health. Items and effects are shared by players and
// every bot, so the same numbers apply to everyone. Values are changed in memory only; the database files are untouched.
// Properties are reached by name (reflection) so a missing field is skipped and reported instead of breaking startup.
[Injectable(TypePriority = OnLoadOrder.PostLoad + 1)]
public sealed class SurvivalBalance(TemplateTable templateTable, GlobalTable globalTable, BotTable botTable, ISptLogger<SurvivalBalance> modLogger) : IOnLoad
{
    private readonly TemplateTable templates = templateTable;
    private readonly GlobalTable globalsTable = globalTable;
    private readonly BotTable bots = botTable;
    private readonly ISptLogger<SurvivalBalance> logger = modLogger;
    private readonly Dictionary<string, int> changed = new(StringComparer.Ordinal);
    private readonly HashSet<string> missing = new(StringComparer.Ordinal);

    private const string Ammo = "5485a8684bdc2da71d8b4567", ArmorPlate = "644120aa86ffbe10ee032b6f", BuiltInInsert = "65649eb40bf0ed77b8044453",
        Medkit = "5448f39d4bdc2d0a728b4568", Medical = "5448f3ac4bdc2dce718b4569", Drugs = "5448f3a14bdc2d27728b4569", Stimulant = "5448f3a64bdc2d60728b456a";

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.Combine(Path.GetDirectoryName(typeof(SurvivalBalance).Assembly.Location)!, "balance.json");
        if (!File.Exists(path)) { logger.Info("Tarkov Survival balance: no balance.json, game values unchanged."); return Task.CompletedTask; }
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var rules = doc.RootElement;
            if (rules.TryGetProperty("Enabled", out var on) && on.ValueKind == JsonValueKind.False) { logger.Info("Tarkov Survival balance disabled."); return Task.CompletedTask; }
            double F(string section, string key, double fallback = 1) =>
                rules.TryGetProperty(section, out var s) && s.TryGetProperty(key, out var v) && v.TryGetDouble(out double d) ? d : fallback;

            var parents = templates.Items.ToDictionary(pair => pair.Key.ToString(), pair => pair.Value.Parent.ToString(), StringComparer.Ordinal);
            bool Under(string id, string root)
            {
                for (int guard = 0; guard < 16 && parents.TryGetValue(id, out var parent) && !string.IsNullOrEmpty(parent); guard++)
                { if (parent == root) return true; id = parent; }
                return false;
            }

            foreach (var (key, item) in templates.Items)
            {
                var props = item.Properties; string id = key.ToString();
                if (props == null || item.Type?.ToString() == "Node") continue;
                if (Under(id, Ammo) && Get(props, "InitialSpeed") is double speed && speed > 150)
                {
                    Scale(props, "Damage", F("Ammo", "Damage"), "ammo damage");
                    Scale(props, "ArmorDamage", F("Ammo", "ArmorDamage"), "ammo armour damage", 0, 100);
                    Add(props, "HeavyBleedingDelta", F("Ammo", "HeavyBleedingDeltaAdd", 0), "ammo heavy bleed", 0, 1);
                    Add(props, "LightBleedingDelta", F("Ammo", "LightBleedingDeltaAdd", 0), "ammo light bleed", 0, 1);
                    Scale(props, "DurabilityBurnModificator", F("Ammo", "DurabilityBurnModificator"), "ammo weapon wear");
                }
                else if ((Under(id, ArmorPlate) || Under(id, BuiltInInsert)) && Get(props, "ArmorClass") is double cls && cls > 0)
                {
                    Scale(props, "MaxDurability", F("Armor", "Durability"), "armour max durability", 1);
                    Scale(props, "Durability", F("Armor", "Durability"), "armour durability", 1);
                    Scale(props, "BluntThroughput", F("Armor", "BluntThroughput"), "armour blunt throughput", 0, 1);
                }
                else if (Under(id, Medkit))
                {
                    Scale(props, "MaxHpResource", F("Meds", "MedkitHpResource"), "medkit HP", 1);
                    Scale(props, "HpResourceRate", F("Meds", "MedkitHealRate"), "medkit heal rate", 1);
                    Scale(props, "MedUseTime", F("Meds", "UseTime"), "med use time");
                }
                else if (Under(id, Medical) || Under(id, Drugs) || Under(id, Stimulant))
                    Scale(props, "MedUseTime", F("Meds", "UseTime"), "med use time");
            }

            // GlobalTable is either the globals object itself or wraps it.
            object? globals = Dig(globalsTable, "Configuration") != null ? globalsTable : Dig(globalsTable, "Globals") ?? globalsTable;
            object? effects = Dig(globals, "Configuration", "Health", "Effects");
            Scale(Dig(effects, "Existence"), "EnergyDamage", F("Survival", "EnergyDrain"), "energy drain");
            Scale(Dig(effects, "Existence"), "HydrationDamage", F("Survival", "HydrationDrain"), "hydration drain");
            Scale(Dig(effects, "HeavyBleeding"), "DamageHealth", F("Survival", "HeavyBleedDamage"), "heavy bleed damage");
            Scale(Dig(effects, "LightBleeding"), "DamageHealth", F("Survival", "LightBleedDamage"), "light bleed damage");
            Scale(Dig(effects, "Fracture", "BulletHitProbability"), "K", F("Survival", "BulletFractureChance"), "bullet fracture chance");
            object? stamina = Dig(globals, "Configuration", "Stamina");
            Scale(stamina, "Capacity", F("Stamina", "Capacity"), "stamina capacity");
            Scale(stamina, "SprintDrainRate", F("Stamina", "SprintDrainRate"), "sprint drain");
            Scale(stamina, "BaseRestorationRate", F("Stamina", "BaseRestorationRate"), "stamina restoration");

            // Skills (user: level skills faster and remove the per-raid cap, since Survival is one endless raid).
            // Skill fatigue cuts each gain after the first point toward ~0 until it recovers; removing it lets skills
            // keep progressing at full speed. The fresh-skill bonus (SkillFreshEffectiveness) is left as is.
            object? config = Dig(globals, "Configuration");
            Scale(Dig(config, "SkillsSettings"), "SkillProgressRate", F("Skills", "ProgressRate"), "skill progress rate");
            Scale(Dig(config, "SkillsSettings"), "WeaponSkillProgressRate", F("Skills", "WeaponProgressRate"), "weapon skill progress rate");
            Scale(config, "WeaponSkillProgressRate", F("Skills", "WeaponProgressRate"), "weapon skill progress rate (global)");
            if (rules.TryGetProperty("Skills", out var skills) && skills.TryGetProperty("RemoveFatigue", out var fatigue) && fatigue.ValueKind == JsonValueKind.True)
            {
                Set(config, "SkillFatiguePerPoint", _ => 0, false, "skill fatigue removed", 0, 0);
                Set(config, "SkillMinEffectiveness", _ => 1, false, "skill minimum effectiveness = 1", 1, 1);
                Set(config, "SkillPointsBeforeFatigue", _ => 1000, false, "skill points before fatigue = 1000", 1000, 1000);
            }
            double boss = F("Bots", "BossHealth"), follower = F("Bots", "FollowerHealth"), scav = F("Bots", "ScavHealth");
            if (boss != 1 || follower != 1 || scav != 1)
                foreach (DictionaryEntry entry in (IDictionary)(Dig(bots, "Types") ?? new Hashtable()))
                {
                    string role = entry.Key?.ToString()?.ToLowerInvariant() ?? "";
                    double factor = role.StartsWith("boss") ? boss : role.StartsWith("follower") ? follower : role is "assault" or "marksman" ? scav : 1;
                    if (factor == 1 || Dig(entry.Value, "BotHealth", "BodyParts") is not IEnumerable presets) continue;
                    foreach (var preset in presets)
                        foreach (var part in preset?.GetType().GetProperties().Select(p => p.GetValue(preset)).Where(v => v != null) ?? [])
                        { Scale(part, "Min", factor, "bot health (" + role + ")", 1); Scale(part, "Max", factor, "bot health (" + role + ")", 1); }
                }

            logger.Success("Tarkov Survival balance applied: " + string.Join(", ", changed.Select(p => p.Key + " x" + p.Value)) +
                (missing.Count > 0 ? " | not found: " + string.Join(", ", missing) : ""));
        }
        catch (Exception error) { logger.Warning("Tarkov Survival balance could not be applied: " + error.Message); }
        return Task.CompletedTask;
    }

    // ---- reflection helpers (numbers of any numeric/nullable type; case-insensitive names) ----
    private static PropertyInfo? Prop(object? target, string name) =>
        target?.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase);

    private static object? Dig(object? target, params string[] names)
    {
        foreach (string name in names) { if (target == null) return null; target = Prop(target, name)?.GetValue(target); }
        return target;
    }

    private static double? Get(object? target, string name)
    {
        var value = Prop(target, name)?.GetValue(target);
        return value == null ? null : Convert.ToDouble(value);
    }

    private void Scale(object? target, string name, double factor, string label, double min = double.MinValue, double max = double.MaxValue) =>
        Set(target, name, value => value * factor, factor == 1, label, min, max);

    private void Add(object? target, string name, double amount, string label, double min, double max) =>
        Set(target, name, value => value + amount, amount == 0, label, min, max);

    private void Set(object? target, string name, Func<double, double> change, bool noop, string label, double min, double max)
    {
        if (noop || target == null) return;
        var prop = Prop(target, name);
        if (prop == null || !prop.CanWrite) { missing.Add(label); return; }
        var raw = prop.GetValue(target);
        if (raw == null) return;
        double value = Math.Clamp(change(Convert.ToDouble(raw)), min, max);
        var type = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;
        object result = type == typeof(int) ? (object)(int)Math.Round(value) : type == typeof(long) ? (long)Math.Round(value) :
            type == typeof(float) ? (float)value : type == typeof(decimal) ? (decimal)value : value;
        prop.SetValue(target, result);
        changed[label] = changed.TryGetValue(label, out int n) ? n + 1 : 1;
    }
}
