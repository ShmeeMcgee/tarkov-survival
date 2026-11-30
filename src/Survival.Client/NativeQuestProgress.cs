using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EFT;
using EFT.Quests;
using Newtonsoft.Json;

namespace TarkovSurvival.Client
{
    // Templates, condition bindings and delegates belong to the current game session.
    // Persist native journal data, counters and scalar character progression.
    internal static class NativeQuestProgress
    {
        public static string Capture(Profile profile)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            var state = new Snapshot
            {
                Schema = 1,
                Quests = (profile.QuestsData ?? new List<QuestDataClass>()).OrderBy(quest => quest.Id, StringComparer.Ordinal).ToList(),
                Counters = (profile.TaskConditionCounters ?? new Dictionary<MongoID, TaskConditionCounter>())
                    .Select(entry => new TaskConditionCounterDescriptor(entry.Value))
                    .OrderBy(counter => counter.Id.ToString(), StringComparer.Ordinal).ToList(),
                Experience = profile.Info?.Experience,
                Traders = profile.TradersInfo?.OrderBy(entry => entry.Key.ToString(), StringComparer.Ordinal)
                    .ToDictionary(entry => entry.Key.ToString(), entry => new TraderProgress
                    {
                        Standing = entry.Value.Standing, SalesSum = entry.Value.SalesSum,
                        Unlocked = entry.Value.Unlocked, Disabled = entry.Value.Disabled
                    }, StringComparer.Ordinal)
            };
            Validate(state);
            string json = JsonConvert.SerializeObject(state, EftJsonConverters.SerializerSettings);
            if (json.Length > Campaign.MaximumQuestProgressLength) throw new InvalidDataException("Native quest progress exceeds the checkpoint limit.");
            return json;
        }

