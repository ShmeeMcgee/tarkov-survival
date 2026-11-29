using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;

namespace TarkovSurvival.Client
{
    // Selling at a camp (Claude, 2026-11-23). One carried, searched, single item (or one stack) is removed and paid
    // for in native roubles placed into carried inventory, as one native transaction: every step keeps its native
    // undo, and any failure before publication rolls the whole sale back and verifies the inventory is unchanged.
    // Prices are the server's quote (a fraction of the native handbook value), never the client's.
    internal static class NativeTraderSale
    {
        internal static int StacksToppedUp;   // QA: payouts merged into a carried stack
        private static bool busy;

        // What may be sold: loose items in carried grids, no contents/attachments, not currency or quest items.
        internal static bool Sellable(Player actor, Item item)
        {
            var controller = actor?.InventoryController;
            if (controller == null || item == null || !(item.CurrentAddress?.Container is Grid) || item.QuestItem) return false;
            if (item.TemplateId.ToString() == NativeTraderCatalogSnapshot.Rubles || item.GetAllItems().Skip(1).Any()) return false;
            if (!ReferenceEquals(item.Owner, controller)) return false;
            return controller.SearchController.GetObserverItemState(item, item.CurrentAddress) == EObserverItemState.Known;
        }

        internal static string Execute(GameWorld world, Player actor, NativeCheckpointProbe checkpoint, Item item, long unitPrice,
            NativeWorldTraderTasks contact, ManualLogSource log)
        {
            if (SynchronizationContext.Current?.GetType().FullName != "UnityEngine.UnitySynchronizationContext") return "Selling requires the game's main thread.";
            if (busy || NativeTraderPurchasePrototype.RequiresRecovery) return "Trading is busy. Try again.";
            busy = true;
            var undo = new List<IRollable>();
            var events = new List<IOperationResult>();
            IReadOnlyList<ItemRecord> before = null;
            bool published = false;
            try
            {
                NativeTraderPurchasePrototype.RequireCurrent(world, actor, contact, () => true);
                if (!Sellable(actor, item) || unitPrice < 1) return "That item can't be sold here.";
                long total = checked(unitPrice * Math.Max(1, item.StackObjectsCount));
                if (!checkpoint.TryCaptureImportantChange(world, actor)) return "Save unavailable. Try again after the current action finishes.";
                var controller = actor.InventoryController;
                before = NativeCheckpointProbe.EquipmentOf(actor);
                string name = item.ShortName.Localized();
                int count = Math.Max(1, item.StackObjectsCount);

                var removed = ItemManipulator.Remove(item, controller, false);
                if (removed.Failed) throw new InvalidOperationException("Native removal rejected: " + removed.Error);
                undo.Add(removed.Value); events.Add(removed.Value);

                // Fresh rouble stacks (native max stack size) staged in a private owner, then placed natively.
                var factory = Singleton<ItemFactory>.Instance;
                var staging = factory.CreateFakeStash(MongoID.Generate(false));
                var grid = new Grid("Survival sale staging", 15, 15, false, Array.Empty<ItemFilter>(), staging);
                staging.Grids[0] = grid;
                var stagingOwner = new ItemController(staging, controller.ID, "Survival sale staging", false, (EOwnerType)0);
                // Top up the money the player already carries (fullest stack first, as Tarkov's trader screen does); only the
                // remainder goes into new stacks in free space. A stack inside the sold item is never a target.
                var soldParts = new HashSet<Item>(item.GetAllItems());
                var carried = controller.Inventory.Equipment.GetAllItems()
                    .Where(cash => cash.TemplateId.ToString() == NativeTraderCatalogSnapshot.Rubles && cash.StackObjectsCount > 0 &&
                        cash.StackObjectsCount < cash.StackMaxSize && !soldParts.Contains(cash) && ReferenceEquals(cash.Owner, controller) &&
                        controller.SearchController.GetObserverItemState(cash, cash.CurrentAddress) == EObserverItemState.Known)
                    .ToList();
                var probe = factory.CreateItem(factory.NextId, NativeTraderCatalogSnapshot.Rubles, null);
                int maxStack = Math.Max(1, probe.StackMaxSize);
                var plan = CurrencyPayout.Make(total, carried.Select(cash => cash.StackObjectsCount).ToList(), maxStack);
                long left = plan.NewStacks.Sum(amount => (long)amount);
                foreach (var (stack, topUp) in plan.TopUps)
                {
                    var target = carried[stack];
                    var coins = factory.CreateItem(factory.NextId, NativeTraderCatalogSnapshot.Rubles, null);
                    coins.StackObjectsCount = topUp;
                    var stagedCoins = grid.AddAnywhere(coins, EErrorHandlingType.Ignore);
                    if (stagedCoins.Failed) throw new InvalidOperationException("Native payout staging rejected: " + stagedCoins.Error);
                    undo.Add(stagedCoins.Value);
                    var merged = ItemManipulator.Merge(coins, target, controller, false);
                    if (merged.Failed)
                    {
                        // This stack would not take it (Tarkov refused the merge): pay that part as a new stack instead.
                        left += topUp;
                        continue;
                    }
                    undo.Add(merged.Value);
                    if (merged.Value is IOperationResult mergeOperation) events.Add(mergeOperation);
                    StacksToppedUp++;
                }
                while (left > 0)
                {
                    var cash = factory.CreateItem(factory.NextId, NativeTraderCatalogSnapshot.Rubles, null);
                    int amount = (int)Math.Min(left, Math.Max(1, cash.StackMaxSize));
                    cash.StackObjectsCount = amount;
                    var staged = grid.AddAnywhere(cash, EErrorHandlingType.Ignore);
                    if (staged.Failed) throw new InvalidOperationException("Native payout staging rejected: " + staged.Error);
                    undo.Add(staged.Value);
                    var placed = ItemManipulator.QuickFindAppropriatePlace(cash, controller, new[] { controller.Inventory.Equipment },
                        ItemManipulator.EMoveItemOrder.IgnoreItemParent, false);
                    if (placed.Failed) throw new InvalidOperationException("No room for the payment: " + placed.Error);
                    undo.Add(placed.Value);
                    if (placed.Value is IOperationResult operation) events.Add(operation);
                    // The payout is the player's now: known, not found-in-raid.
                    (controller.SearchController as IPlayerSearchController)?.SetItemAsKnown(cash, false);
                    left -= amount;
                }
                NativeTraderPurchasePrototype.RequireCurrent(world, actor, contact, () => true);
                published = true;
                foreach (var operation in events) operation.RaiseEvents(controller, CommandStatus.Begin);
                foreach (var operation in events) operation.RaiseEvents(controller, CommandStatus.Succeed);
                GC.KeepAlive(stagingOwner);
                if (!checkpoint.TryCaptureImportantChange(world, actor))
                    log?.LogWarning("Sale completed; the save will follow on the next checkpoint.");
                log?.LogInfo("Sold " + name + " x" + count + " for " + total + " RUB at " + NativeTraderRoster.NameOf(contact.ShopTrader) + "'s camp.");
                return "Sold " + name + (count > 1 ? " ×" + count : "") + " for " + total.ToString("N0") + " ₽.";
            }
            catch (Exception error)
            {
                if (published) { log?.LogError("Sale published but native events failed: " + error.Message); return "Sold, but the inventory view may need reopening."; }
                bool restored = true;
                for (int index = undo.Count - 1; index >= 0; index--)
                    try { undo[index].RollBack(); }
                    catch (Exception rollback) { restored = false; log?.LogError("Sale rollback failed: " + rollback.Message); }
                try { if (before != null) NativeInventorySnapshot.VerifyMatch(before, NativeInventorySnapshot.Capture(actor.InventoryController.Inventory.Equipment)); }
                catch (Exception mismatch) { restored = false; log?.LogError("Sale rollback mismatch: " + mismatch.Message); }
                log?.LogWarning("Sale failed (" + (restored ? "restored" : "NOT restored") + "): " + error.GetBaseException().Message);
                return restored ? (error.GetBaseException().Message.IndexOf("maximum limit", StringComparison.OrdinalIgnoreCase) >= 0 ? "You can't carry any more roubles, so nothing was sold. Store some money first." : "Sale failed and your items were restored. Make room for the payment and try again.") : "Sale failed. Your save needs to recover. Quit the game, start it again and press Continue Survival.";
            }
            finally { busy = false; }
        }
    }
}
