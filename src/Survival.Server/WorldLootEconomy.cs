using System.Text.Json;
using HarmonyLib;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Generators.Bot;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Bots;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services.InRaid;
using Path = System.IO.Path;

namespace TarkovSurvival.Server;

[Injectable(TypePriority = OnLoadOrder.PostLoad + 2)]
public sealed class WorldLootEconomy(
    TemplateTable templates,
    SaveServer saves,
    ISptLogger<WorldLootEconomy> logger) : IOnLoad
{
    private static WorldLootEconomy? active;
    private readonly SaveServer saveServer = saves;
    private readonly ISptLogger<WorldLootEconomy> modLogger = logger;
    private LootEconomy? economy;

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = Path.Combine(Path.GetDirectoryName(typeof(WorldLootEconomy).Assembly.Location)!, "economy.json");
        if (!File.Exists(path))
            return Task.CompletedTask;
        try
        {
            var rules = LootEconomyRules.Load(path);
            if (!rules.Enabled)
                return Task.CompletedTask;
            economy = new LootEconomy(templates.Items, templates.Handbook.Items, rules);
            var target = AccessTools.DeclaredMethod(typeof(LocationLifecycleService),
                nameof(LocationLifecycleService.GenerateLocationAndLoot), [typeof(MongoId), typeof(string), typeof(bool)]);
            if (target == null)
                throw new MissingMethodException(nameof(LocationLifecycleService.GenerateLocationAndLoot));
            var harmony = new Harmony("com.shmees.tarkovsurvival.loot");
            harmony.Patch(target,
                postfix: new HarmonyMethod(typeof(WorldLootEconomy), nameof(AfterGenerateLoot)));
            active = this;
            modLogger.Success("Tarkov Survival loot economy enabled for local Survival profiles.");
            try
            {
                const string generateBot = "GenerateBot";
                var bot = AccessTools.DeclaredMethod(typeof(BotGenerator), generateBot,
                    [typeof(MongoId), typeof(BotBase), typeof(BotType), typeof(BotGenerationDetails)]);
                if (bot == null)
                    throw new MissingMethodException(typeof(BotGenerator).FullName, generateBot);
                harmony.Patch(bot, prefix: new HarmonyMethod(typeof(WorldLootEconomy), nameof(BeforeGenerateBot)),
                    postfix: new HarmonyMethod(typeof(WorldLootEconomy), nameof(AfterGenerateBot)));
                modLogger.Success("Tarkov Survival ordinary Scav equipment economy enabled.");
            }
            catch (Exception error)
            {
                modLogger.Warning("Tarkov Survival Scav equipment hook unavailable: " + error.Message);
            }
        }
        catch (Exception error)
        {
            modLogger.Warning("Tarkov Survival loot economy unavailable: " + error.Message);
        }
        return Task.CompletedTask;
    }

    // Same filter as raid-start loot, for restocked containers (WorldLootRestock). Unfiltered if the economy is off.
    internal static IEnumerable<SpawnpointTemplate> FilterForSurvival(IEnumerable<SpawnpointTemplate> spawns) =>
        active?.economy == null ? spawns : active.economy.Filter(spawns, Random.Shared);

    private static void BeforeGenerateBot(MongoId __0, ref BotType __2, BotGenerationDetails __3)
    {
        var mod = active;
        if (mod?.economy == null || __2 == null || !mod.economy.IsCommonCombatant(__3))
            return;
        try
        {
            if (SurvivalEdition.Matches(mod.saveServer.GetProfile(__0)?.ProfileInfo?.Edition))
                __2 = mod.economy.ConfigureScav(__2);
        }
        catch (Exception error)
        {
            mod.modLogger.Warning("Tarkov Survival Scav loadout could not be tuned: " + error.Message);
        }
    }

    private static void AfterGenerateBot(MongoId __0, BotGenerationDetails __3, ref BotBase __result)
    {
        var mod = active;
        if (mod?.economy == null || __result == null || !mod.economy.IsCommonCombatant(__3)) return;
        try
        {
            if (SurvivalEdition.Matches(mod.saveServer.GetProfile(__0)?.ProfileInfo?.Edition))
                __result = mod.economy.ApplyScavWear(__result, Random.Shared);
        }
        catch (Exception error) { mod.modLogger.Warning("Survival common-combatant weapon wear failed: " + error.Message); }
    }

    private static void AfterGenerateLoot(MongoId __0, bool __2, ref LocationBase __result)
    {
        var mod = active;
        if (mod?.economy == null || !__2 || __result?.Loot == null)
            return;
        try
        {
            if (!SurvivalEdition.Matches(mod.saveServer.GetProfile(__0)?.ProfileInfo?.Edition))
                return;
            // Work on the per-raid result. Do not mutate shared location data or item templates.
            var loot = mod.economy.Filter(__result.Loot, Random.Shared);
            __result = __result with { Loot = loot };
        }
        catch (Exception error)
        {
            mod.modLogger.Warning("Tarkov Survival loot could not be filtered for this raid: " + error.Message);
        }
    }
}

