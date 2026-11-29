using System.Reflection;
using Path = System.IO.Path;
using SPTarkov.Server.Core.Models.Eft.Common;
using System.Reflection.Emit;
using System.Text.Json.Nodes;
using HarmonyLib;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Utils;
using SPTarkov.Server.Core.Utils.Json;
using TarkovSurvival.Server;

var json = new JsonUtil([new SptJsonConverterRegistrator()]);
var templates = json.Deserialize<Dictionary<MongoId, TemplateItem>>(File.ReadAllText(Path.Combine(args[0], "SPT_Data/database/templates/items.json")))!;
var input = File.ReadAllText(args[1]);
SptProfile Read()
{
    var profile = json.Deserialize<SptProfile>(input)!;
    var inventory = profile.CharacterData?.PmcData?.Inventory ?? throw new Exception("Missing PMC inventory fixture.");
    var missing = new MongoId("ffffffffffffffffffffffff");
    Check(inventory.Items != null && inventory.Items.All(item => item.Id != missing), "missing-reference fixture ID is unused");
    inventory.QuestRaidItems = missing; // Test setup on a detached DTO only.
    return profile;
}
BotBaseInventory Inventory(SptProfile profile) => profile.CharacterData?.PmcData?.Inventory ?? throw new Exception("Missing PMC inventory fixture.");
var original = Read();
Check(original.ProfileInfo!.Edition == "Tarkov Survival" && original.ProfileInfo!.Username!.StartsWith("SurvQa", StringComparison.OrdinalIgnoreCase), "existing QA input only");
string Write(SptProfile profile) => json.Serialize(profile, false)!;
var repair = Read(); var inventory = Inventory(repair);
var references = inventory.Items!.ToArray(); var before = JsonNode.Parse(Write(repair))!;
var candidate = inventory.Items.Single(item => item.Template.ToString() == QuestRootReferences.RaidTemplate && item.ParentId == null);
Check(!inventory.Items.Any(item => item.Id == inventory.QuestRaidItems), "fixture requires the observed stale backend root reference");
Check(QuestRootReferences.Repair(repair, templates), "stale root repaired");
var expected = before.DeepClone(); expected["characters"]!["pmc"]!["Inventory"]!["questRaidItems"] = candidate.Id.ToString();
Check(JsonNode.DeepEquals(expected, JsonNode.Parse(Write(repair))), "only the questRaidItems scalar changed");
Check(references.Zip(inventory.Items).All(pair => ReferenceEquals(pair.First, pair.Second)), "item objects and ordering retained");
Check(!QuestRootReferences.Repair(repair, templates), "correct reference remains idempotent");
var reloaded = json.Deserialize<SptProfile>(Write(repair))!;
Check(Inventory(reloaded).QuestRaidItems == candidate.Id, "native serialized round trip preserves repaired reference");

foreach (var scope in new[] { "edition", "username", "nickname" })
{
    var profile = Read();
    if (scope == "edition") profile.ProfileInfo!.Edition = "SPT Zero to hero";
    if (scope == "username") profile.ProfileInfo!.Username = "OrdinaryProfile";
    if (scope == "nickname") profile.CharacterData!.PmcData!.Info!.Nickname = "OrdinaryProfile";
    var prior = Write(profile);
    Check(!QuestRootReferences.Repair(profile, templates) && Write(profile) == prior, "ordinary scope unchanged: " + scope);
}

void Reject(Action<SptProfile> setup, string label)
{
    var profile = Read(); setup(profile); string prior = Write(profile); bool denied = false;
    try { QuestRootReferences.Repair(profile, templates); } catch (InvalidDataException) { denied = true; }
    Check(denied && Write(profile) == prior, "invalid graph unchanged: " + label);
}
Reject(p => Inventory(p).Items!.Add(new Item { Id = new MongoId("111111111111111111111111"), Template = new MongoId(QuestRootReferences.RaidTemplate) }), "ambiguous roots");
Reject(p => Inventory(p).Items!.Add(Inventory(p).Items![0]), "duplicate identity");
Reject(p => Inventory(p).Items!.Add(new Item { Id = new MongoId("222222222222222222222222"), Template = new MongoId("5449016a4bdc2d6f028b456f"), ParentId = candidate.Id.ToString(), SlotId = "main" }), "ordinary descendant");
Reject(p => Inventory(p).Items!.Add(new Item { Id = new MongoId("333333333333333333333333"), Template = new MongoId("444444444444444444444444"), ParentId = candidate.Id.ToString(), SlotId = "main" }), "unknown descendant");
Reject(p => Inventory(p).Items!.RemoveAll(item => item.Template.ToString() == QuestRootReferences.RaidTemplate), "missing intrinsic root");

var save = AccessTools.DeclaredMethod(typeof(SaveServer), nameof(SaveServer.SaveProfileAsync), [typeof(MongoId), typeof(CancellationToken)]);
var machine = save.GetCustomAttribute<System.Runtime.CompilerServices.AsyncStateMachineAttribute>()!.StateMachineType;
var move = AccessTools.DeclaredMethod(machine, "MoveNext");
var originalInstructions = PatchProcessor.GetOriginalInstructions(move);
var rewritten = QuestRootPersistence.RewriteSave(originalInstructions).ToList();
Check(rewritten.Count == originalInstructions.Count && rewritten.Count(i => i.operand is MethodInfo m && m.Name == nameof(QuestRootPersistence.SerializeForSave)) == 1, "one real native serialization call replaced");
foreach (var count in new[] { 0, 2 })
{
    bool denied = false;
    var call = originalInstructions.Single(i => i.operand is MethodInfo m && m.DeclaringType == typeof(JsonUtil) && m.Name == "Serialize");
    try { QuestRootPersistence.RewriteSave(Enumerable.Repeat(call, count)).ToArray(); } catch (InvalidOperationException) { denied = true; }
    Check(denied, "unsupported serializer shape rejected");
}
foreach (var name in new[] { "WaitAsync", "Release" })
{
    bool denied = false;
    var missingLock = originalInstructions.Where(i => !(i.operand is MethodInfo m && m.DeclaringType == typeof(SemaphoreSlim) && m.Name == name));
    try { QuestRootPersistence.RewriteSave(missingLock).ToArray(); } catch (InvalidOperationException) { denied = true; }
    Check(denied, "missing native save-lock boundary rejected: " + name);
}
var hooks = new Harmony("private.survival.quest-root-offline-test");
try { hooks.Patch(move, transpiler: new HarmonyMethod(typeof(QuestRootPersistence), nameof(QuestRootPersistence.RewriteSave))); }
finally { hooks.UnpatchSelf(); }
Check(QuestRootPersistence.SerializeForSave(json, original, false) == Write(original), "inactive bridge preserves native serialization");
Check(File.ReadAllText(args[1]) == input, "input profile file unchanged");
Console.WriteLine("PASS: QA-only root-reference repair changes one scalar, retains exact item objects/state, native JSON round trip, invalid graph refusal and actual Harmony async serializer rewrite.");
Console.WriteLine("Offline clones only: no server started, profile saved, game launched or account created.");
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

