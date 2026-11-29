using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Bots;
using SPTarkov.Server.Core.Utils;
using SPTarkov.Server.Core.Utils.Json;
using TarkovSurvival.Server;
using Path = System.IO.Path;

var json = new JsonUtil([new SptJsonConverterRegistrator()]);
var templatesPath = Path.Combine(args[0], "SPT_Data", "database", "templates");
var templates = json.Deserialize<Dictionary<MongoId, TemplateItem>>(File.ReadAllText(Path.Combine(templatesPath, "items.json")))!;
var handbook = json.Deserialize<HandbookBase>(File.ReadAllText(Path.Combine(templatesPath, "handbook.json")))!;
var rules = LootEconomyRules.Load(args[1]);
var economy = new LootEconomy(templates, handbook.Items, rules);
var traderRulesPath = Path.Combine(Path.GetDirectoryName(args[1])!, "world-traders.json");
var catalog = WorldTraderCatalog.Load(traderRulesPath, templates, handbook.Items);
// The base supply catalog grew from water/bandage to a dozen supplies (Nov 23): check it matches its rules file instead.
var baseRules = System.Text.Json.JsonSerializer.Deserialize<WorldTraderRules>(File.ReadAllText(traderRulesPath))!;
Check(catalog.Offers.Count == baseRules.Offers.Count && catalog.Offers.Count > 0 && catalog.RestockSeconds == 3600 &&
    catalog.Offers.All(offer => offer.MaximumStock > 0) && catalog.Offers.Any(offer => offer.Template == "544fb25a4bdc2dfb738b4567"),
    "the base catalog offers every configured supply with positive stock limits and an hourly restock");
foreach (var offer in catalog.Offers)
{
    var originalPrice = handbook.Items.Single(item => item.Id.ToString() == offer.Template).Price!.Value;
    Check(offer.UnitPrice == checked((long)decimal.Ceiling((decimal)originalPrice * 1.5m)),
        "catalog prices come from the installed handbook, rounded upward once");
}
WorldTraderRules TraderRules() => System.Text.Json.JsonSerializer.Deserialize<WorldTraderRules>(File.ReadAllText(traderRulesPath))!;
Check(catalog.PolicyId.Length == 64 && catalog.PolicyId.All(character => char.IsDigit(character) || character is >= 'a' and <= 'f'),
    "catalog policy fingerprints are stable lowercase SHA256 IDs");
var reordered = TraderRules(); reordered.Offers.Reverse();
Check(WorldTraderCatalog.Create(reordered, templates, handbook.Items).PolicyId == catalog.PolicyId,
    "display ordering must not invalidate an otherwise identical quote");
var equivalent = TraderRules();
foreach (var offer in equivalent.Offers) offer.HandbookPriceMultiplier -= .000000001m;
Check(WorldTraderCatalog.Create(equivalent, templates, handbook.Items).PolicyId == catalog.PolicyId,
    "equivalent rounded prices must keep the effective policy identity");
void ChangedPolicy(Action<WorldTraderRules> change)
{
    var changed = TraderRules(); change(changed);
    Check(WorldTraderCatalog.Create(changed, templates, handbook.Items).PolicyId != catalog.PolicyId,
        "changed effective quote/stock policy must invalidate its fingerprint");
}
ChangedPolicy(policy => policy.Offers[0].Id += "-updated");
ChangedPolicy(policy => policy.Offers[0].Template = policy.Offers[1].Template);
ChangedPolicy(policy => policy.Offers[0].MaximumStock++);
ChangedPolicy(policy => policy.Offers[0].HandbookPriceMultiplier = 2);
ChangedPolicy(policy => policy.RestockSeconds = 7200);
var culture = System.Globalization.CultureInfo.CurrentCulture;
try
{
    System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
    Check(catalog.PolicyId == WorldTraderCatalog.Load(traderRulesPath, templates, handbook.Items).PolicyId,
        "machine display culture must not change the policy identity");
}
finally { System.Globalization.CultureInfo.CurrentCulture = culture; }
void RejectTrader(Action<WorldTraderRules> change)
{
    var changed = TraderRules(); change(changed);
    try { WorldTraderCatalog.Create(changed, templates, handbook.Items); }
    catch (InvalidDataException) { return; }
    throw new Exception("An invalid trader policy was accepted.");
}
RejectTrader(policy => policy.Schema = 2);
RejectTrader(policy => policy.RestockSeconds = 59);
RejectTrader(policy => policy.CurrencyTemplate = "5696686a4bdc2da3298b456a");
RejectTrader(policy => policy.Offers[1].Id = policy.Offers[0].Id);
RejectTrader(policy => policy.Offers[0].Id += "\n");
RejectTrader(policy => policy.Offers[0].MaximumStock = 0);
RejectTrader(policy => policy.Offers[0].MaximumStock = 21);
RejectTrader(policy => policy.Offers[0].HandbookPriceMultiplier = .5m);
RejectTrader(policy => policy.Offers[0].HandbookPriceMultiplier = 101);   // the limit is 100 since the full trader catalogs (Nov 23)
RejectTrader(policy => policy.Offers[0].Template = "ffffffffffffffffffffffff");
RejectTrader(policy => policy.Offers[0].Template = policy.CurrencyTemplate);
RejectTrader(policy => policy.Offers[0].Template = templates.First(pair => pair.Value.Properties?.QuestItem == true).Key.ToString());
Console.WriteLine("PASS: installed supply catalog, semantic policy fingerprints and invalid-policy rejection. This is catalog data, not native commerce.");

