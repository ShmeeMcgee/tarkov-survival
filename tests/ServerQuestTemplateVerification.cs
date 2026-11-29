using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HarmonyLib;
using SPTarkov.Server.Core.Helpers.Quest;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Utils;
using SPTarkov.Server.Core.Utils.Json;
using TarkovSurvival.Server;
using Path = System.IO.Path;

var json = new JsonUtil([new SptJsonConverterRegistrator()]);
var installed = json.Deserialize<Dictionary<MongoId, Quest>>(File.ReadAllText(Path.Combine(args[0], "SPT_Data/database/templates/quests.json")))!;
var profile = json.Deserialize<SptProfile>(File.ReadAllText(args[1]))!;
Check(SavedQuestTemplates.IsQa(profile), "existing QA input only");
var committedInput = File.ReadAllBytes(args[2]);
long inputRevision = SavedQuestTemplates.ReadCommitted(committedInput).Revision;
var caseId = new MongoId("5969f9e986f7741dde183a50");
var firstId = new MongoId("657315ddab5a49b71f098853");
// Synthetic status metadata on detached bytes only, so this regression does not
// require mutating a real account into a particular quest state.
var fixtureJournal = new JsonObject { ["Schema"] = 1, ["Counters"] = new JsonArray(new JsonObject { ["id"] = "5969fa8986f7741ddc2d3154", ["value"] = 1 }),
    ["Quests"] = new JsonArray(new JsonObject { ["qid"] = caseId.ToString(), ["status"] = "AvailableForFinish", ["startTime"] = 0, ["statusTimers"] = new JsonObject() },
        new JsonObject { ["qid"] = firstId.ToString(), ["status"] = "Success", ["startTime"] = 0, ["statusTimers"] = new JsonObject() }) };
var envelope = Envelope(new JsonObject { ["Schema"] = 1, ["Revision"] = inputRevision, ["QuestProgressJson"] = fixtureJournal.ToJsonString() }.ToJsonString());
var actual = SavedQuestTemplates.ReadCommitted(envelope);
var savedStatus = QuestStatusEnum.AvailableForFinish;
var current = new List<Quest> { Clone(installed[firstId]) }; current[0].SptStatus = QuestStatusEnum.AvailableForStart;
string before = json.Serialize(current, false)!, profileBefore = json.Serialize(profile, false)!;
string definitionsBefore = json.Serialize(new[] { installed[firstId], installed[caseId] }, false)!;
int adaptations = 0;
var result = SavedQuestTemplates.Recover(profile, envelope, current, installed, json, additions =>
{
    adaptations++; Check(additions.Count == 1 && additions[0].Id == caseId, "edition adaptation receives only missing definitions");
    return additions;
});
Check(result.Recovered == 2 && result.Revision == actual.Revision && adaptations == 1, "one missing and one stale committed status recovered");
Check(result.Quests.Count == 2 && result.Quests.Single(quest => quest.Id == caseId).SptStatus == savedStatus &&
    result.Quests.Single(quest => quest.Id == firstId).SptStatus == QuestStatusEnum.Success, "exact committed statuses");
foreach (var quest in result.Quests)
{
    var expected = Clone(installed[quest.Id]); expected.SptStatus = actual.States[quest.Id];
    Check(json.Serialize(expected, false) == json.Serialize(quest, false), "all native template fields retained");
    Check(!ReferenceEquals(quest, installed[quest.Id]) && !current.Any(value => ReferenceEquals(value, quest)), "returned definitions are detached");
}
Check(json.Serialize(current, false) == before && json.Serialize(profile, false) == profileBefore &&
    json.Serialize(new[] { installed[firstId], installed[caseId] }, false) == definitionsBefore, "native input/profile/database unchanged");
var again = SavedQuestTemplates.Recover(profile, envelope, result.Quests, installed, json, _ => throw new Exception("Unexpected repeat adaptation"));
Check(again.Recovered == 0 && ReferenceEquals(again.Quests, result.Quests), "idempotent response");

foreach (var field in new[] { "edition", "username", "nickname" })
{
    var ordinary = json.Deserialize<SptProfile>(profileBefore)!;
    if (field == "edition") ordinary.ProfileInfo!.Edition = "SPT Zero to hero";
    if (field == "username") ordinary.ProfileInfo!.Username = "OrdinaryProfile";
    if (field == "nickname") ordinary.CharacterData!.PmcData!.Info!.Nickname = "OrdinaryProfile";
    var skipped = SavedQuestTemplates.Recover(ordinary, [0], current, null!, null!, null!);
    Check(ReferenceEquals(skipped.Quests, current) && skipped.Recovered == 0, "ordinary profile skipped before snapshot/dependencies: " + field);
}
Check(ReferenceEquals(SavedQuestTemplates.Recover(null, [0], current, null!, null!, null!).Quests, current), "absent profile skipped");

