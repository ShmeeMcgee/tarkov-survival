using System.Text.Json;
using HarmonyLib;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Quest;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Utils;
using Path = System.IO.Path;

namespace TarkovSurvival.Server;

public sealed record QuestCampaignSettings(bool Enabled = true, bool QaOnly = true);

// Pure campaign rules: loading/validation of exported templates and per-profile scoping of native responses.
public static class SurvivalQuestScope
{
    public sealed record Campaign(Dictionary<MongoId, Quest> Quests, Dictionary<string, string> Locales);

    public static Campaign Load(string folder, JsonUtil json, IReadOnlyDictionary<MongoId, Quest> installed,
        IReadOnlyCollection<MongoId> traders, IReadOnlyCollection<MongoId> items)
    {
        var quests = json.Deserialize<Dictionary<MongoId, Quest>>(File.ReadAllText(Path.Combine(folder, "survival-quests.json")))
            ?? throw new InvalidDataException("Survival quest export is empty.");
        var locales = json.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(folder, "survival-locales-en.json")))
            ?? throw new InvalidDataException("Survival quest locales are empty.");
        if (quests.Count == 0 || quests.Count > 1024) throw new InvalidDataException("Unexpected survival quest count.");
        foreach (var (id, quest) in quests)
        {
            if (quest.Id != id) throw new InvalidDataException($"Quest key/id mismatch: {id}.");
            if (installed.ContainsKey(id)) throw new InvalidDataException($"Survival quest id collides with an installed quest: {id}.");
            if (!traders.Contains(quest.TraderId)) throw new InvalidDataException($"Unknown trader for {id}.");
            foreach (var condition in quest.Conditions?.AvailableForStart ?? [])
                if (condition.ConditionType == "Quest" && (condition.Target?.IsItem != true || !quests.ContainsKey(new MongoId(condition.Target.Item))))
                    throw new InvalidDataException($"Survival quest {id} depends on a quest outside the campaign.");
            foreach (var condition in quest.Conditions?.AvailableForFinish ?? [])
            {
                if (condition.ConditionType == "HandoverItem" &&
                    (condition.Target?.IsList != true || condition.Target.List!.Count != 1 || !items.Contains(new MongoId(condition.Target.List[0]))))
                    throw new InvalidDataException($"Survival quest {id} hands in an unknown item.");
                if (!locales.ContainsKey(condition.Id.ToString())) throw new InvalidDataException($"Missing condition text for {id}.");
            }
            foreach (var key in new[] { quest.Name, quest.Description, quest.SuccessMessageText, quest.StartedMessageText })
                if (key == null || !locales.ContainsKey(key)) throw new InvalidDataException($"Missing locale for {id}.");
            foreach (var reward in quest.Rewards?.GetValueOrDefault("Success") ?? [])
                foreach (var item in reward.Items ?? [])
                    if (!items.Contains(item.Template)) throw new InvalidDataException($"Survival quest {id} rewards an unknown item.");
        }
        return new Campaign(quests, locales);
    }

    // Survival profiles in scope: only campaign quests are offered; installed quests remain visible only
    // as completed history. Every other profile never sees campaign quests. Native requirement checks
    // have already run on the input, so availability/prerequisites stay native.
    public static List<Quest> Filter(List<Quest> native, bool inScope, IReadOnlySet<MongoId> campaign,
        IReadOnlyDictionary<MongoId, QuestStatusEnum> saved)
    {
        if (!inScope) return native.Where(quest => !campaign.Contains(quest.Id)).ToList();
        return native.Where(quest => campaign.Contains(quest.Id) ||
            (saved.TryGetValue(quest.Id, out var status) && status == QuestStatusEnum.Success)).ToList();
    }

    // User policy (2026-11-22): Jaeger is available from the start for Tarkov Survival characters (no unlock quest).
    // (Storyteller used to start unlocked as well; he was removed from the camps on Nov 25.)
    public static readonly MongoId Jaeger = new("5c0647fdd443bc2504c2d371");
    public static readonly MongoId Storyteller = new("6864e812f9fe664cb8b8e152");
    // Storyteller is no longer a camp trader (removed Nov 25); only Jaeger is unlocked at the start.
    public static readonly MongoId[] StartingUnlocks = [Jaeger];

    // Sets only the Unlocked flag; standing, sales and loyalty stay native. Returns true when the profile changed.
    public static bool UnlockStartingTraders(SptProfile? account)
    {
        var traders = account?.CharacterData?.PmcData?.TradersInfo;
        if (traders == null) return false;
        bool changed = false;
        foreach (var id in StartingUnlocks)
            if (traders.TryGetValue(id, out var trader) && trader != null && trader.Unlocked != true) { trader.Unlocked = true; changed = true; }
        return changed;
    }

    public static bool InScope(SptProfile? account, QuestCampaignSettings settings) =>
        settings.Enabled && SurvivalEdition.Matches(account?.ProfileInfo?.Edition) &&
        (!settings.QaOnly || SavedQuestTemplates.IsQa(account));
}

