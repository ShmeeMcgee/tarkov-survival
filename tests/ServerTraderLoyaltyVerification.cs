using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using SPTarkov.Server.Core.Helpers.Traders;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Utils;
using SPTarkov.Server.Core.Utils.Json;
using TarkovSurvival.Server;
using Path = System.IO.Path;

var json = new JsonUtil([new SptJsonConverterRegistrator()]);
var account = json.Deserialize<SptProfile>(File.ReadAllText(args[1]))!;
Check(account.ProfileInfo!.Username!.StartsWith("SurvQa", StringComparison.Ordinal) && account.ProfileInfo.Edition == "Tarkov Survival", "Existing QA input only");
string original = json.Serialize(account, false)!;
var pmc = account.CharacterData!.PmcData!;
var saves = new SaveServer(null!, [], json, null!, null!, null!, null!, null!);
((System.Collections.Concurrent.ConcurrentDictionary<MongoId, SptProfile>)AccessTools.Field(typeof(SaveServer), "profiles").GetValue(saves)!)[pmc.Id!.Value] = account;
typeof(SurvivalTraderLoyalty).GetField("active", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, new SurvivalTraderLoyalty(saves, null!));
var scopedRequirement = new TraderLoyaltyLevel { MinLevel = 42 };
Check(SurvivalTraderLoyalty.RequiredLevel(scopedRequirement, pmc) == 0, "Survival account scope");
Check(!SurvivalTraderLoyalty.IsSurvival(null, pmc) && !SurvivalTraderLoyalty.IsSurvival(account, null), "Missing account/player refused");
var foreign = json.Deserialize<PmcData>(json.Serialize(pmc, false)!)!;
foreign.Id = new MongoId("aaaaaaaaaaaaaaaaaaaaaaaa");
Check(!SurvivalTraderLoyalty.IsSurvival(account, foreign) && SurvivalTraderLoyalty.RequiredLevel(scopedRequirement, foreign) == 42, "Unknown/foreign identity retains gate");
var native = AccessTools.DeclaredMethod(typeof(TraderHelper), nameof(TraderHelper.LevelUp), [typeof(MongoId), typeof(PmcData)]);
var instructions = PatchProcessor.GetOriginalInstructions(native);
var rewritten = SurvivalTraderLoyalty.RewriteLevelRequirement(instructions).ToList();
var getter = AccessTools.PropertyGetter(typeof(TraderLoyaltyLevel), nameof(TraderLoyaltyLevel.MinLevel));
int changed = instructions.FindIndex(value => Equals(value.operand, getter));
Check(rewritten.Count == instructions.Count + 1 && changed >= 0, "One level operand adapted");
for (int i = 0; i < instructions.Count; i++)
    if (i != changed) Check(instructions[i].opcode == rewritten[i + (i > changed ? 1 : 0)].opcode && Equals(instructions[i].operand, rewritten[i + (i > changed ? 1 : 0)].operand), "All other native instructions preserved");
Check(Equals(instructions[changed].operand, getter), "Source instructions unchanged");
foreach (var invalid in new[] { instructions.Where(value => !Equals(value.operand, getter)), instructions.Concat([new CodeInstruction(OpCodes.Callvirt, getter)]) })
{
    bool refused = false; try { SurvivalTraderLoyalty.RewriteLevelRequirement(invalid).ToList(); } catch (InvalidOperationException) { refused = true; }
    Check(refused, "Unsupported native shape refused");
}

var definitions = new TradersTable();
var traderId = new MongoId("54cb57776803fa99248b456e");
var traderBase = json.Deserialize<TraderBase>(File.ReadAllText(Path.Combine(args[0], "SPT_Data/database/traders", traderId.ToString(), "base.json")))!;
definitions[traderId] = new Trader { Base = traderBase, Assort = null!, Dialogue = null!, QuestAssort = null! };
var globals = json.Deserialize<GlobalTable>(File.ReadAllText(Path.Combine(args[0], "SPT_Data/database/globals.json")))!;
var helper = (TraderHelper)RuntimeHelpers.GetUninitializedObject(typeof(TraderHelper));
AccessTools.Field(typeof(TraderHelper), "<globalTable>P").SetValue(helper, globals);
AccessTools.Field(typeof(TraderHelper), "<traderTable>P").SetValue(helper, definitions);
string tablesBefore = json.Serialize(traderBase, false)!;
var harmony = new Harmony("private.survival.loyalty.offline-test");
try
{
    harmony.Patch(native, transpiler: new HarmonyMethod(typeof(SurvivalTraderLoyalty), nameof(SurvivalTraderLoyalty.RewriteLevelRequirement)));
    // Synthetic detached inputs; actual pinned native LevelUp handles all comparisons.
    for (int target = 2; target <= 4; target++)
    {
        var requirement = traderBase.LoyaltyLevels![target - 1];
        double standing = requirement.MinStanding!.Value;
        double expenditure = requirement.MinSalesSum!.Value;
        Run("Tarkov Survival", standing, expenditure, target, "Both requirements unlock at level one");
        Run("Tarkov Survival", standing - .01, expenditure, target - 1, "Standing still required");
        Run("Tarkov Survival", standing, expenditure - 1, target - 1, "Money still required");
        Run("Standard", standing, expenditure, 1, "Ordinary edition retains level gate");
    }
    Check(json.Serialize(account, false) == original && json.Serialize(traderBase, false) == tablesBefore, "Input account and native shared requirements unchanged");
}
finally { harmony.UnpatchSelf(); typeof(SurvivalTraderLoyalty).GetField("active", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, null); }
Console.WriteLine("PASS: actual native loyalty calculation at PMC level one; LL2/3/4 require both rep and expenditure, ordinary edition level gates retained, shared database and input profile unchanged.");
Console.WriteLine("Detached synthetic progress only; no server started or account/profile saved.");

void Run(string edition, double standing, double expenditure, int expected, string label)
{
    var view = json.Deserialize<PmcData>(json.Serialize(pmc, false)!)!;
    view.Info!.Experience = 0; view.Info.Level = 1;
    view.TradersInfo![traderId].Standing = standing; view.TradersInfo[traderId].SalesSum = expenditure;
    view.TradersInfo[traderId].LoyaltyLevel = 1;
    string? old = account.ProfileInfo.Edition; account.ProfileInfo.Edition = edition;
    try { helper.LevelUp(traderId, view); }
    finally { account.ProfileInfo.Edition = old; }
    Check(view.TradersInfo[traderId].LoyaltyLevel == expected && view.Info.Level == 1 && view.Info.Experience == 0,
        label + $" edition={edition} expected={expected} actual={view.TradersInfo[traderId].LoyaltyLevel} level={view.Info.Level} scope={SurvivalTraderLoyalty.IsSurvival(account, view)} operand={SurvivalTraderLoyalty.RequiredLevel(traderBase.LoyaltyLevels![1], view)}");
}
static void Check(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
