using System.Text.Json;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Utils;

namespace TarkovSurvival.Server;

// Used only as the local input of SPT's native availability function. The
// cached profile is never replaced and the derived object is never saved.
public static class SavedQuestProjection
{
    public static PmcData? Project(SptProfile? profile, byte[]? envelope, JsonUtil json,
        Func<int, int> calculateLevel, Action<PmcData> calculateLoyalty)
    {
        var original = profile?.CharacterData?.PmcData;
        if (!SavedQuestTemplates.InScope(profile) || envelope == null) return original;
        var saved = SavedQuestTemplates.ReadMetadata(envelope);
        if (saved.Journal == null) return original;
        try
        {
            using var document = JsonDocument.Parse(saved.Journal);
            var data = document.RootElement;
            var quests = json.Deserialize<List<QuestStatus>>(data.GetProperty("Quests").GetRawText()) ?? throw new InvalidDataException("Missing native quest statuses.");
            if (quests.Count != saved.States.Count || quests.Any(quest => !saved.States.TryGetValue(quest.QId, out var status) || quest.Status != status ||
                !double.IsFinite(quest.StartTime) || quest.StartTime < 0 ||
                (quest.AvailableAfter.HasValue && (!double.IsFinite(quest.AvailableAfter.Value) || quest.AvailableAfter < 0)) ||
                quest.StatusTimers?.Values.Any(time => !double.IsFinite(time) || time < 0) == true))
                throw new InvalidDataException("Native quest status conversion or timestamps are invalid.");
            var view = json.Deserialize<PmcData>(json.Serialize(original, false)!) ?? throw new InvalidDataException("Could not detach the native quest evaluation profile.");
            view.Quests = quests;
            bool recalculate = false;
            if (data.TryGetProperty("Experience", out var experience) && experience.ValueKind != JsonValueKind.Null)
            {
                int xp = experience.GetInt32();
                if (xp < 0 || view.Info == null) throw new InvalidDataException("Invalid native experience view.");
                int level = calculateLevel(xp);
                if (level < 1) throw new InvalidDataException("Invalid native level calculation.");
                view.Info.Experience = xp; view.Info.Level = level; recalculate = true;
            }
            if (data.TryGetProperty("Traders", out var traderProgress) && traderProgress.ValueKind != JsonValueKind.Null)
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var row in traderProgress.EnumerateObject())
                {
                    if (seen.Count >= 512 || row.Name.Length != 24 || row.Name.Any(character => !Uri.IsHexDigit(character)) || !seen.Add(row.Name) ||
                        view.TradersInfo == null || !view.TradersInfo.TryGetValue(new MongoId(row.Name), out var trader) || trader == null)
                        throw new InvalidDataException("Saved trader is missing or duplicated in the native quest view.");
                    var fields = row.Value.EnumerateObject().Select(field => field.Name).ToArray();
                    if (fields.Distinct(StringComparer.Ordinal).Count() != fields.Length) throw new InvalidDataException("Duplicate trader progress property.");
                    double standing = row.Value.GetProperty("Standing").GetDouble();
                    long sales = row.Value.GetProperty("SalesSum").GetInt64();
                    if (!double.IsFinite(standing) || sales < 0) throw new InvalidDataException("Invalid saved trader progress.");
                    trader.Standing = standing; trader.SalesSum = sales;
                    trader.Unlocked = row.Value.GetProperty("Unlocked").GetBoolean();
                    trader.Disabled = row.Value.GetProperty("Disabled").GetBoolean();
                }
                recalculate = true;
            }
            if (recalculate) calculateLoyalty(view);
            return view;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        { throw new InvalidDataException("The saved quest availability view is malformed.", error); }
    }
}