foreach (var status in Enum.GetValues<QuestStatusEnum>())
{
    var fixture = Snapshot(new JsonObject { ["Schema"] = 1, ["Counters"] = new JsonArray(), ["Quests"] = new JsonArray(new JsonObject { ["qid"] = caseId.ToString(), ["status"] = status.ToString() }) });
    var response = SavedQuestTemplates.Recover(profile, fixture, [], installed, json, additions => additions);
    Check(response.Recovered == (status is QuestStatusEnum.Started or QuestStatusEnum.AvailableForFinish or QuestStatusEnum.Success ? 1 : 0), "no unstarted/unsupported status unlocked: " + status);
}
var unknown = Snapshot(new JsonObject { ["Schema"] = 1, ["Counters"] = new JsonArray(), ["Quests"] = new JsonArray(new JsonObject { ["qid"] = "ffffffffffffffffffffffff", ["status"] = "Started" }) });
Check(SavedQuestTemplates.Recover(profile, unknown, [], installed, json, additions => additions).Recovered == 0, "unknown/repeatable definitions not invented");

void Reject(byte[] data, string label)
{
    bool denied = false; try { SavedQuestTemplates.ReadCommitted(data); } catch (InvalidDataException) { denied = true; }
    Check(denied, label);
}
Reject([0], "invalid JSON");
var wrapper = JsonNode.Parse(envelope)!.AsObject(); wrapper["Checksum"] = Convert.ToBase64String(new byte[32]);
Reject(Encoding.UTF8.GetBytes(wrapper.ToJsonString()), "checksum mismatch");
wrapper["Payload"] = "!"; Reject(Encoding.UTF8.GetBytes(wrapper.ToJsonString()), "invalid payload encoding");
var root = JsonNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(JsonNode.Parse(envelope)!["Payload"]!.GetValue<string>())))!.AsObject();
var journal = JsonNode.Parse(root["QuestProgressJson"]!.GetValue<string>())!.AsObject();
void RejectJournal(Action<JsonObject> change, string label)
{ var copy = journal.DeepClone().AsObject(); change(copy); Reject(Snapshot(copy), label); }
RejectJournal(value => value["Schema"] = 99, "unknown journal schema");
RejectJournal(value => value["Counters"] = null, "missing counters");
RejectJournal(value => value["Experience"] = -1, "negative experience");
RejectJournal(value => value["Quests"]![0]!["status"] = "2", "numeric status string refused");
RejectJournal(value => value["Quests"]![0]!["status"] = "Unknown", "unknown status refused");
RejectJournal(value => value["Quests"]![0]!["qid"] = "../not-an-id", "malformed quest identity");
RejectJournal(value => value["Quests"]!.AsArray().Add(value["Quests"]![0]!.DeepClone()), "duplicate quest identity");
RejectJournal(value => value["Counters"]![0]!["value"] = -1, "negative counter");
Reject(Envelope("{\"Schema\":1,\"Revision\":1,\"Revision\":2}"), "duplicate campaign property");
Reject(Envelope("{\"Schema\":2,\"Revision\":1}"), "unknown campaign schema");
Reject(Envelope("{\"Schema\":1,\"Revision\":-1}"), "negative revision");
bool editionDenied = false;
try { SavedQuestTemplates.Recover(profile, envelope, current, installed, json, _ => []); } catch (InvalidDataException) { editionDenied = true; }
Check(editionDenied && json.Serialize(current, false) == before && json.Serialize(profile, false) == profileBefore, "failed edition adaptation leaves inputs exact");

var native = AccessTools.DeclaredMethod(typeof(QuestHelper), nameof(QuestHelper.GetClientQuests), [typeof(MongoId)]);
var edition = AccessTools.DeclaredMethod(typeof(QuestHelper), "UpdateQuestsForGameEdition", [typeof(List<Quest>), typeof(string)]);
Check(native?.ReturnType == typeof(List<Quest>) && edition?.ReturnType == typeof(List<Quest>), "installed native hook and edition adapter signatures");
Check(profileBefore == json.Serialize(profile, false) && before == json.Serialize(current, false), "all input DTOs still exact");
var originalPmc = profile.CharacterData!.PmcData!;
var basicProjection = SavedQuestProjection.Project(profile, envelope, json, _ => throw new Exception("Unexpected legacy level change"), _ => throw new Exception("Unexpected legacy loyalty change"))!;
Check(!ReferenceEquals(basicProjection, originalPmc) && basicProjection.Quests!.Count == 2 &&
    basicProjection.Quests.Single(quest => quest.QId == firstId).Status == QuestStatusEnum.Success, "native quest status DTO conversion on detached view");
