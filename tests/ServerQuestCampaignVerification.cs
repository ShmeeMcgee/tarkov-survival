// Read-only verification of the Survival quest campaign export against the installed SPT 4.1.6 database.
// Args: <SPT_Runtime> <config/quests-native folder>. Never starts a server or touches a profile.
using System.Text.Json.Nodes;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Utils;
using SPTarkov.Server.Core.Utils.Json;
using TarkovSurvival.Server;
using Path = System.IO.Path;

var json = new JsonUtil([new SptJsonConverterRegistrator()]);
string db = Path.Combine(args[0], "SPT_Data", "database");
var installed = json.Deserialize<Dictionary<MongoId, Quest>>(File.ReadAllText(Path.Combine(db, "templates/quests.json")))!;
var items = json.Deserialize<Dictionary<MongoId, TemplateItem>>(File.ReadAllText(Path.Combine(db, "templates/items.json")))!.Keys.ToArray();
var traders = Directory.GetDirectories(Path.Combine(db, "traders")).Select(path => new MongoId(Path.GetFileName(path))).ToArray();
var campaign = SurvivalQuestScope.Load(args[1], json, installed, traders, items);
Check(campaign.Quests.Count == 150, "all 150 exported quests deserialize into native SPT Quest models and validate");
Check(campaign.Quests.Values.Select(quest => quest.TraderId).Distinct().Count() == 8, "campaign covers the 8 kept traders (BTR, Lightkeeper, Ref, Storyteller retired)");

// Round trip through SPT's own serializer must not drop or invent any exported field.
var raw = JsonNode.Parse(File.ReadAllText(Path.Combine(args[1], "survival-quests.json")))!.AsObject();
int lost = 0;
foreach (var (id, quest) in campaign.Quests)
{
    var again = JsonNode.Parse(json.Serialize(quest, false)!)!;
    lost += Diff(raw[id.ToString()]!, again, id.ToString());
}
Check(lost == 0, "SPT serializer round trip preserves every exported field");

// Native shape: deserialized conditions keep their native types and counters.
var all = campaign.Quests.Values.SelectMany(quest => quest.Conditions!.AvailableForFinish!).ToArray();
Check(all.Count(condition => condition.ConditionType == "HandoverItem") > 0 && all.Count(condition => condition.ConditionType == "CounterCreator") > 0,
    "hand-in and counter conditions survive native deserialization");

// Negative validation cases on detached copies.
Reject("collision with an installed quest", folder => Mutate(folder, quests =>
{
    var first = quests.First(); var key = installed.Keys.First().ToString();
    var node = first.Value!.DeepClone(); node["_id"] = key; quests.Remove(first.Key); quests[key] = node;
}));
Reject("unknown trader", folder => Mutate(folder, quests => quests.First().Value!["traderId"] = "000000000000000000000000"));
Reject("prerequisite outside the campaign", folder => Mutate(folder, quests =>
{
    var quest = quests.Select(entry => entry.Value!).First(node => node["conditions"]!["AvailableForStart"]!.AsArray().Count > 0);
    quest["conditions"]!["AvailableForStart"]![0]!["target"] = installed.Keys.First().ToString();
}));
Reject("unknown hand-in item", folder => Mutate(folder, quests =>
{
    var condition = quests.Select(entry => entry.Value!).SelectMany(node => node["conditions"]!["AvailableForFinish"]!.AsArray())
        .First(node => (string?)node!["conditionType"] == "HandoverItem")!;
    condition["target"] = new JsonArray("ffffffffffffffffffffffff");
}));
Reject("missing locale", folder =>
{
    var locales = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "survival-locales-en.json")))!.AsObject();
    locales.Remove(locales.First(entry => entry.Key.EndsWith(" name")).Key);
    File.WriteAllText(Path.Combine(folder, "survival-locales-en.json"), locales.ToJsonString());
});

