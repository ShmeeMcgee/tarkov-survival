using System.Text.Json;
using HarmonyLib;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Match;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Services.InRaid;
using SPTarkov.Server.Core.Utils;
using Path = System.IO.Path;

namespace TarkovSurvival.Server;

[Injectable(TypePriority = OnLoadOrder.PostLoad + 3)]
public sealed class SurvivalLivingExit(JsonUtil json, ISptLogger<SurvivalLivingExit> logger) : IOnLoad
{
    private static SurvivalLivingExit? active;
    private readonly JsonUtil jsonUtil = json;
    private readonly ISptLogger<SurvivalLivingExit> log = logger;
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var method = AccessTools.DeclaredMethod(typeof(LocationLifecycleService), "HandlePostRaidPmc",
            [typeof(MongoId), typeof(SptProfile), typeof(PmcData), typeof(bool), typeof(bool), typeof(bool), typeof(EndLocalRaidRequestData), typeof(string)]);
        if (method?.ReturnType != typeof(void)) throw new MissingMethodException("Pinned living-exit contract changed.");
        var harmony = new Harmony("com.shmees.tarkovsurvival.living-exit");
        try { active = this; harmony.Patch(method, prefix: new HarmonyMethod(typeof(SurvivalLivingExit), nameof(BeforePmcExit))); }
        catch { harmony.UnpatchSelf(); active = null; throw; }
        return Task.CompletedTask;
    }

    private static void BeforePmcExit(MongoId __0, SptProfile __1, ref bool __3, EndLocalRaidRequestData __6, string __7)
    {
        if (active == null || !SurvivalEdition.Matches(__1.ProfileInfo?.Edition) || __6.Results?.Result != ExitStatus.LEFT) return;
        try
        {
            string id = __0.ToString();
            if (id.Length != 24 || id.Any(character => !Uri.IsHexDigit(character))) return;
            string path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "BepInEx", "config", "TarkovSurvival", "player-checkpoints", id + ".json"));
            if (!TryReadHealth(__1, __6, __7, SavedQuestTemplates.ReadCommittedFile(path), active.jsonUtil, out var health)) return;
            __6.Results!.Profile!.Health = health;
            __3 = false;
            active.log.Info("Preserved committed living Survival health for intentional leave; native exit status unchanged.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        { active.log.Warning("Living Survival exit snapshot refused: " + error.Message); }
    }

    public static bool TryReadHealth(SptProfile account, EndLocalRaidRequestData request, string map, byte[]? envelope,
        JsonUtil json, out BotBaseHealth? health)
    {
        health = null;
        if (!SurvivalEdition.Matches(account.ProfileInfo?.Edition) || request.Results?.Result != ExitStatus.LEFT ||
            request.Results.Profile?.Id == null || request.Results.Profile.Id != account.CharacterData?.PmcData?.Id || envelope == null) return false;
        var state = SavedQuestTemplates.ReadCampaign(envelope);
        if (state.TryGetProperty("PendingArrival", out var pending) && pending.ValueKind != JsonValueKind.Null) return false;
        if (!string.Equals(state.GetProperty("Position").GetProperty("Map").GetString(), map, StringComparison.OrdinalIgnoreCase)) return false;
        string? encoded = state.GetProperty("HealthJson").GetString();
        if (string.IsNullOrWhiteSpace(encoded)) return false;
        var restored = json.Deserialize<BotBaseHealth>(encoded) ?? throw new InvalidDataException("Missing living health.");
        foreach (string part in new[] { "Head", "Chest", "Stomach", "LeftArm", "RightArm", "LeftLeg", "RightLeg" })
        {
            if (restored.BodyParts?.TryGetValue(part, out var body) != true || body!.Health == null ||
                !Valid(body.Health) || ((part == "Head" || part == "Chest") && body.Health.Current <= 0)) return false;
        }
        if (!Valid(restored.Energy) || !Valid(restored.Hydration) || !Valid(restored.Temperature) || !Valid(restored.Poison)) return false;
        restored.UpdateTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        health = restored;
        return true;
    }

    private static bool Valid(CurrentMinMax? value) => value?.Current is { } current && value.Maximum is { } max &&
        double.IsFinite(current) && double.IsFinite(max) && max > 0 && current >= 0 && current <= max;
}