internal sealed class LootEconomy
{
    private static readonly MongoId Weapons = new("5422acb9af1c889c16000029");
    private static readonly MongoId Melee = new("5447e1d04bdc2dff2f8b4567");
    private static readonly MongoId Ammunition = new("5485a8684bdc2da71d8b4567");
    private static readonly MongoId ArmoredEquipment = new("57bef4c42459772e8d35a53b");
    private static readonly MongoId Attachments = new("5448fe124bdc2da5018b4567");
    private static readonly MongoId SearchableCrates = new("566965d44bdc2d814c8b4571");
    private readonly IReadOnlyDictionary<MongoId, TemplateItem> templates;
    private readonly LootEconomyRules rules;
    private readonly Dictionary<MongoId, double> values;

    public LootEconomy(IReadOnlyDictionary<MongoId, TemplateItem> templates, IEnumerable<HandbookItem> handbook,
                       LootEconomyRules rules)
    {
        this.templates = templates;
        this.rules = rules;
        values = handbook.Where(item => item.Price > 0).GroupBy(item => item.Id)
            .ToDictionary(group => group.Key, group => group.First().Price!.Value);
    }

    public IReadOnlyList<SpawnpointTemplate> Filter(IEnumerable<SpawnpointTemplate> spawns, Random random)
    {
        var filtered = new List<SpawnpointTemplate>();
        foreach (var spawn in spawns)
        {
            var kept = FilterSpawn(spawn, random);
            if (kept != null)
                filtered.Add(kept);
        }
        return filtered;
    }

    public static bool IsOrdinaryScav(BotGenerationDetails details) =>
        details != null && !details.IsPmc && !details.IsPlayerScav && string.IsNullOrEmpty(details.EventRole) &&
        string.Equals(details.Role, "assault", StringComparison.OrdinalIgnoreCase);

    public bool IsCommonCombatant(BotGenerationDetails details) => details != null && !details.IsPlayerScav &&
        string.IsNullOrEmpty(details.EventRole) && !(details.Role??"").StartsWith("boss",StringComparison.OrdinalIgnoreCase) &&
        !(details.Role??"").StartsWith("follower",StringComparison.OrdinalIgnoreCase) && (IsOrdinaryScav(details) ||
        (rules.TunePmcEquipment && details.IsPmc) ||
        (rules.TuneRaidersAndRogues && (string.Equals(details.Role,"exUsec",StringComparison.OrdinalIgnoreCase) || string.Equals(details.Role,"pmcBot",StringComparison.OrdinalIgnoreCase))) ||
        (rules.TuneSniperScavs && !details.IsPmc && string.Equals(details.Role, "marksman", StringComparison.OrdinalIgnoreCase)));

    public BotBase ApplyScavWear(BotBase native, Random random)
    {
        if (native.Inventory?.Items == null) return native;
        var items = native.Inventory.Items.Select(item => item with { Upd = WornState(item.Template, item.Upd, random) }).ToList();
        return native with { Inventory = native.Inventory with { Items = items } };
    }

    public BotType ConfigureScav(BotType native)
    {
        if (native.BotInventory is not { } inventory)
            return native;
        var equipment = inventory.Equipment.ToDictionary(entry => entry.Key, entry => ScalePool(entry.Value, EquipmentWeight));
        var ammunition = inventory.Ammo.ToDictionary(entry => entry.Key,
            entry => ScalePool(entry.Value, id => IsPremiumAmmo(id) ? rules.ScavPremiumEquipmentWeight : 1));
        var pools = inventory.Items with
        {
            Backpack = ScalePool(inventory.Items.Backpack, CargoWeight),
            Pockets = ScalePool(inventory.Items.Pockets, CargoWeight),
            TacticalVest = ScalePool(inventory.Items.TacticalVest, CargoWeight)
        };
        var mods = rules.FilterPremiumBotAttachments && inventory.Mods is { } nativeMods ? FilterPremiumMods(nativeMods) : inventory.Mods!;
        return native with { BotInventory = inventory with { Equipment = equipment, Ammo = ammunition, Items = pools, Mods = mods } };
    }

