using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Configuration;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using EFT.Quests;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Applies Survival-only objective progress (travel, construction, owned base network) to the native
    // CounterCreator shells exported by the quest campaign. Uses the same native path as backend-driven
    // counters: Profile.GetTaskConditionCounter -> Value -> CheckForStatusChange -> CallConditionChanged.
    // The existing journal observer then requests the durable checkpoint. QA-only until verified in game.
    internal sealed class NativeQuestObjectiveBridge
    {
        private readonly ConfigEntry<bool> enabled;
        private readonly ConfigEntry<float> interval;
        private readonly ManualLogSource log;
        private IReadOnlyList<BridgeObjective> objectives;
        private Dictionary<string, List<BridgeObjective>> byQuest;
        private bool loadFailed;
        private float next;

        internal NativeQuestObjectiveBridge(ConfigFile config, ManualLogSource log)
        {
            this.log = log;
            enabled = config.Bind("Quests", "EnableObjectiveBridge", true,
                "Count Survival quest goals for travelling, building and owning a base.");
            interval = config.Bind("Quests", "ObjectiveBridgeCheckSeconds", 2f, "How often those quest goals are checked, in seconds.");
        }

        internal void Update()
        {
            if (!enabled.Value || loadFailed || Time.realtimeSinceStartup < next) return;
            next = Time.realtimeSinceStartup + Mathf.Max(.5f, interval.Value);
            var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            var player = world?.MainPlayer;
            var profile = player?.Profile;
            if (player == null || !player.IsYourPlayer || player.HealthController?.IsAlive != true || profile == null ||
                !SurvivalProfile.Matches(player.ProfileId) ||
                !SurvivalProfile.QuestCampaignApplies(profile) ||
                player.QuestController?.Quests == null || !EnsureLoaded()) return;
            var store = new BaseMarkerStore(Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "base-markers"), player.ProfileId);
            var counts = new Dictionary<string, IReadOnlyDictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
            Func<string, IReadOnlyDictionary<string, int>> countsFor = map =>
            {
                if (!counts.TryGetValue(map, out var value)) counts[map] = value = QuestObjectiveBridge.PieceCounts(store, map);
                return value;
            };
            try
            {
                foreach (var quest in player.QuestController.Quests.ToArray())
                {
                    if (quest == null || quest.QuestStatus != EQuestStatus.Started ||
                        !byQuest.TryGetValue(quest.Id.ToString().ToLowerInvariant(), out var list)) continue;
                    var conditions = quest.ProgressCheckers.Keys.ToArray();
                    foreach (var objective in list)
                    {
                        var condition = conditions.FirstOrDefault(c => string.Equals(c.id.ToString(), objective.ConditionId, StringComparison.OrdinalIgnoreCase));
                        if (condition == null) continue;
                        var counter = profile.GetTaskConditionCounter(quest, condition.id);
                        int desired = QuestObjectiveBridge.Desired(objective, countsFor, world.LocationId, counter.Value);
                        desired = Math.Max(0, Math.Min(QuestObjectiveBridge.Target(objective), desired));
                        if (counter.Value == desired) continue;
                        counter.Value = desired;
                        ((IConditional)quest).CheckForStatusChange(true, false);
                        quest.ProgressCheckers[condition].CallConditionChanged();
                        log.LogInfo($"Survival objective {objective.Type} {objective.ConditionId} progress {desired}/{QuestObjectiveBridge.Target(objective)}.");
                    }
                }
            }
            catch (Exception error) when (error is IOException || error is InvalidDataException || error is UnauthorizedAccessException)
            { log.LogWarning("Survival objective bridge skipped this check: " + error.Message); }
        }

        private bool EnsureLoaded()
        {
            if (byQuest != null) return true;
            string path = Path.Combine(BepInEx.Paths.GameRootPath, "SPT_Runtime", "user", "mods", "TarkovSurvival", "quests-native", "survival-bridges.json");
            if (!File.Exists(path)) { loadFailed = true; log.LogInfo("Survival quest campaign bridge file not installed; objective bridge idle."); return false; }
            try
            {
                objectives = QuestObjectiveBridge.Load(path);
                byQuest = objectives.GroupBy(o => o.QuestId).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
                log.LogInfo($"Survival objective bridge loaded {objectives.Count} objectives (QA profiles only).");
                return true;
            }
            catch (Exception error) when (error is IOException || error is InvalidDataException || error is System.Runtime.Serialization.SerializationException)
            { loadFailed = true; log.LogError("Survival objective bridge refused its definition file: " + error.Message); return false; }
        }
    }
}
