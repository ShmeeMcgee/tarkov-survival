using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text.Json;
using HarmonyLib;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Quest;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Helpers.Traders;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Utils;
using Path = System.IO.Path;

namespace TarkovSurvival.Server;

// Atomic progress metadata and detached response reconciliation. Native
// availability evaluates the separate projection below; no persistence writes.
public static class SavedQuestTemplates
{
    public const int MaximumEnvelopeBytes = 64 * 1024 * 1024;
    public const int MaximumJournalCharacters = 4 * 1024 * 1024;

    public static byte[]? ReadCommittedFile(string path)
    {
        string committed = File.Exists(path + ".latest") ? path + ".latest" : path;
        if (!File.Exists(committed)) return null;
        using var input = new FileStream(committed, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (input.Length > MaximumEnvelopeBytes) throw new InvalidDataException("Campaign exceeds the quest recovery read limit.");
        using var bytes = new MemoryStream(); input.CopyTo(bytes);
        return bytes.ToArray();
    }

    // Set at load from quest-campaign.json: true once the campaign is enabled for every Survival character (QaOnly false).
    public static bool CampaignForAll;

    // Profiles whose campaign quest state is saved, recovered and projected: the QA profile, or every Survival
    // character once the campaign is enabled for all.
    public static bool InScope(SptProfile? profile) =>
        profile?.ProfileInfo?.Edition == "Tarkov Survival" && (CampaignForAll || IsQa(profile));

    public static bool IsQa(SptProfile? profile) =>
        profile?.ProfileInfo?.Edition == "Tarkov Survival" &&
        profile.ProfileInfo.Username?.StartsWith("SurvQa", StringComparison.OrdinalIgnoreCase) == true &&
        profile.CharacterData?.PmcData?.Info?.Nickname?.StartsWith("SurvQa", StringComparison.OrdinalIgnoreCase) == true;

    public static (List<Quest> Quests, int Recovered, long Revision) Recover(SptProfile? profile, byte[]? envelope,
        List<Quest> current, IReadOnlyDictionary<MongoId, Quest> installed, JsonUtil json,
        Func<List<Quest>, List<Quest>> applyEdition)
    {
        if (!InScope(profile) || envelope == null) return (current, 0, 0);
        var (states, revision) = ReadCommitted(envelope);
        var existing = current.ToDictionary(quest => quest.Id);
        var recoverable = states.Where(entry => installed.ContainsKey(entry.Key) &&
            entry.Value is QuestStatusEnum.Started or QuestStatusEnum.AvailableForFinish or QuestStatusEnum.Success).ToArray();
        int changed = recoverable.Count(entry => !existing.TryGetValue(entry.Key, out var quest) || quest.SptStatus != entry.Value);
        if (changed == 0) return (current, 0, revision);
        var output = json.Deserialize<List<Quest>>(json.Serialize(current, false)!) ?? throw new InvalidDataException("Invalid native quest response.");
        var additions = recoverable.Where(entry => !existing.ContainsKey(entry.Key))
            .Select(entry => json.Deserialize<Quest>(json.Serialize(installed[entry.Key], false)!) ??
                throw new InvalidDataException("Invalid installed quest template.")).ToList();
        var identities = additions.Select(quest => quest.Id).ToHashSet();
        if (additions.Count != identities.Count) throw new InvalidDataException("Duplicate recovery template identity.");
        if (additions.Count > 0)
        {
            additions = applyEdition(additions);
            if (additions.Count != identities.Count || !identities.SetEquals(additions.Select(quest => quest.Id)))
                throw new InvalidDataException("Native edition adaptation changed the template identities.");
        }
        output.AddRange(additions);
        var statuses = recoverable.ToDictionary(entry => entry.Key, entry => entry.Value);
        foreach (var quest in output)
            if (statuses.TryGetValue(quest.Id, out var status)) quest.SptStatus = status;
        return (output, changed, revision);
    }

    public static (Dictionary<MongoId, QuestStatusEnum> States, long Revision) ReadCommitted(byte[] envelope)
    {
        var result = ReadMetadata(envelope);
        return (result.States, result.Revision);
    }

    public static (Dictionary<MongoId, QuestStatusEnum> States, long Revision, string? Journal) ReadMetadata(byte[] envelope)
    {
        try
        {
            var root = ReadCampaign(envelope);
            long revision = root.GetProperty("Revision").GetInt64();
            var states = new Dictionary<MongoId, QuestStatusEnum>();
            if (!root.TryGetProperty("QuestProgressJson", out var value) || value.ValueKind == JsonValueKind.Null)
                return (states, revision, null);
            string journal = value.GetString() ?? throw new InvalidDataException("Missing quest journal.");
            if (journal.Length == 0 || journal.Length > MaximumJournalCharacters) throw new InvalidDataException("Quest journal size is invalid.");
            using var progress = JsonDocument.Parse(journal, new JsonDocumentOptions { MaxDepth = 128 });
            UniqueKeys(progress.RootElement);
            var quests = progress.RootElement.GetProperty("Quests");
            var counters = progress.RootElement.GetProperty("Counters");
            if (progress.RootElement.GetProperty("Schema").GetInt32() != 1 || quests.GetArrayLength() > 4096 || counters.GetArrayLength() > 16384)
                throw new InvalidDataException("Unsupported quest journal schema or count.");
            var counterIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var counter in counters.EnumerateArray())
            {
                UniqueKeys(counter);
                string id = counter.GetProperty("id").GetString() ?? "";
                double count = counter.GetProperty("value").GetDouble();
                if (id.Length != 24 || id.Any(character => !Uri.IsHexDigit(character)) || !counterIds.Add(id.ToLowerInvariant()) || !double.IsFinite(count) || count < 0)
                    throw new InvalidDataException("Invalid or duplicate native quest counter.");
            }
            if (progress.RootElement.TryGetProperty("Experience", out var experience) && experience.ValueKind != JsonValueKind.Null && experience.GetInt32() < 0)
                throw new InvalidDataException("Invalid saved quest experience.");
            foreach (var quest in quests.EnumerateArray())
            {
                UniqueKeys(quest);
                string id = quest.GetProperty("qid").GetString() ?? "";
                string statusName = quest.GetProperty("status").GetString() ?? "";
                if (id.Length != 24 || id.Any(character => !Uri.IsHexDigit(character)) ||
                    !Enum.TryParse<QuestStatusEnum>(statusName, false, out var status) || !Enum.IsDefined(status) ||
                    status.ToString() != statusName || !states.TryAdd(new MongoId(id), status))
                    throw new InvalidDataException("Invalid or duplicate saved quest status.");
            }
            return (states, revision, journal);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        { throw new InvalidDataException("The committed quest recovery snapshot is malformed.", error); }
    }

    public static JsonElement ReadCampaign(byte[] envelope)
    {
        try
        {
            if (envelope.Length == 0 || envelope.Length > MaximumEnvelopeBytes) throw new InvalidDataException("Campaign envelope size is invalid.");
            using var wrapper = JsonDocument.Parse(envelope, new JsonDocumentOptions { MaxDepth = 128 });
            UniqueKeys(wrapper.RootElement);
            var payload = Convert.FromBase64String(wrapper.RootElement.GetProperty("Payload").GetString()!);
            var digest = Convert.FromBase64String(wrapper.RootElement.GetProperty("Checksum").GetString()!);
            if (digest.Length != 32 || !CryptographicOperations.FixedTimeEquals(digest, SHA256.HashData(payload)))
                throw new InvalidDataException("Campaign checksum failed.");
            using var campaign = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 128 });
            UniqueKeys(campaign.RootElement);
            if (campaign.RootElement.GetProperty("Schema").GetInt32() != 1 ||
                !campaign.RootElement.GetProperty("Revision").TryGetInt64(out long revision) || revision < 0)
                throw new InvalidDataException("Unsupported campaign schema or revision.");
            return campaign.RootElement.Clone();
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        { throw new InvalidDataException("The committed campaign snapshot is malformed.", error); }
    }