    // Native mod pools are unweighted candidate sets per weapon/gear slot. Where a slot offers at least one
    // ordinary attachment, premium attachments are removed for common combatants; a slot whose candidates
    // are all premium (or not attachments, e.g. cartridges) is left exactly as installed, so required parts
    // and native compatibility are never emptied. Bosses/followers never reach this path.
    public Dictionary<MongoId, Dictionary<string, HashSet<MongoId>>> FilterPremiumMods(Dictionary<MongoId, Dictionary<string, HashSet<MongoId>>> pools)
    {
        return pools.ToDictionary(parent => parent.Key, parent => parent.Value.ToDictionary(slot => slot.Key, slot =>
        {
            var premium = slot.Value.Where(IsPremiumAttachmentTemplate).ToHashSet();
            return premium.Count == 0 || premium.Count == slot.Value.Count ? new HashSet<MongoId>(slot.Value)
                : slot.Value.Where(id => !premium.Contains(id)).ToHashSet();
        }));
    }

    public bool IsPremiumAttachmentTemplate(MongoId id) =>
        IsCategory(id, Attachments) && templates.TryGetValue(id, out var item) && item.Properties is { } props && IsPremiumAttachment(id, props);

    private static Dictionary<MongoId, double> ScalePool(Dictionary<MongoId, double> pool, Func<MongoId, double> weight)
    {
        return pool.ToDictionary(entry => entry.Key, entry => entry.Value * weight(entry.Key));
    }

    private double EquipmentWeight(MongoId id)
    {
        if (IsPremiumEquipment(id))
            return rules.ScavPremiumEquipmentWeight;
        if (IsCategory(id, Weapons) && templates.TryGetValue(id, out var item) && item.Properties is { } props)
        {
            if (!IsBasicWeapon(props))
                return rules.ScavServiceWeaponWeight;
        }
        return 1;
    }

    private double CargoWeight(MongoId id)
    {
        if (IsPremiumEquipment(id) || IsPremiumAmmo(id) ||
            (IsCategory(id, Attachments) && templates.TryGetValue(id, out var item) && item.Properties is { } props &&
             IsPremiumAttachment(id, props)))
            return rules.ScavPremiumCargoWeight;
        return 1;
    }

    private bool IsPremiumEquipment(MongoId id) => ArmorClass(id) >= rules.PremiumArmorClass ||
        (IsCategory(id, Weapons) && templates.TryGetValue(id, out var item) && item.Properties is { } props &&
            IsPremiumWeapon(id, props));

    private SpawnpointTemplate? FilterSpawn(SpawnpointTemplate spawn, Random random)
    {
        if (string.IsNullOrEmpty(spawn.Root) || spawn.Items == null)
            return spawn;
        var items = spawn.Items.ToList();
        var root = items.FirstOrDefault(item => item.Id.ToString() == spawn.Root);
        if (root == null || items.Select(item => item.Id).Distinct().Count() != items.Count)
            return spawn;
        if (templates.TryGetValue(root.Template,out var rootTemplate) && rootTemplate.Properties?.IsStationaryWeapon==true)
            return spawn;
        if(spawn.IsAlwaysSpawn==true && spawn.IsContainer!=true && (!rules.FilterGuaranteedEquipment ||
            items.Any(item=>templates.TryGetValue(item.Template,out var questTemplate)&&questTemplate.Properties?.QuestItem==true)))
            return spawn;

        if (spawn.IsContainer != true)
            return KeepGroup(items, root, random) ? spawn with { Items = ApplyWear(items, random) } : null;
        if (!IsCategory(root.Template, SearchableCrates))
            return spawn;

        var children = items.Where(item => item.ParentId != null).ToLookup(item => item.ParentId!);
        if (!children.Contains(spawn.Root))
            return spawn;
        var removed = new HashSet<MongoId>();
        foreach (var child in children[spawn.Root])
        {
            var group = ItemGroup(children, child);
            if (!KeepGroup(group, child, random))
                removed.UnionWith(group.Select(item => item.Id));
        }
        return spawn with { Items = ApplyWear(items.Where(item => !removed.Contains(item.Id)), random) };
    }

    private static IReadOnlyList<SptLootItem> ItemGroup(ILookup<string, SptLootItem> children, SptLootItem parent)
    {
        var result = new List<SptLootItem> { parent };
        var seen = new HashSet<MongoId> { parent.Id };
        for (int index = 0; index < result.Count; index++)
            foreach (var child in children[result[index].Id.ToString()])
                if (seen.Add(child.Id))
                    result.Add(child);
        return result;
    }