var shotgun = new MongoId("54491c4f4bdc2db1078b4568");
var grenadeLauncher = new MongoId("5e81ebcd8e146c7080625e15");
var basicAmmo = new MongoId("56dff3afd2720bba668b4567");
var premiumAmmo = new MongoId("59e0d99486f7744a32234762");
var water = new MongoId("5448fee04bdc2dbc018b4567");
var bandage = new MongoId("544fb25a4bdc2dfb738b4567");
var crate = templates.Values.Single(item => item.Name == "WeaponCrate").Id;
var stationary = new MongoId("5cdeb229d7f00c000e7ce174");
Check(economy.KeepChance(shotgun) == rules.ScavGunKeepChance &&
      economy.KeepChance(grenadeLauncher) == rules.PremiumGunKeepChance, "real weapon categories and stats");
Check(economy.KeepChance(basicAmmo) == 1 && economy.KeepChance(premiumAmmo) == rules.PremiumAmmoKeepChance,
    "real ammunition penetration distinguishes basic ammunition and BP");
Check(templates.ContainsKey(water) && templates.ContainsKey(bandage) &&
      economy.KeepChance(water) == 1 && economy.KeepChance(bandage) == 1, "supplies retain the installed odds");
var plate = templates.Values.First(item => item.Properties?.ArmorClass >= rules.PremiumArmorClass &&
    item.Parent == new MongoId("644120aa86ffbe10ee032b6f"));
Check(economy.KeepChance(plate.Id) == rules.PremiumArmorKeepChance, "plate class, not value, sets the armor tier");

var root = Item(1, crate);
var ordinary = Item(2, water, root);
var highEnd = Item(3, grenadeLauncher, root);
var child = Item(4, premiumAmmo, highEnd);
var container = Spawn("crate", root, true, [root, ordinary, highEnd, child]);
var staticWeapon = Item(5, stationary);
var mountedAmmo = Item(6, premiumAmmo, staticWeapon);
var emplacement = Spawn("emplacement", staticWeapon, true, [staticWeapon, mountedAmmo]);
var unforced = Item(7, shotgun);
var loose = Spawn("loose", unforced, false, [unforced]);
var guaranteed = loose with { IsAlwaysSpawn = true };
var removed = economy.Filter([container, emplacement, loose], new FixedRoll(.9));
Check(removed.Count == 2 && removed[0].Items!.Select(item => item.Id).SequenceEqual(new[] { root.Id, ordinary.Id }),
    "the filter removes complete premium item trees and keeps the native crate");
Check(ReferenceEquals(removed[1], emplacement) && emplacement.Items!.Count() == 2,
    "mounted weapons and their equipment are preserved");
Check(container.Items!.Count() == 4 && unforced.Upd == null, "the native input remains unchanged");
Check(economy.Filter([guaranteed], new FixedRoll(.99)).Count==(rules.FilterGuaranteedEquipment?0:1),
    "guaranteed ordinary equipment follows configured survival rarity");
var legacyEconomy=new LootEconomy(templates,handbook.Items,rules with { FilterGuaranteedEquipment=false });
Check(ReferenceEquals(legacyEconomy.Filter([guaranteed],new FixedRoll(.99)).Single(),guaranteed),"legacy guaranteed-spawn exemption remains configurable");
var mountedLoose=emplacement with { IsContainer=false,IsAlwaysSpawn=true };
Check(ReferenceEquals(economy.Filter([mountedLoose],new FixedRoll(.99)).Single(),mountedLoose),"stationary weapon fixtures remain untouched");
var questTemplate=templates.Values.First(item=>item.Properties?.QuestItem==true);
var questRoot=Item(9,questTemplate.Id);
var guaranteedQuest=Spawn("guaranteed-quest",questRoot,false,[questRoot]) with { IsAlwaysSpawn=true };
Check(ReferenceEquals(economy.Filter([guaranteedQuest],new FixedRoll(.99)).Single(),guaranteedQuest),"guaranteed native quest objects are preserved");
var kept = economy.Filter([loose], new FixedRoll(.1)).Single().Items!.Single();
Check(kept.Id == unforced.Id && kept.Upd?.Repairable?.Durability >= Math.Floor(100 * rules.ScavGunDurabilityMinimum) &&
      kept.Upd.Repairable.Durability <= Math.Floor(100 * rules.ScavGunDurabilityMaximum) &&
      kept.Upd.Repairable.MaxDurability == 100, "the retained low-tier gun has its original identity and worn condition");