// Scope rules.
var survivalQa = Profile("Tarkov Survival", "SurvQaFixture");
var survivalHuman = Profile("Tarkov Survival", "SurvivalLab");
var ordinary = Profile("Standard", "SurvQaOther");
var qaOnly = new QuestCampaignSettings(true, true); var everyone = new QuestCampaignSettings(true, false);
Check(SurvivalQuestScope.InScope(survivalQa, qaOnly) && !SurvivalQuestScope.InScope(survivalHuman, qaOnly) && !SurvivalQuestScope.InScope(ordinary, qaOnly),
    "default QA-only scope admits only the disposable Survival QA profile");
Check(SurvivalQuestScope.InScope(survivalHuman, everyone) && !SurvivalQuestScope.InScope(ordinary, everyone) &&
    !SurvivalQuestScope.InScope(survivalQa, new QuestCampaignSettings(false, false)), "broad scope stays Survival-edition only; disabled admits none");
var ids = campaign.Quests.Keys.ToHashSet();
var vanillaDone = installed.Keys.First(); var vanillaOpen = installed.Keys.Skip(1).First();
var response = new List<Quest> { installed[vanillaDone], installed[vanillaOpen], campaign.Quests.Values.First() };
var saved = new Dictionary<MongoId, QuestStatusEnum> { [vanillaDone] = QuestStatusEnum.Success, [vanillaOpen] = QuestStatusEnum.Started };
var scoped = SurvivalQuestScope.Filter(response, true, ids, saved);
Check(scoped.Count == 2 && scoped.Any(quest => quest.Id == vanillaDone) && scoped.Any(quest => ids.Contains(quest.Id)),
    "in-scope Survival response keeps campaign quests and completed vanilla history, retires open vanilla offerings");
var other = SurvivalQuestScope.Filter(response, false, ids, saved);
Check(other.Count == 2 && other.All(quest => !ids.Contains(quest.Id)), "out-of-scope profiles never receive campaign quests");
// Jaeger starts unlocked for in-scope Survival profiles. Uses an in-memory copy of the real QA profile (file is only read).
{
    string qaPath = Path.Combine(args[0], "user", "profiles", "6afe813185e3293368e87de4.json");
    var qa = json.Deserialize<SptProfile>(File.ReadAllText(qaPath))!;
    var qaTraders = qa.CharacterData!.PmcData!.TradersInfo!;
    var prapor = new MongoId("54cb50c76803fa8b248b4571");
    var before = (qaTraders[prapor].Unlocked, qaTraders[prapor].Standing, qaTraders[SurvivalQuestScope.Jaeger].Standing, qaTraders[SurvivalQuestScope.Jaeger].LoyaltyLevel);
    bool changed = SurvivalQuestScope.UnlockStartingTraders(qa);
    Check(qaTraders[SurvivalQuestScope.Jaeger].Unlocked == true && !SurvivalQuestScope.UnlockStartingTraders(qa) &&
        before == (qaTraders[prapor].Unlocked, qaTraders[prapor].Standing, qaTraders[SurvivalQuestScope.Jaeger].Standing, qaTraders[SurvivalQuestScope.Jaeger].LoyaltyLevel),
        $"Jaeger unlock sets only his Unlocked flag and is idempotent (was locked: {changed})");
    Check(!SurvivalQuestScope.UnlockStartingTraders(ordinary), "profiles without trader data are left alone");
}
// Harmony binds postfix parameters by name at patch time, so compile success alone is not enough
// (a "sessionId" vs installed "sessionID" mismatch crashed the first live server start).
// Apply the real patches in this process only, together with the existing availability transpiler, exactly as the server does.
{
    var clientMethod = HarmonyLib.AccessTools.DeclaredMethod(typeof(SPTarkov.Server.Core.Helpers.Quest.QuestHelper), "GetClientQuests", [typeof(MongoId)]);
    var repeatableMethod = HarmonyLib.AccessTools.DeclaredMethod(typeof(SPTarkov.Server.Core.Controllers.RepeatableQuestController), "GetClientRepeatableQuests", [typeof(MongoId)]);
    var harmony = new HarmonyLib.Harmony("verification.quest-campaign");
    try
    {
        harmony.Patch(clientMethod, transpiler: new HarmonyLib.HarmonyMethod(typeof(QuestTemplateRecovery), nameof(QuestTemplateRecovery.RewriteProfileLookup)));
        harmony.Patch(clientMethod, postfix: new HarmonyLib.HarmonyMethod(typeof(SurvivalQuestCampaign), nameof(SurvivalQuestCampaign.AfterClientQuests)));
        harmony.Patch(repeatableMethod, postfix: new HarmonyLib.HarmonyMethod(typeof(SurvivalQuestCampaign), nameof(SurvivalQuestCampaign.AfterRepeatables)));
        var patched = HarmonyLib.Harmony.GetPatchInfo(clientMethod)!;
        Check(patched.Transpilers.Count == 1 && patched.Postfixes.Count == 1 && HarmonyLib.Harmony.GetPatchInfo(repeatableMethod)!.Postfixes.Count == 1,
            "live Harmony patches apply: availability transpiler + campaign postfix on GetClientQuests, postfix on GetClientRepeatableQuests");
    }
    finally { harmony.UnpatchSelf(); }
}
Console.WriteLine("Read-only: no server started, no account created, no profile or database file modified.");