    private bool KeepGroup(IReadOnlyList<SptLootItem> group, SptLootItem root, Random random)
    {
        if (group.Any(item => templates.TryGetValue(item.Template, out var template) && template.Properties?.QuestItem == true))
            return true;
        var chance = KeepChance(root.Template);
        // Premium cartridges or armor plates should never become easier to obtain by coming in a bundle.
        foreach (var item in group)
            if (item.Id != root.Id && (IsCategory(item.Template, Ammunition) || IsCategory(item.Template, Attachments) ||
                ArmorClass(item.Template) >= rules.PremiumArmorClass))
                chance = Math.Min(chance, KeepChance(item.Template));
        return chance >= 1 || random.NextDouble() < chance;
    }

    public double KeepChance(MongoId templateId)
    {
        if (!templates.TryGetValue(templateId, out var template) || template.Properties is not { } props)
            return 1;
        if (IsCategory(templateId, Melee))
            return rules.MeleeKeepChance;
        if (IsCategory(templateId, Ammunition))
            return IsPremiumAmmo(templateId) ? rules.PremiumAmmoKeepChance : 1;
        if (ArmorClass(templateId) >= rules.PremiumArmorClass)
            return rules.PremiumArmorKeepChance;
        if (IsCategory(templateId, Weapons))
            return GunChance(templateId, props);
        if (IsCategory(templateId, Attachments))
            return IsPremiumAttachment(templateId, props) ? rules.PremiumAttachmentKeepChance : rules.AttachmentKeepChance;
        return 1;
    }

    private double GunChance(MongoId id, TemplateItemProperties props)
    {
        if (IsPremiumWeapon(id, props))
            return rules.PremiumGunKeepChance;
        return IsBasicWeapon(props) ? rules.ScavGunKeepChance : rules.ServiceGunKeepChance;
    }

    private static bool IsBasicWeapon(TemplateItemProperties props) =>
        props.WeapClass is "pistol" or "shotgun" or "smg" or "assaultCarbine";

    private bool IsPremiumWeapon(MongoId id, TemplateItemProperties props) =>
        props.WeapClass is "marksmanRifle" or "grenadeLauncher" or "machinegun" ||
        (values.GetValueOrDefault(id) >= rules.PremiumWeaponValue && props.BFirerate >= 650 &&
            (props.RecoilForceUp <= 110 || props.Ergonomics >= 45));

    private bool IsPremiumAmmo(MongoId id) =>
        IsCategory(id, Ammunition) && templates.TryGetValue(id, out var item) && item.Properties is { } props &&
        (props.PenetrationPower >= rules.PremiumAmmoPenetration ||
         (props.PenetrationPower >= rules.HighDamageAmmoPenetration && props.Damage >= rules.HighDamageAmmoDamage));

    private bool IsPremiumAttachment(MongoId id, TemplateItemProperties props) =>
        string.Equals(props.RarityPvE, "Superrare", StringComparison.OrdinalIgnoreCase) ||
        props.Rarity == LootRarity.Superrare ||
        (values.GetValueOrDefault(id) >= rules.PremiumAttachmentValue && (props.Ergonomics >= 8 || props.Recoil <= -5));

    private int ArmorClass(MongoId id)
    {
        if (!templates.TryGetValue(id, out var template) || template.Properties is not { } props ||
            (!IsCategory(id, ArmoredEquipment) && props.BlocksArmorVest != true))
            return 0;
        int rating = props.ArmorClass ?? 0;
        if (props.Slots != null)
            foreach (var plate in props.Slots.SelectMany(slot => slot.Properties?.Filters ?? []).Select(filter => filter.Plate))
                if (plate.HasValue && templates.TryGetValue(plate.Value, out var installed))
                    rating = Math.Max(rating, installed.Properties?.ArmorClass ?? 0);
        return rating;
    }

    private SptLootItem[] ApplyWear(IEnumerable<SptLootItem> items, Random random)
    {
        return items.Select(item => item with { Upd = WornState(item.Template, item.Upd, random) }).ToArray();
    }