    private static void UniqueKeys(JsonElement value)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
            if (!keys.Add(property.Name)) throw new InvalidDataException("Duplicate snapshot property.");
    }
}

[Injectable(TypePriority = OnLoadOrder.PostLoad + 4)]
public sealed class QuestTemplateRecovery(SaveServer saves, JsonUtil json,
    TraderHelper traders, TradersTable traderDefinitions,
    ISptLogger<QuestTemplateRecovery> logger) : IOnLoad
{
    private static QuestTemplateRecovery? active;
    private readonly HashSet<string> warned = new(StringComparer.Ordinal);

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var method = AccessTools.DeclaredMethod(typeof(QuestHelper), nameof(QuestHelper.GetClientQuests), [typeof(MongoId)]);
        var editionMethod = AccessTools.DeclaredMethod(typeof(QuestHelper), "UpdateQuestsForGameEdition", [typeof(List<Quest>), typeof(string)]);
        if (method?.ReturnType != typeof(List<Quest>) || editionMethod?.ReturnType != typeof(List<Quest>))
            throw new MissingMethodException("Pinned SPT 4.1.6 quest-template response contract changed.");
        var harmony = new Harmony("com.shmees.tarkovsurvival.saved-quest-templates");
        try { active = this; harmony.Patch(method, transpiler: new HarmonyMethod(typeof(QuestTemplateRecovery), nameof(RewriteProfileLookup))); }
        catch { harmony.UnpatchSelf(); active = null; throw; }
        logger.Success("Tarkov Survival QA quest availability uses a detached committed progress view; native requirements and profile data are preserved.");
        return Task.CompletedTask;
    }

    public static IEnumerable<CodeInstruction> RewriteProfileLookup(IEnumerable<CodeInstruction> source)
    {
        var instructions = source.Select(instruction => new CodeInstruction(instruction)).ToList();
        var original = AccessTools.DeclaredMethod(typeof(ProfileHelper), nameof(ProfileHelper.GetPmcProfile), [typeof(MongoId)]);
        var matches = instructions.Where(instruction => instruction.operand is MethodInfo method && method == original &&
            (instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt)).ToArray();
        if (matches.Length != 1 || original?.ReturnType != typeof(PmcData))
            throw new InvalidOperationException("Pinned native quest availability profile lookup changed.");
        matches[0].opcode = OpCodes.Call;
        matches[0].operand = AccessTools.DeclaredMethod(typeof(QuestTemplateRecovery), nameof(GetProjectedProfile));
        return instructions;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public static PmcData? GetProjectedProfile(ProfileHelper helper, MongoId id)
    {
        var original = helper.GetPmcProfile(id);
        return active?.ProjectProfile(helper, id, original) ?? original;
    }

    private PmcData? ProjectProfile(ProfileHelper helper, MongoId id, PmcData? original)
    {
        if (original == null || !saves.ProfileExists(id)) return original;
        var profile = saves.GetProfile(id);
        if (!SavedQuestTemplates.InScope(profile) || !ReferenceEquals(profile.CharacterData!.PmcData, original)) return original;
        try
        {
            string file = CampaignPath(id);
            var view = SavedQuestProjection.Project(profile, SavedQuestTemplates.ReadCommittedFile(file), json,
                helper.GetLevelFromExperience, view =>
                {
                    foreach (var trader in view.TradersInfo!.Keys.ToArray())
                        if (traderDefinitions.TryGetValue(trader, out var definition) && definition.Base?.LoyaltyLevels?.Count > 0)
                            traders.LevelUp(trader, view);
                });
            if (!ReferenceEquals(view, original)) logger.Info("Evaluating native quest availability from detached committed QA progression; cached profile unchanged.");
            return view;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            lock (warned)
                if (warned.Add(id.ToString())) logger.Warning("QA quest availability projection refused; native cached profile retained: " + error.Message);
            return original;
        }
    }

    private static string CampaignPath(MongoId id)
    {
        string identity = id.ToString();
        if (identity.Length != 24 || identity.Any(character => !Uri.IsHexDigit(character))) throw new InvalidDataException("Invalid campaign identity.");
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "BepInEx", "config", "TarkovSurvival", "player-checkpoints", identity + ".json"));
    }

}