var therapist = new MongoId("54cb57776803fa99248b456e");
var viewJournal = fixtureJournal.DeepClone().AsObject(); viewJournal["Experience"] = 12345;
viewJournal["Traders"] = new JsonObject { [therapist.ToString()] = new JsonObject { ["Standing"] = .22, ["SalesSum"] = 9876L, ["Unlocked"] = true, ["Disabled"] = false } };
viewJournal["Quests"]![0]!["statusTimers"] = new JsonObject { ["Started"] = 123.5, ["AvailableForFinish"] = 456.75 };
int levels = 0, loyalties = 0;
var projected = SavedQuestProjection.Project(profile, Snapshot(viewJournal), json,
    xp => { levels++; Check(xp == 12345, "committed XP supplied to native level delegate"); return 9; },
    view => { loyalties++; Check(!ReferenceEquals(view, originalPmc) && !ReferenceEquals(view.TradersInfo![therapist], originalPmc.TradersInfo![therapist]), "loyalty calculations receive only detached data"); view.TradersInfo![therapist].LoyaltyLevel = 3; })!;
Check(levels == 1 && loyalties == 1 && projected.Info!.Experience == 12345 && projected.Info.Level == 9 &&
    projected.TradersInfo![therapist].Standing == .22 && projected.TradersInfo[therapist].SalesSum == 9876 && projected.TradersInfo[therapist].LoyaltyLevel == 3 &&
    projected.Quests!.Single(quest => quest.QId == caseId).StatusTimers[QuestStatusEnum.AvailableForFinish] == 456.75, "committed XP/trader progress/status timers preserved for native checks");
var expectedView = json.Deserialize<PmcData>(json.Serialize(originalPmc, false)!)!;
expectedView.Quests = projected.Quests; expectedView.Info!.Experience = 12345; expectedView.Info.Level = 9;
expectedView.TradersInfo![therapist].Standing = .22; expectedView.TradersInfo[therapist].SalesSum = 9876;
expectedView.TradersInfo[therapist].Unlocked = true; expectedView.TradersInfo[therapist].Disabled = false; expectedView.TradersInfo[therapist].LoyaltyLevel = 3;
Check(json.Serialize(expectedView, false) == json.Serialize(projected, false) && profileBefore == json.Serialize(profile, false), "only detached eligibility fields changed; original profile/inventory exact");
foreach (var scope in new[] { "edition", "username", "nickname" })
{
    var ordinary = json.Deserialize<SptProfile>(profileBefore)!;
    if (scope == "edition") ordinary.ProfileInfo!.Edition = "SPT Zero to hero";
    if (scope == "username") ordinary.ProfileInfo!.Username = "OrdinaryProfile";
    if (scope == "nickname") ordinary.CharacterData!.PmcData!.Info!.Nickname = "OrdinaryProfile";
    Check(ReferenceEquals(SavedQuestProjection.Project(ordinary, [0], null!, null!, null!), ordinary.CharacterData!.PmcData), "projection skips ordinary profile before dependencies: " + scope);
}
void RejectProjection(Action<JsonObject> mutate, string label)
{
    var fixture = viewJournal.DeepClone().AsObject(); mutate(fixture); bool denied = false;
    try { SavedQuestProjection.Project(profile, Snapshot(fixture), json, _ => 9, _ => { }); } catch (InvalidDataException) { denied = true; }
    Check(denied && json.Serialize(profile, false) == profileBefore, "invalid projection leaves cache exact: " + label);
}
RejectProjection(value => value["Traders"]![therapist.ToString()]!["SalesSum"] = -1, "negative sales");
RejectProjection(value => value["Traders"]![therapist.ToString()]!["Unlocked"] = "true", "invalid native boolean");
RejectProjection(value => value["Traders"]!["ffffffffffffffffffffffff"] = value["Traders"]![therapist.ToString()]!.DeepClone(), "unknown trader");
RejectProjection(value => value["Quests"]![0]!["statusTimers"]!["Started"] = -1, "negative native status timer");
var originalInstructions = PatchProcessor.GetOriginalInstructions(native!);
var rewritten = QuestTemplateRecovery.RewriteProfileLookup(originalInstructions).ToList();
var lookup = AccessTools.DeclaredMethod(typeof(ProfileHelper), nameof(ProfileHelper.GetPmcProfile), [typeof(MongoId)]);
var bridge = AccessTools.DeclaredMethod(typeof(QuestTemplateRecovery), nameof(QuestTemplateRecovery.GetProjectedProfile));
Check(rewritten.Count == originalInstructions.Count && rewritten.Count(instruction => instruction.operand is MethodInfo target && target == bridge) == 1 &&
    originalInstructions.Count(instruction => instruction.operand is MethodInfo target && target == lookup) == 1, "one actual native lookup replaced without mutating source instructions");
