using System;
using System.Linq;
using System.Threading;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using HarmonyLib;

namespace TarkovSurvival.Client
{
    // QA only. Preserve the native pickup/animation/counter callbacks, then
    // request a whole-state checkpoint in that same successful completion.
    internal static class NativeQuestPickupCheckpoint
    {
        private static NativeCheckpointProbe checkpoint;

        internal static void Attach(Harmony harmony, NativeCheckpointProbe saves, ManualLogSource log)
        {
            var method = AccessTools.DeclaredMethod(typeof(ItemController), nameof(ItemController.RunNetworkTransaction),
                new[] { typeof(IOperationResult), typeof(Callback) });
            if (method == null) throw new MissingMethodException("The native quest pickup transaction contract changed.");
            checkpoint = saves;
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(NativeQuestPickupCheckpoint), nameof(BeforeTransaction)));
            log.LogInfo("QA world quest pickups request an immediate checkpoint after native completion.");
        }

        internal static void BeforeTransaction(ItemController __instance, IOperationResult __0, ref Callback __1)
        {
            if (!(__instance is InventoryController inventory) || !(inventory.Profile is Profile profile) ||
                !SurvivalProfile.QuestCampaignApplies(profile) ||
                SynchronizationContext.Current?.GetType().FullName != "UnityEngine.UnitySynchronizationContext" ||
                !(__0 is MoveResult move) || move.Item?.QuestItem != true || checkpoint == null)
                return;
            if (!NativeQuestInventoryPrototype.AppliesTo(profile) || !Singleton<GameWorld>.Instantiated) return;
            var world = Singleton<GameWorld>.Instance;
            var player = world.MainPlayer;
            if (player == null || !ReferenceEquals(player.InventoryController, inventory) || player.HealthController?.IsAlive != true)
                return;
            var destination = inventory.Inventory.QuestRaidItems?.Owner;
            var source = move.From?.GetOwnerOrNull() as ItemController;
            if (destination == null || !ReferenceEquals(move.To?.GetOwnerOrNull(), destination) ||
                source == null || !ReferenceEquals(source.RootItem, move.Item) ||
                !world.LootList.OfType<LootItem>().Any(loot => ReferenceEquals(loot.Item, move.Item))) return;
            var original = __1;
            bool notified = false;
            __1 = result =>
            {
                try { original?.Invoke(result); }
                finally
                {
                    if (!notified && result?.Succeed == true &&
                        SynchronizationContext.Current?.GetType().FullName == "UnityEngine.UnitySynchronizationContext")
                    {
                        notified = true;
                        checkpoint.RequestQuestInventorySave(world, player);
                    }
                }
            };
        }
    }
}