var rareGun = Item(8, grenadeLauncher);
var rareKept = economy.Filter([Spawn("premium-loose", rareGun, false, [rareGun])], new FixedRoll(.001)).Single().Items!.Single();
Check(rareKept.Upd?.Repairable?.Durability <= 100 * rules.ScavGunDurabilityMaximum,
    "rare premium world guns receive wear too; boss bot generation is outside this filter");
Console.WriteLine($"PASS: classified installed gear from {templates.Count} templates and filtered native loose loot and crate fixtures.");

var assaultPath = Path.Combine(args[0], "SPT_Data", "database", "bots", "types", "assault.json");
var assault = json.Deserialize<BotType>(File.ReadAllText(assaultPath))!;
var raw = assault.BotInventory;
var originalWeapons = raw.Equipment[EquipmentSlots.FirstPrimaryWeapon].ToDictionary();
var originalAmmo = raw.Ammo["Caliber545x39"].ToDictionary();
var tuned = economy.ConfigureScav(assault);
var tiered = tuned.BotInventory;
Check(tiered.Equipment[EquipmentSlots.FirstPrimaryWeapon].Count == originalWeapons.Count &&
      tiered.Equipment[EquipmentSlots.FirstPrimaryWeapon].Any(item => item.Value < originalWeapons[item.Key]) &&
      tiered.Equipment[EquipmentSlots.FirstPrimaryWeapon].Where(item => originalWeapons[item.Key] > 0).All(item => item.Value > 0),
    "normal Scavs retain viable native weapons with lower weights on stronger gear");
Check(tiered.Ammo["Caliber545x39"][basicAmmo] == originalAmmo[basicAmmo] &&
      tiered.Ammo["Caliber545x39"].Any(item => item.Value < originalAmmo[item.Key]) &&
      raw.Ammo["Caliber545x39"].SequenceEqual(originalAmmo) &&
      raw.Equipment[EquipmentSlots.FirstPrimaryWeapon].SequenceEqual(originalWeapons),
    "premium ammo is rarer while basic ammo and shared pools remain intact");
Check(ReferenceEquals(assault.BotDifficulty, tuned.BotDifficulty), "native difficulty remains intact");
foreach (var botName in new[] { "assault", "marksman", "pmcbot", "exusec", "usec", "bear" })
{
    var bot = botName == "assault" ? assault : json.Deserialize<BotType>(File.ReadAllText(Path.Combine(args[0], "SPT_Data", "database", "bots", "types", botName + ".json")))!;
    var before = json.Serialize(bot.BotInventory.Mods, false);
    var filtered = economy.ConfigureScav(bot).BotInventory.Mods;
    int slots = 0, narrowed = 0, droppedPremium = 0, keptAllPremium = 0;
    foreach (var (parent, slotPool) in bot.BotInventory.Mods)
        foreach (var (slot, candidates) in slotPool)
        {
            slots++;
            var after = filtered[parent][slot];
            var premium = candidates.Where(economy.IsPremiumAttachmentTemplate).ToHashSet();
            Check(after.Count > 0 && after.IsSubsetOf(candidates), $"{botName} {slot}: filtered pool stays non-empty and native");
            if (premium.Count == 0) Check(after.SetEquals(candidates), $"{botName} {slot}: ordinary-only pool unchanged");
            else if (premium.Count == candidates.Count) { keptAllPremium++; Check(after.SetEquals(candidates), $"{botName} {slot}: all-premium pool kept so required parts survive"); }
            else { narrowed++; droppedPremium += premium.Count; Check(!after.Overlaps(premium) && after.SetEquals(candidates.Except(premium)), $"{botName} {slot}: premium alternatives removed"); }
        }
    Check(json.Serialize(bot.BotInventory.Mods, false) == before, $"{botName}: installed mod pools are not mutated");
    Check(filtered.Keys.ToHashSet().SetEquals(bot.BotInventory.Mods.Keys) && filtered.All(entry => entry.Value.Keys.ToHashSet().SetEquals(bot.BotInventory.Mods[entry.Key].Keys)),
        $"{botName}: every native weapon/gear parent and slot is still present");
    Console.WriteLine($"PASS: {botName} attachment pools: {slots} slots, {narrowed} narrowed, {droppedPremium} premium candidates removed, {keptAllPremium} all-premium slots kept.");
}
var ordinaryScav = new BotGenerationDetails { Role = "assault" };
Check(LootEconomy.IsOrdinaryScav(ordinaryScav) &&
      !LootEconomy.IsOrdinaryScav(ordinaryScav with { Role = "bossBully" }) &&
      !LootEconomy.IsOrdinaryScav(ordinaryScav with { IsPlayerScav = true }) &&
      !LootEconomy.IsOrdinaryScav(ordinaryScav with { IsPmc = true }) &&
      !LootEconomy.IsOrdinaryScav(ordinaryScav with { EventRole = "eventScav" }),
    "standard assault Scavs are the only scope of this tuning");
