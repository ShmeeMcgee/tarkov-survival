using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Traders;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Servers;

namespace TarkovSurvival.Server;

// Change only the level operand of the pinned native calculation. Reputation,
// expenditure, actual PMC level and shared trader definitions retain native values.
[Injectable(TypePriority = OnLoadOrder.PostLoad + 3)]
public sealed class SurvivalTraderLoyalty(SaveServer saves, ISptLogger<SurvivalTraderLoyalty> logger) : IOnLoad
{
    private static SurvivalTraderLoyalty? active;

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var method = AccessTools.DeclaredMethod(typeof(TraderHelper), nameof(TraderHelper.LevelUp),
            [typeof(SPTarkov.Server.Core.Models.Common.MongoId), typeof(PmcData)]);
        if (method?.ReturnType != typeof(void)) throw new MissingMethodException("Pinned trader loyalty contract changed.");
        var harmony = new Harmony("com.shmees.tarkovsurvival.trader-loyalty");
        try { active = this; harmony.Patch(method, transpiler: new HarmonyMethod(typeof(SurvivalTraderLoyalty), nameof(RewriteLevelRequirement))); }
        catch { harmony.UnpatchSelf(); active = null; throw; }
        logger.Success("Survival trader loyalty requires reputation and expenditure; PMC level requirements remain native for other editions and quests.");
        return Task.CompletedTask;
    }

    public static bool IsSurvival(SptProfile? account, PmcData? pmc) =>
        pmc?.Id != null && account != null && SurvivalEdition.Matches(account.ProfileInfo?.Edition) &&
        account.CharacterData?.PmcData?.Id == pmc.Id;

    public static int? RequiredLevel(TraderLoyaltyLevel requirement, PmcData pmc)
    {
        if (active?.Matches(pmc) == true) return 0;
        return requirement.MinLevel;
    }

    private bool Matches(PmcData pmc) => pmc.Id is { } id && saves.ProfileExists(id) && IsSurvival(saves.GetProfile(id), pmc);

    public static IEnumerable<CodeInstruction> RewriteLevelRequirement(IEnumerable<CodeInstruction> source)
    {
        var input = source.Select(value => new CodeInstruction(value)).ToList();
        var getter = AccessTools.PropertyGetter(typeof(TraderLoyaltyLevel), nameof(TraderLoyaltyLevel.MinLevel));
        var matches = input.Select((value, index) => (value, index)).Where(entry =>
            entry.value.operand is MethodInfo method && method == getter &&
            (entry.value.opcode == OpCodes.Call || entry.value.opcode == OpCodes.Callvirt)).ToArray();
        if (getter?.ReturnType != typeof(int?) || matches.Length != 1)
            throw new InvalidOperationException("Pinned trader level operand changed.");
        var match = matches[0];
        match.value.opcode = OpCodes.Ldarg_2;
        match.value.operand = null;
        input.Insert(match.index + 1, new CodeInstruction(OpCodes.Call,
            AccessTools.DeclaredMethod(typeof(SurvivalTraderLoyalty), nameof(RequiredLevel))));
        return input;
    }
}
