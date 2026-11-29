using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EFT;
using EFT.InventoryLogic;

namespace TarkovSurvival.Client
{
    // Native quest rewards always create a new currency stack in a free carried cell (the reward path
    // casts every placement to a move, never a merge). Survival has no stash, so repeated rewards would
    // fill the player's carried space. After a reward lands, fold each currency into its fullest stacks
    // with native Merge transactions: same item identities for the kept stacks, total value conserved.
    internal static class NativeCurrencyStacks
    {
        private static readonly HashSet<string> Currencies = new HashSet<string>(StringComparer.Ordinal)
        {
            "5449016a4bdc2d6f028b456f", // roubles
            "5696686a4bdc2da3298b456a", // dollars
            "569668774bdc2da2298b4568", // euros
        };

        internal static long Total(Player player, string template) =>
            player.InventoryController.Inventory.Equipment.GetAllItems()
                .Where(item => item.TemplateId.ToString() == template).Sum(item => (long)item.StackObjectsCount);

        // Returns the number of merges performed. Throws if a native transaction fails or value changes.
        internal static async Task<int> Consolidate(Player player)
        {
            int merges = 0;
            foreach (string currency in Currencies)
            {
                long before = Total(player, currency);
                while (true)
                {
                    var stacks = player.InventoryController.Inventory.Equipment.GetAllItems()
                        .Where(item => item.TemplateId.ToString() == currency && item.StackObjectsCount < item.StackMaxSize)
                        .OrderByDescending(item => item.StackObjectsCount).ToList();
                    if (stacks.Count < 2) break;
                    var target = stacks[0];
                    var source = stacks.Skip(1).FirstOrDefault(item => target.StackObjectsCount + item.StackObjectsCount <= target.StackMaxSize);
                    if (source == null)
                    {
                        // Top up the fullest stack from the smallest; the remainder stays as one stack.
                        source = stacks[stacks.Count - 1];
                        int room = target.StackMaxSize - target.StackObjectsCount;
                        var transfer = ItemManipulator.TransferMax(source, target, room, player.InventoryController, true);
                        if (transfer.Failed) break;
                        await Run(player, transfer.Value);
                    }
                    else
                    {
                        var merge = ItemManipulator.Merge(source, target, player.InventoryController, true);
                        if (merge.Failed) break;
                        await Run(player, merge.Value);
                    }
                    merges++;
                    if (merges > 256) throw new InvalidOperationException("Currency consolidation did not converge.");
                }
                if (Total(player, currency) != before) throw new InvalidOperationException("Currency consolidation changed the carried total.");
            }
            return merges;
        }

        private static Task Run(Player player, IOperationResult operation)
        {
            var done = new TaskCompletionSource<bool>();
            player.InventoryController.RunNetworkTransaction(operation, result =>
            {
                if (result.Succeed) done.TrySetResult(true);
                else done.TrySetException(new InvalidOperationException("Native currency merge failed: " + result.Error));
            });
            return done.Task;
        }
    }
}
