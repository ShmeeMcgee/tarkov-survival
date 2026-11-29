using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Eft.Match;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Utils;
using SPTarkov.Server.Core.Utils.Json;
using TarkovSurvival.Server;

var json = new JsonUtil([new SptJsonConverterRegistrator()]);
var account = json.Deserialize<SptProfile>(File.ReadAllText(args[0]))!;
Check(account.ProfileInfo?.Username?.StartsWith("SurvQa", StringComparison.Ordinal) == true, "QA input only");
string before = json.Serialize(account, false)!;
var request = json.Deserialize<EndLocalRaidRequestData>("{\"results\":{\"profile\":" + json.Serialize(account.CharacterData!.PmcData, false) + ",\"result\":" + json.Serialize(ExitStatus.LEFT, false) + "}}")!;
var wrapper = JsonNode.Parse(File.ReadAllBytes(args[1]))!;
var state = JsonNode.Parse(Convert.FromBase64String(wrapper["Payload"]!.GetValue<string>()))!;
var health = JsonNode.Parse(state["HealthJson"]!.GetValue<string>())!;
health["BodyParts"]!["Head"]!["Health"]!["Current"] = 20;
health["Energy"]!["Current"] = 25;
state["HealthJson"] = health.ToJsonString();
string map = state["Position"]!["Map"]!.GetValue<string>();
Check(SurvivalLivingExit.TryReadHealth(account, request, map, Envelope(state), json, out var restored) && restored!.BodyParts!["Head"].Health!.Current == 20 && restored.Energy!.Current == 25 && restored.UpdateTime > 0, "Exact partial living HP/vitals through actual native DTO");
Check(before == json.Serialize(account, false), "Reader leaves account untouched");
Check(!SurvivalLivingExit.TryReadHealth(account, request, "wrong-map", Envelope(state), json, out _), "Wrong map refused");
state["PendingArrival"] = new JsonObject { ["Kind"] = "respawn" };
Check(!SurvivalLivingExit.TryReadHealth(account, request, map, Envelope(state), json, out _), "Committed death refused");
state["PendingArrival"] = null;
health["BodyParts"]!["Head"]!["Health"]!["Current"] = 0; state["HealthJson"] = health.ToJsonString();
Check(!SurvivalLivingExit.TryReadHealth(account, request, map, Envelope(state), json, out _), "Dead health refused");
health["BodyParts"]!["Head"]!["Health"]!["Current"] = 20; health["Energy"]!["Current"] = 101; state["HealthJson"] = health.ToJsonString();
Check(!SurvivalLivingExit.TryReadHealth(account, request, map, Envelope(state), json, out _), "Invalid vital refused");
request.Results!.Result = ExitStatus.KILLED;
Check(!SurvivalLivingExit.TryReadHealth(account, request, map, [0], json, out _), "Killed exits skipped before decoding");
request.Results.Result = ExitStatus.LEFT; account.ProfileInfo!.Edition = "Standard";
Check(!SurvivalLivingExit.TryReadHealth(account, request, map, [0], json, out _), "Ordinary profiles skipped before decoding");
account.ProfileInfo.Edition = "Tarkov Survival";
bool corrupt = false; try { SurvivalLivingExit.TryReadHealth(account, request, map, [0], json, out _); } catch (InvalidDataException) { corrupt = true; }
Check(corrupt, "Corrupt committed data refused");
Console.WriteLine("PASS: native health DTO restores partial HP/vitals, death/pending/ordinary/wrong-map/invalid/corrupt states refused; input account untouched. Offline only.");
static byte[] Envelope(JsonNode value) { var bytes = Encoding.UTF8.GetBytes(value.ToJsonString()); return Encoding.UTF8.GetBytes(new JsonObject { ["Payload"] = Convert.ToBase64String(bytes), ["Checksum"] = Convert.ToBase64String(SHA256.HashData(bytes)) }.ToJsonString()); }
static void Check(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