    private Upd? WornState(MongoId templateId, Upd? original, Random random)
    {
            bool gun=IsCategory(templateId,Weapons);
            if ((!gun && ArmorClass(templateId)<=0) || !templates.TryGetValue(templateId, out var template) ||
                template.Properties is not { } props) return original;
            double maximum = original?.Repairable?.MaxDurability ?? props.MaxDurability ?? (gun?100:0);
            if (maximum <= 0)
                return original;
            double minimum=gun?rules.ScavGunDurabilityMinimum:rules.ArmorDurabilityMinimum;
            double upper=gun?rules.ScavGunDurabilityMaximum:rules.ArmorDurabilityMaximum;
            double limit = Math.Floor(maximum * (minimum + random.NextDouble() * (upper-minimum)));
            double durability = Math.Min(original?.Repairable?.Durability ?? maximum, Math.Max(1, limit));
            return (original ?? new Upd()) with
            {
                Repairable = (original?.Repairable ?? new UpdRepairable()) with { MaxDurability = maximum, Durability = durability }
            };
    }

    private bool IsCategory(MongoId id, MongoId category)
    {
        for (int depth = 0; depth < 24 && templates.TryGetValue(id, out var node); depth++, id = node.Parent)
            if (id == category)
                return true;
        return false;
    }
}

internal sealed record LootEconomyRules
{
    public required bool Enabled { get; init; }
    public required double MeleeKeepChance { get; init; }
    public required double ScavGunKeepChance { get; init; }
    public required double ServiceGunKeepChance { get; init; }
    public required double PremiumGunKeepChance { get; init; }
    public required double AttachmentKeepChance { get; init; }
    public required double PremiumAttachmentKeepChance { get; init; }
    public required double PremiumAmmoKeepChance { get; init; }
    public required double PremiumArmorKeepChance { get; init; }
    public required int PremiumAmmoPenetration { get; init; }
    public required int HighDamageAmmoPenetration { get; init; }
    public required int HighDamageAmmoDamage { get; init; }
    public required int PremiumArmorClass { get; init; }
    public required double PremiumWeaponValue { get; init; }
    public required double PremiumAttachmentValue { get; init; }
    public required double ScavGunDurabilityMinimum { get; init; }
    public required double ScavGunDurabilityMaximum { get; init; }
    public double ScavServiceWeaponWeight { get; init; } = .62;
    public double ScavPremiumEquipmentWeight { get; init; } = .16;
    public double ScavPremiumCargoWeight { get; init; } = .12;
    public bool TunePmcEquipment { get; init; }
    public bool TuneSniperScavs { get; init; }
    public bool FilterGuaranteedEquipment { get; init; }
    public bool TuneRaidersAndRogues { get; init; }
    public double ArmorDurabilityMinimum { get; init; } = .35;
    public double ArmorDurabilityMaximum { get; init; } = .6;
    public bool FilterPremiumBotAttachments { get; init; } = true;

    public static LootEconomyRules Load(string path)
    {
        var rules = JsonSerializer.Deserialize<LootEconomyRules>(File.ReadAllText(path)) ??
            throw new InvalidDataException("Missing economy settings.");
        double[] fractions = [rules.MeleeKeepChance, rules.ScavGunKeepChance, rules.ServiceGunKeepChance,
            rules.PremiumGunKeepChance, rules.AttachmentKeepChance, rules.PremiumAttachmentKeepChance,
            rules.PremiumAmmoKeepChance, rules.PremiumArmorKeepChance, rules.ScavGunDurabilityMinimum,
            rules.ScavGunDurabilityMaximum, rules.ScavServiceWeaponWeight, rules.ScavPremiumEquipmentWeight,
            rules.ScavPremiumCargoWeight, rules.ArmorDurabilityMinimum, rules.ArmorDurabilityMaximum];
        if (fractions.Any(value => value < 0 || value > 1) || rules.PremiumAmmoPenetration <= 0 ||
            rules.HighDamageAmmoPenetration <= 0 || rules.HighDamageAmmoDamage <= 0 || rules.PremiumArmorClass <= 0 ||
            rules.PremiumWeaponValue <= 0 || rules.PremiumAttachmentValue <= 0 ||
            rules.ScavServiceWeaponWeight <= 0 || rules.ScavPremiumEquipmentWeight <= 0 || rules.ScavPremiumCargoWeight <= 0 ||
            rules.ScavGunDurabilityMinimum <= 0 || rules.ScavGunDurabilityMinimum > rules.ScavGunDurabilityMaximum ||
            rules.ArmorDurabilityMinimum<=0 || rules.ArmorDurabilityMinimum>rules.ArmorDurabilityMaximum)
            throw new InvalidDataException("The economy settings contain invalid chances or combat thresholds.");
        return rules;
    }
}