Check(bridge.ReturnType == lookup.ReturnType && bridge.GetParameters()[0].ParameterType == typeof(ProfileHelper) && bridge.GetParameters()[1].ParameterType == typeof(MongoId) &&
    bridge.MethodImplementationFlags.HasFlag(MethodImplAttributes.NoInlining), "bridge preserves native stack and cannot be inlined");
for (int index = 0; index < rewritten.Count; index++)
    if (!(originalInstructions[index].operand is MethodInfo target && target == lookup))
        Check(rewritten[index].opcode == originalInstructions[index].opcode && Equals(rewritten[index].operand, originalInstructions[index].operand), "all native filtering instructions remain exact");
foreach (var invalid in new[] { originalInstructions.Where(instruction => !(instruction.operand is MethodInfo target && target == lookup)).ToList(),
    originalInstructions.Concat([new CodeInstruction(OpCodes.Callvirt, lookup)]).ToList() })
{
    bool denied = false; try { QuestTemplateRecovery.RewriteProfileLookup(invalid).ToList(); } catch (InvalidOperationException) { denied = true; }
    Check(denied, "unsupported zero/two-lookup native shape refused");
}
string directory = Path.Combine(args[3], "file-authority"); Directory.CreateDirectory(directory);
string savedFile = Path.Combine(directory, "campaign.json");
File.WriteAllBytes(savedFile, Envelope("{\"Schema\":1,\"Revision\":1}"));
File.WriteAllBytes(savedFile + ".latest", envelope);
using (var blocked = new FileStream(savedFile + ".lock", FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
    Check(SavedQuestTemplates.ReadCommitted(SavedQuestTemplates.ReadCommittedFile(savedFile)!).Revision == actual.Revision, "read-only latest remains authoritative while publication lock is held");
File.WriteAllText(savedFile + ".latest", "invalid");
Reject(SavedQuestTemplates.ReadCommittedFile(savedFile)!, "corrupt latest never falls back to stale primary");
File.Delete(savedFile + ".latest");
Check(SavedQuestTemplates.ReadCommitted(SavedQuestTemplates.ReadCommittedFile(savedFile)!).Revision == 1, "legacy primary used only when latest is absent");
File.Move(savedFile, savedFile + ".bak");
Check(SavedQuestTemplates.ReadCommittedFile(savedFile) == null, "backup alone never restores old progression");
using (var oversized = new FileStream(savedFile + ".latest", FileMode.CreateNew, FileAccess.Write)) oversized.SetLength((long)SavedQuestTemplates.MaximumEnvelopeBytes + 1);
bool sizeDenied = false; try { SavedQuestTemplates.ReadCommittedFile(savedFile); } catch (InvalidDataException) { sizeDenied = true; }
Check(sizeDenied, "oversized snapshot rejected before allocation"); File.Delete(savedFile + ".latest");
Console.WriteLine("PASS: committed checksum/schema/status recovery, detached native templates, edition adaptation boundary, no unstarted unlocks, unknown-definition refusal, invalid snapshot rejection and ordinary-profile admission.");
Console.WriteLine("PASS: read-only latest/legacy authority, held publication lock, corrupt latest refusal, backup exclusion and bounded file reads.");
Console.WriteLine("PASS: detached native quest/XP/trader/timer view, exact cache/inventory preservation, invalid/ordinary scope rejection and single-call native availability rewrite with unchanged filtering instructions.");
Console.WriteLine("Offline DTO tests only: no backend started, no profile/campaign saved, no native quest book or player constructed.");

Quest Clone(Quest quest) => json.Deserialize<Quest>(json.Serialize(quest, false)!)!;
byte[] Snapshot(JsonObject value) => Envelope(new JsonObject { ["Schema"] = 1, ["Revision"] = 123, ["QuestProgressJson"] = value.ToJsonString() }.ToJsonString());
byte[] Envelope(string payload)
{
    var bytes = Encoding.UTF8.GetBytes(payload);
    return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { Checksum = Convert.ToBase64String(SHA256.HashData(bytes)), Payload = Convert.ToBase64String(bytes) }));
}
void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
