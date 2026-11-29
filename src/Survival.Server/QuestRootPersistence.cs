using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Utils;

namespace TarkovSurvival.Server;

// Metadata only: never creates, removes, reparents or edits an item.
public static class QuestRootReferences
{
    public const string RaidTemplate = "5963866286f7747bf429b572";

    public static bool Repair(SptProfile? profile, IReadOnlyDictionary<MongoId, TemplateItem> templates)
    {
        if (!SavedQuestTemplates.InScope(profile) || profile?.CharacterData?.PmcData == null)
            return false;
        var inventory = profile.CharacterData.PmcData.Inventory;
        var items = inventory?.Items;
        if (inventory == null || items == null || items.Count == 0 || items.Count > 65536) return false;
        if (items.Any(item => item == null)) throw new InvalidDataException("The profile contains a missing item record.");
        if (inventory.QuestRaidItems.HasValue && items.Any(item => item.Id == inventory.QuestRaidItems.Value)) return false;
        if (!templates.TryGetValue(new MongoId(RaidTemplate), out var rootTemplate) || rootTemplate == null ||
            rootTemplate.Parent.ToString() != "566abbb64bdc2d144c8b457d" || rootTemplate.Properties?.Grids?.Count() != 1)
            throw new InvalidDataException("The installed intrinsic quest-root template changed.");
        var roots = items.Where(item => item.Template.ToString() == RaidTemplate && item.ParentId == null &&
            string.IsNullOrEmpty(item.SlotId)).ToArray();
        if (roots.Length != 1) throw new InvalidDataException("Missing quest reference has no unique intrinsic root.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            string id = item.Id.ToString();
            if (id.Length != 24 || !id.All(Uri.IsHexDigit) || !ids.Add(id))
                throw new InvalidDataException("Quest reference repair requires unambiguous native item identities.");
        }
        var children = items.Where(item => item.ParentId != null).ToLookup(item => item.ParentId!);
        var queue = new Queue<Item>(); queue.Enqueue(roots[0]);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (queue.Count > 0)
        {
            var item = queue.Dequeue();
            if (!seen.Add(item.Id.ToString()) || seen.Count > 8192)
                throw new InvalidDataException("The quest tree is cyclic or oversized.");
            if (!ReferenceEquals(item, roots[0]) &&
                (!templates.TryGetValue(item.Template, out var template) || template?.Properties?.QuestItem != true))
                throw new InvalidDataException("Quest reference repair cannot adopt ordinary or unknown items.");
            foreach (var child in children[item.Id.ToString()]) queue.Enqueue(child);
        }
        inventory.QuestRaidItems = roots[0].Id;
        return true;
    }
}

[Injectable(TypePriority = OnLoadOrder.PostLoad + 3)]
public sealed class QuestRootPersistence(TemplateTable templates, SaveServer saves,
    ISptLogger<QuestRootPersistence> logger) : IOnLoad
{
    private static QuestRootPersistence? active;
    private readonly HashSet<string> warned = new(StringComparer.Ordinal);

    public async Task OnLoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var save = AccessTools.DeclaredMethod(typeof(SaveServer), nameof(SaveServer.SaveProfileAsync),
            [typeof(MongoId), typeof(CancellationToken)]);
        var machine = save?.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType;
        var move = machine == null ? null : AccessTools.DeclaredMethod(machine, "MoveNext");
        var load = AccessTools.DeclaredMethod(typeof(SaveServer), nameof(SaveServer.LoadProfileAsync),
            [typeof(MongoId), typeof(CancellationToken)]);
        if (move == null || load == null) throw new MissingMethodException("Pinned SPT 4.1.6 profile persistence contract changed.");
        var harmony = new Harmony("com.shmees.tarkovsurvival.quest-roots");
        try
        {
            active = this;
            harmony.Patch(move, transpiler: new HarmonyMethod(typeof(QuestRootPersistence), nameof(RewriteSave)));
            harmony.Patch(load, postfix: new HarmonyMethod(typeof(QuestRootPersistence), nameof(AfterLoad)));
        }
        catch { harmony.UnpatchSelf(); active = null; throw; }
        // SPT can load profiles before mod OnLoad runs. Cover that initial cache
        // as well as later LoadProfileAsync calls, before the webserver starts.
        foreach (var entry in saves.GetProfiles().ToArray())
        {
            if (!Repair(entry.Value)) continue;
            try { await saves.SaveProfileAsync(entry.Key, cancellationToken).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { logger.Warning("QA quest-root cache recovered; native disk save remains pending: " + error.Message); }
        }
        logger.Success("Tarkov Survival QA quest-root metadata recovery attached to profile load and locked save serialization.");
    }

    public static IEnumerable<CodeInstruction> RewriteSave(IEnumerable<CodeInstruction> source)
    {
        var instructions = source.Select(instruction => new CodeInstruction(instruction)).ToList();
        var matches = instructions.Where(instruction => instruction.operand is MethodInfo method &&
            method.DeclaringType == typeof(JsonUtil) && method.Name == nameof(JsonUtil.Serialize) &&
            method.IsGenericMethod && method.GetGenericArguments().SequenceEqual(new[] { typeof(SptProfile) }) &&
            method.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(new[] { typeof(SptProfile), typeof(bool) }) &&
            method.ReturnType == typeof(string) && instruction.opcode == OpCodes.Callvirt).ToArray();
        if (matches.Length != 1) throw new InvalidOperationException("Expected exactly one native locked profile serializer call.");
        var waits = instructions.Select((instruction, index) => (instruction, index)).Where(pair =>
            pair.instruction.operand is MethodInfo method && method.DeclaringType == typeof(SemaphoreSlim) && method.Name == "WaitAsync").ToArray();
        var releases = instructions.Select((instruction, index) => (instruction, index)).Where(pair =>
            pair.instruction.operand is MethodInfo method && method.DeclaringType == typeof(SemaphoreSlim) && method.Name == "Release").ToArray();
        int serializeAt = instructions.IndexOf(matches[0]);
        if (waits.Length != 1 || releases.Length != 1 || waits[0].index >= serializeAt || releases[0].index <= serializeAt)
            throw new InvalidOperationException("The native profile save-lock contract changed.");
        matches[0].opcode = OpCodes.Call;
        matches[0].operand = AccessTools.DeclaredMethod(typeof(QuestRootPersistence), nameof(SerializeForSave));
        return instructions;
    }

    public static string? SerializeForSave(JsonUtil json, SptProfile profile, bool option)
    {
        active?.Repair(profile);
        return json.Serialize(profile, option);
    }

    private static void AfterLoad(SaveServer __instance, MongoId __0, ref Task __result) =>
        __result = FinishLoad(__result, __instance, __0);

    private static async Task FinishLoad(Task original, SaveServer server, MongoId id)
    {
        await original.ConfigureAwait(false);
        var current = active;
        if (current != null && server.ProfileExists(id)) current.Repair(server.GetProfile(id));
    }

    private bool Repair(SptProfile profile)
    {
        try
        {
            if (!QuestRootReferences.Repair(profile, templates.Items)) return false;
            logger.Info("Repaired an existing QA raid quest-root reference without modifying its item graph.");
            return true;
        }
        catch (InvalidDataException error)
        {
            lock (warned)
                if (warned.Add(profile.ProfileInfo?.Username ?? "unknown"))
                    logger.Warning("QA quest-root metadata repair refused: " + error.Message);
            return false;
        }
    }
}