[Injectable(TypePriority = OnLoadOrder.PostLoad + 5)]
public sealed class SurvivalQuestCampaign(TemplateTable templates, LocaleTable locales, TradersTable traders,
    SaveServer saves, JsonUtil json, ISptLogger<SurvivalQuestCampaign> logger) : IOnLoad
{
    private static SurvivalQuestCampaign? active;
    private HashSet<MongoId> campaign = [];
    private QuestCampaignSettings settings = new(false, true);

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string folder = Path.Combine(Path.GetDirectoryName(typeof(SurvivalQuestCampaign).Assembly.Location)!, "quests-native");
        string settingsPath = Path.Combine(folder, "quest-campaign.json");
        if (!File.Exists(Path.Combine(folder, "survival-quests.json")))
        {
            logger.Info("Tarkov Survival quest campaign not installed; native quests unchanged.");
            return Task.CompletedTask;
        }
        settings = File.Exists(settingsPath) ? json.Deserialize<QuestCampaignSettings>(File.ReadAllText(settingsPath)) ?? new() : new();
        if (!settings.Enabled) { logger.Info("Tarkov Survival quest campaign disabled by quest-campaign.json."); return Task.CompletedTask; }
        SavedQuestTemplates.CampaignForAll = !settings.QaOnly;
        var loaded = SurvivalQuestScope.Load(folder, json, templates.Quests!, traders.Keys.ToArray(), templates.Items!.Keys.ToArray());
        var clientMethod = AccessTools.DeclaredMethod(typeof(QuestHelper), nameof(QuestHelper.GetClientQuests), [typeof(MongoId)]);
        var repeatableMethod = AccessTools.DeclaredMethod(typeof(RepeatableQuestController), nameof(RepeatableQuestController.GetClientRepeatableQuests), [typeof(MongoId)]);
        if (clientMethod?.ReturnType != typeof(List<Quest>) || repeatableMethod?.ReturnType != typeof(List<PmcDataRepeatableQuest>))
            throw new MissingMethodException("Pinned SPT 4.1.6 quest response contract changed.");
        foreach (var (id, quest) in loaded.Quests) templates.Quests![id] = quest;
        foreach (var language in locales.Global!.Keys.ToArray())
            locales.Global[language].AddTransformer(table =>
            {
                foreach (var (key, value) in loaded.Locales) table![key] = value;
                return table;
            });
        campaign = loaded.Quests.Keys.ToHashSet();
        var harmony = new Harmony("com.shmees.tarkovsurvival.quest-campaign");
        try
        {
            active = this;
            harmony.Patch(clientMethod, postfix: new HarmonyMethod(typeof(SurvivalQuestCampaign), nameof(AfterClientQuests)));
            harmony.Patch(repeatableMethod, postfix: new HarmonyMethod(typeof(SurvivalQuestCampaign), nameof(AfterRepeatables)));
        }
        catch { harmony.UnpatchSelf(); active = null; throw; }
        // Starting unlocks are applied only when an in-scope account actually requests its quests (it is being
        // played); no startup sweep, so profiles nobody plays are never rewritten.
        logger.Success($"Tarkov Survival quest campaign registered {campaign.Count} quests " +
            (settings.QaOnly ? "for the disposable QA profile only" : "for Tarkov Survival profiles") + "; other editions never see them.");
        return Task.CompletedTask;
    }

    private SptProfile? Account(MongoId id) => saves.ProfileExists(id) ? saves.GetProfile(id) : null;

    public static void AfterClientQuests(MongoId sessionId, ref List<Quest> __result)
    {
        var value = active;
        if (value == null || __result == null) return;
        var account = value.Account(sessionId);
        if (SurvivalQuestScope.InScope(account, value.settings)) SurvivalQuestScope.UnlockStartingTraders(account); // profiles created after startup
        var saved = account?.CharacterData?.PmcData?.Quests?
            .GroupBy(quest => quest.QId).ToDictionary(group => group.Key, group => group.Last().Status)
            ?? new Dictionary<MongoId, QuestStatusEnum>();
        __result = SurvivalQuestScope.Filter(__result, SurvivalQuestScope.InScope(account, value.settings), value.campaign, saved);
    }

    // No generated daily/weekly offerings for in-scope Survival profiles. Only the response is emptied;
    // the native profile structure and any already-generated history are left untouched.
    // Harmony binds by parameter name: the installed SPT 4.1.6 method spells it "sessionID" (GetClientQuests uses "sessionId").
    public static void AfterRepeatables(MongoId sessionID, ref List<PmcDataRepeatableQuest> __result)
    {
        var value = active;
        if (value == null || __result == null || !SurvivalQuestScope.InScope(value.Account(sessionID), value.settings)) return;
        __result = [];
    }
}