Console.WriteLine("PASS: installed assault loadouts preserved native compatibility with lower premium weapon and ammo weights.");
Check(economy.IsCommonCombatant(ordinaryScav with { IsPmc = true, Role = "pmcUSEC" }) == rules.TunePmcEquipment &&
      economy.IsCommonCombatant(ordinaryScav with { Role = "marksman" }) == rules.TuneSniperScavs &&
      !economy.IsCommonCombatant(ordinaryScav with { Role = "bossBully" }) &&
      !economy.IsCommonCombatant(ordinaryScav with { Role = "followerBully" }) &&
      economy.IsCommonCombatant(ordinaryScav with { Role = "exUsec" }) == rules.TuneRaidersAndRogues &&
      economy.IsCommonCombatant(ordinaryScav with { Role = "pmcBot" }) == rules.TuneRaidersAndRogues &&
      economy.IsCommonCombatant(ordinaryScav with { Role = "EXUSEC" }) == rules.TuneRaidersAndRogues &&
      !economy.IsCommonCombatant(ordinaryScav with { Role = "bossBully", IsPmc = true }) &&
      !economy.IsCommonCombatant(ordinaryScav with { IsPlayerScav = true }), "common/elite combatants configurable, boss entourages and player Scavs excluded");
var generatedGun = new Item { Id = new MongoId("000000000000000000000101"), Template = shotgun,
    Upd = new Upd { Repairable = new UpdRepairable { MaxDurability = 80, Durability = 70 } } };
var generated = new BotBase { Inventory = new BotBaseInventory { Items = [generatedGun] } };
var worn = economy.ApplyScavWear(generated, new FixedRoll(.5));
Check(worn.Inventory!.Items!.Single().Upd!.Repairable!.Durability <= 80 * rules.ScavGunDurabilityMaximum &&
      worn.Inventory.Items!.Single().Id == generatedGun.Id && generatedGun.Upd.Repairable.Durability == 70,
      "generated bot weapon wear preserves IDs/max condition and never mutates shared source");
var alreadyWorn = generated with { Inventory = generated.Inventory with { Items = [generatedGun with {
    Upd = generatedGun.Upd with { Repairable = generatedGun.Upd.Repairable with { Durability = 2 } } }] } };
Check(economy.ApplyScavWear(alreadyWorn, new FixedRoll(.5)).Inventory!.Items!.Single().Upd!.Repairable!.Durability == 2,
      "weapon wear never repairs an already damaged gun");
var armorItem=new Item { Id=new MongoId("000000000000000000000102"),Template=plate.Id,
    Upd=new Upd { Repairable=new UpdRepairable { MaxDurability=80,Durability=70 } } };
var armored=generated with { Inventory=generated.Inventory with { Items=[armorItem] } };
var wornPlate=economy.ApplyScavWear(armored,new FixedRoll(.5)).Inventory!.Items!.Single();
Check(wornPlate.Upd!.Repairable!.Durability>=Math.Floor(80*rules.ArmorDurabilityMinimum) &&
    wornPlate.Upd.Repairable.Durability<=Math.Floor(80*rules.ArmorDurabilityMaximum) &&
    wornPlate.Id==armorItem.Id && armorItem.Upd.Repairable.Durability==70,
    "generated armor/plate wear preserves identity/material/max and source state");
Console.WriteLine("PASS: configured PMC/sniper/Raider/Rogue scope, boss/guard exclusions, generated gun/armor wear and no automatic repair.");

static SptLootItem Item(int ordinal, MongoId template, SptLootItem? parent = null) =>
    new() { Id = new MongoId(ordinal.ToString("x24")), Template = template, ParentId = parent?.Id.ToString() };

static SpawnpointTemplate Spawn(string name, SptLootItem root, bool isContainer, IReadOnlyList<SptLootItem> items) =>
    new() { Id = name, Root = root.Id.ToString(), IsContainer = isContainer, Items = items };

static void Check(bool passed, string expectation)
{
    if (!passed)
        throw new InvalidOperationException("Economy verification failed: " + expectation);
}

sealed class FixedRoll(double value) : Random
{
    public override double NextDouble() => value;
}