SptProfile Profile(string edition, string name) => json.Deserialize<SptProfile>(new JsonObject
{
    ["info"] = new JsonObject { ["id"] = "6afe813185e3293368e87de0", ["username"] = name, ["edition"] = edition },
    ["characters"] = new JsonObject { ["pmc"] = new JsonObject { ["_id"] = "6afe813185e3293368e87de0", ["Info"] = new JsonObject { ["Nickname"] = name } } }
}.ToJsonString())!;

void Mutate(string folder, Action<JsonObject> change)
{
    var quests = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "survival-quests.json")))!.AsObject();
    change(quests);
    File.WriteAllText(Path.Combine(folder, "survival-quests.json"), quests.ToJsonString());
}

void Reject(string name, Action<string> corrupt)
{
    string folder = Path.Combine(Path.GetTempPath(), "survival-campaign-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try
    {
        foreach (var file in Directory.GetFiles(args[1], "*.json")) File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
        corrupt(folder);
        try { SurvivalQuestScope.Load(folder, json, installed, traders, items); }
        catch (InvalidDataException) { Console.WriteLine("PASS: rejected " + name); return; }
        throw new Exception("FAILED: accepted " + name);
    }
    finally { Directory.Delete(folder, true); }
}

int Diff(JsonNode? expected, JsonNode? actual, string at)
{
    if (expected is JsonObject e)
    {
        if (actual is not JsonObject a) { Console.WriteLine("shape changed at " + at); return 1; }
        int n = 0;
        foreach (var (k, v) in e) if (!a.ContainsKey(k)) { Console.WriteLine("dropped " + at + "." + k); n++; } else n += Diff(v, a[k], at + "." + k);
        foreach (var (k, _) in a) if (!e.ContainsKey(k) && a[k] is not null) { Console.WriteLine("invented " + at + "." + k); n++; }
        return n;
    }
    if (expected is JsonArray ea)
    {
        if (actual is not JsonArray aa || aa.Count != ea.Count) { Console.WriteLine("array changed at " + at); return 1; }
        int n = 0; for (int i = 0; i < ea.Count; i++) n += Diff(ea[i], aa[i], at + "[" + i + "]"); return n;
    }
    if (expected is JsonValue ev && actual is JsonValue av)
    {
        if (ev.ToJsonString() == av.ToJsonString()) return 0;
        if (double.TryParse(ev.ToString(), out var x) && double.TryParse(av.ToString(), out var y) && x == y) return 0;
        Console.WriteLine($"value changed at {at}: {ev.ToJsonString()} -> {av.ToJsonString()}"); return 1;
    }
    if (expected == null && actual == null) return 0;
    Console.WriteLine("null mismatch at " + at); return 1;
}

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception("FAILED: " + message);
    Console.WriteLine("PASS: " + message);
}
