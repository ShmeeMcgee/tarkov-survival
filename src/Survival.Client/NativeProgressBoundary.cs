using System;
using System.Collections.Generic;
using BepInEx.Logging;
using EFT;
using HarmonyLib;

namespace TarkovSurvival.Client
{
    internal static class NativeProgressBoundary
    {
        private static readonly Dictionary<string, Finalization> Pending = new Dictionary<string, Finalization>(StringComparer.Ordinal);
        private static ManualLogSource log;

        internal static void Attach(Harmony harmony, ManualLogSource logger)
        {
            log = logger;
            var method = AccessTools.DeclaredMethod(typeof(BaseStatisticsManager), "EndStatisticsSession",
                new[] { typeof(ExitStatus), typeof(float) });
            if (method == null) throw new MissingMethodException(typeof(BaseStatisticsManager).FullName, "EndStatisticsSession");
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(NativeProgressBoundary), nameof(BeforeStatistics)),
                postfix: new HarmonyMethod(typeof(NativeProgressBoundary), nameof(AfterStatistics)));
        }

        private static void BeforeStatistics(BaseStatisticsManager __instance, out Finalization __state)
        {
            __state = null;
            var player = __instance.Player;
            var profile = __instance.Profile;
            if (player == null || !player.IsYourPlayer || profile == null || player.ProfileId != profile.Id ||
                !SurvivalProfile.Matches(profile.Id)) return;
            __state = new Finalization { Receipt = Guid.NewGuid().ToString("N"), ExperienceBefore = profile.Info.Experience };
        }

        private static void AfterStatistics(BaseStatisticsManager __instance, Finalization __state)
        {
            if (__state == null) return;
            var profile = __instance.Profile;
            try
            {
                if (Pending.ContainsKey(profile.Id))
                    throw new InvalidOperationException("Previous finalized statistics must be saved before another session ends.");
                __state.ExperienceAfter = profile.Info.Experience;
                Pending.Add(profile.Id, __state);
                Flush(profile.Id);
            }
            catch (Exception error)
            {
                log.LogWarning("Finalized character progress is pending; it must be saved before another world loads: " + error.Message);
            }
        }

        internal static void Flush(string profileId)
        {
            if (!Pending.TryGetValue(profileId, out var finalized)) return;
            var store = NativeCheckpointProbe.OpenStore(profileId);
            var saved = store.Load();
            if (saved?.QuestProgressJson == null)
                throw new InvalidOperationException("No committed survival journal exists for finalized statistics.");
            if (!string.Equals(saved.StatisticsReceipt, finalized.Receipt, StringComparison.Ordinal))
            {
                string merged = NativeQuestProgress.MergeFinalizedExperience(saved.QuestProgressJson,
                    finalized.ExperienceBefore, finalized.ExperienceAfter);
                store.Commit(saved.Revision, campaign => campaign.UpdateQuestProgress(merged, finalized.Receipt));
            }
            Pending.Remove(profileId);
            log.LogInfo("Finalized survival XP saved with a receipt, preserving committed trader progress, inventory and pending arrival.");
        }

        internal static bool HasPending(string profileId) => Pending.ContainsKey(profileId);

        private sealed class Finalization
        {
            public string Receipt;
            public int ExperienceBefore;
            public int ExperienceAfter;
        }
    }
}