        // Which quests exist and their statuses, plus which counters exist - without the counter values that tick
        // continuously in raid (time survived, distance, kills) and would otherwise force a save every few seconds.
        public static string CaptureStructure(Profile profile)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            var quests = (profile.QuestsData ?? new List<QuestDataClass>()).OrderBy(quest => quest.Id, StringComparer.Ordinal)
                .Select(quest => quest.Id + ":" + quest.Status);
            var counters = (profile.TaskConditionCounters ?? new Dictionary<MongoID, TaskConditionCounter>()).Keys
                .Select(id => id.ToString()).OrderBy(id => id, StringComparer.Ordinal);
            return string.Join("|", quests) + "#" + string.Join("|", counters) + "#" + profile.Info?.Experience;
        }

        public static bool Restore(Profile profile, string json)
        {
            if (json == null) return false;
            if (profile == null || string.IsNullOrWhiteSpace(json) || json.Length > Campaign.MaximumQuestProgressLength)
                throw new InvalidDataException("Invalid native quest progress checkpoint.");
            var state = JsonConvert.DeserializeObject<Snapshot>(json, EftJsonConverters.SerializerSettings);
            Validate(state);
            if (state.Experience.HasValue && profile.Info == null)
                throw new InvalidDataException("The profile has no native experience record.");
            if (state.Traders != null && (profile.TradersInfo == null ||
                state.Traders.Keys.Any(id => !profile.TradersInfo.ContainsKey(id) || profile.TradersInfo[id] == null)))
                throw new InvalidDataException("A saved trader is missing from the installed profile. Restore its dependency before continuing.");
            // Preserve any already resolved templates. QuestBook.Load also binds templates
            // and counter conditions from the installed ConditionalTemplatesStorage.
            var templates = (profile.QuestsData ?? new List<QuestDataClass>())
                .Where(quest => quest.Template != null).GroupBy(quest => quest.Id)
                .ToDictionary(group => group.Key, group => group.First().Template, StringComparer.Ordinal);
            foreach (var quest in state.Quests)
                if (templates.TryGetValue(quest.Id, out var template)) quest.Template = template;
            var counters = state.Counters.ToDictionary(counter => counter.Id, counter => new TaskConditionCounter(counter));
            if (profile.TaskConditionCounters == null) throw new InvalidDataException("The native profile has no counter collection.");
            profile.QuestsData = state.Quests;
            profile.TaskConditionCounters.Clear();
            foreach (var counter in counters) profile.TaskConditionCounters.Add(counter.Key, counter.Value);
            // Apply through native setters so level, loyalty and their bindings are
            // recalculated. Do not persist settings, delegates or server restock data.
            if (state.Experience.HasValue) profile.Info.Experience = state.Experience.Value;
            if (state.Traders != null)
                foreach (var entry in state.Traders)
                {
                    var trader = profile.TradersInfo[entry.Key];
                    trader.SetStanding(entry.Value.Standing);
                    trader.SetSalesSum(entry.Value.SalesSum);
                    // Unlocks are monotonic: an older checkpoint must not re-lock a trader the server has
                    // since unlocked (e.g. Jaeger, available from the start for Survival characters).
                    trader.SetUnlocked(entry.Value.Unlocked || trader.Unlocked);
                    trader.SetDisabled(entry.Value.Disabled);
                }
            return true;
        }

        internal static string MergeFinalizedExperience(string committedJournal, int experienceBefore, int experienceAfter)
        {
            var committed = JsonConvert.DeserializeObject<Snapshot>(committedJournal, EftJsonConverters.SerializerSettings);
            Validate(committed);
            if (experienceBefore < 0 || experienceAfter < 0)
                throw new InvalidDataException("Finalized experience is invalid.");
            // Keep the journal paired with the committed inventory. Only the native
            // statistics delta crosses this boundary, never an uncommitted quest's
            // reward XP or standing. Legacy journals migrate from the pre-award total.
            committed.Experience = checked((committed.Experience ?? experienceBefore) +
                checked(experienceAfter - experienceBefore));
            Validate(committed);
            string json = JsonConvert.SerializeObject(committed, EftJsonConverters.SerializerSettings);
            if (json.Length > Campaign.MaximumQuestProgressLength) throw new InvalidDataException("Finalized progress exceeds the checkpoint limit.");
            return json;
        }

        private static void Validate(Snapshot state)
        {
            if (state == null || state.Schema != 1 || state.Quests == null || state.Counters == null ||
                state.Quests.Count > 4096 || state.Counters.Count > 16384 ||
                state.Quests.Any(quest => quest == null || string.IsNullOrWhiteSpace(quest.Id) || quest.Id.Length > 256 ||
                    !Enum.IsDefined(typeof(EQuestStatus), quest.Status)) ||
                state.Quests.Select(quest => quest.Id).Distinct(StringComparer.Ordinal).Count() != state.Quests.Count ||
                state.Counters.Any(counter => counter == null || counter.Value < 0) ||
                state.Counters.Select(counter => counter.Id).Distinct().Count() != state.Counters.Count ||
                state.Experience < 0 ||
                (state.Traders != null && (state.Traders.Count > 512 || state.Traders.Any(entry =>
                    entry.Key.Length != 24 || !entry.Key.All(Uri.IsHexDigit) || entry.Value == null ||
                    double.IsNaN(entry.Value.Standing) || double.IsInfinity(entry.Value.Standing) || entry.Value.SalesSum < 0))))
                throw new InvalidDataException("The saved native quest journal or counters are invalid.");
        }

        [JsonObject(MemberSerialization.OptIn)]
        private sealed class Snapshot
        {
            [JsonProperty(Required = Required.Always)] public int Schema;
            [JsonProperty(Required = Required.Always)] public List<QuestDataClass> Quests;
            [JsonProperty(Required = Required.Always)] public List<TaskConditionCounterDescriptor> Counters;
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public int? Experience;
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public Dictionary<string, TraderProgress> Traders;
        }

        [JsonObject(MemberSerialization.OptIn)]
        private sealed class TraderProgress
        {
            [JsonProperty(Required = Required.Always)] public double Standing;
            [JsonProperty(Required = Required.Always)] public long SalesSum;
            [JsonProperty(Required = Required.Always)] public bool Unlocked;
            [JsonProperty(Required = Required.Always)] public bool Disabled;
        }
    }
}
