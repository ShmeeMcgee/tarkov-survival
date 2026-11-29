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
    // No UI, hook or normal-play caller. Live verification is still required.
    // Prepared products/resources and the trusted catalog quote come from the
    // caller before this synchronous, non-yielding mutation/publication boundary.
    internal static class NativeTraderPurchasePrototype
    {
        private static readonly EquipmentSlot[] DirectSlots =
        {
            EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.Holster, EquipmentSlot.Scabbard,
            EquipmentSlot.Backpack, EquipmentSlot.TacticalVest, EquipmentSlot.ArmorVest, EquipmentSlot.Headwear,
            EquipmentSlot.Earpiece, EquipmentSlot.FaceCover, EquipmentSlot.Eyewear, EquipmentSlot.ArmBand
        };

        private static bool busy, faulted;
        internal static bool RequiresRecovery => faulted;

        internal sealed class Outcome
        {
            internal bool Published;
            internal bool EventsCompleted;
            internal bool RollbackVerified;
            internal bool RequiresRestart;
            internal string Error;
        }

        internal static Outcome Execute(GameWorld world, Player actor, NativeCheckpointProbe checkpoint,
            TraderOffer offer, int quantity, IReadOnlyDictionary<string, int> stockLimits, long restockSeconds,
            Item[] products, NativeWorldTraderTasks contact, Func<bool> quoteStillValid, ManualLogSource log)
        {
            var outcome = new Outcome();
            if (SynchronizationContext.Current?.GetType().FullName != "UnityEngine.UnitySynchronizationContext")
            { outcome.Error = "Native purchase requires the Unity main thread."; return outcome; }
            if (busy || faulted) { outcome.Error = "The native purchase adapter is busy or faulted."; outcome.RequiresRestart = faulted; return outcome; }
            busy = true;
            var undo = new List<IRollable>();
            var events = new List<IOperationResult>();
            IReadOnlyList<ItemRecord> before = null;
            var originalProducts = new Dictionary<Item, IReadOnlyList<ItemRecord>>();
            try
            {
                RequireCurrent(world, actor, contact, quoteStillValid);
                if (checkpoint == null || offer == null || log == null || products == null || quantity < 1 || quantity > 16 ||
                    products.Length != quantity || stockLimits == null || !stockLimits.ContainsKey(offer.OfferId))
                    throw new InvalidOperationException("The purchase requires a bounded trusted quote and prepared product batch.");
                var controller = actor.InventoryController;
                if (!ReferenceEquals(controller.RootItem, controller.Inventory.Equipment))
                    throw new InvalidOperationException("Purchases must use the living equipment root without menu stash access.");
                var productIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var product in products)
                {
                    if (product == null || product.Owner != null || product.CurrentAddress != null || product.StackObjectsCount != 1 ||
                        product.TemplateId.ToString() != offer.ProductTemplate)
                        throw new InvalidOperationException("Prepared product roots must be fresh, detached, single-unit native items.");
                    foreach (var item in product.GetAllItems())
                        if (item.SpawnedInSession || !productIds.Add(item.Id.ToString()))
                            throw new InvalidOperationException("Purchased product IDs must be distinct and non-FIR.");
                    originalProducts.Add(product, FlatItemRecords.Read(NativeInventorySnapshot.Capture(product)));
                }
                if (!checkpoint.TryCaptureImportantChange(world, actor))
                    throw new InvalidOperationException("The purchase preflight checkpoint is unavailable.");
                var store = NativeCheckpointProbe.OpenStore(actor.ProfileId);
                var saved = store.Load();
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                saved = store.Commit(saved.Revision, campaign => campaign.RefreshTraderStock(offer.TraderId, stockLimits, restockSeconds, now));
                long sequence = saved.Traders[offer.TraderId].PurchaseSequence;
                if (saved.Traders[offer.TraderId].Remaining[offer.OfferId] < quantity)
                    throw new InvalidOperationException("The quoted field stock is unavailable.");
                RequireCurrent(world, actor, contact, quoteStillValid);
                before = NativeCheckpointProbe.EquipmentOf(actor);
                if (before.Any(item => productIds.Contains(item.Id)))
                    throw new InvalidOperationException("A prepared product identity already exists in carried equipment.");
                long due = checked(offer.UnitPrice * quantity);
                var payment = new List<(Item Item, int Count)>();
                foreach (var cash in controller.Inventory.Equipment.GetAllItems())
                {
                    if (due == 0) break;
                    if (cash.TemplateId.ToString() != offer.CurrencyTemplate || cash.StackObjectsCount <= 0 ||
                        !ReferenceEquals(cash.Owner, controller) || before.Any(item => item.ParentId == cash.Id.ToString()) ||
                        controller.SearchController.GetObserverItemState(cash, cash.CurrentAddress) != EObserverItemState.Known) continue;
                    int take = (int)Math.Min(due, cash.StackObjectsCount);
                    payment.Add((cash, take)); due -= take;
                }
                if (due != 0)
                {
                    long carried = controller.Inventory.Equipment.GetAllItems().Where(cash => cash.TemplateId.ToString() == offer.CurrencyTemplate).Sum(cash => (long)cash.StackObjectsCount);
                    throw new InvalidOperationException(carried >= checked(offer.UnitPrice * quantity)
                        ? "Insufficient known carried currency for this quote. Search your carried containers first."
                        : "Not enough carried currency for this quote.");
                }

                // A private, unregistered owner supplies the source addresses that
                // native placement expects. It never opens or replaces menu stash.
                var staging = Singleton<ItemFactory>.Instance.CreateFakeStash(MongoID.Generate(false));
                var grid = new Grid("Survival purchase staging", 15, 15, false, Array.Empty<ItemFilter>(), staging);
                staging.Grids[0] = grid;
                var stagingOwner = new ItemController(staging, controller.ID, "Survival purchase staging", false, (EOwnerType)0);
                foreach (var product in products)
                {
                    var added = grid.AddAnywhere(product, EErrorHandlingType.Ignore);
                    if (added.Failed) throw new InvalidOperationException("Native purchase staging rejected: " + added.Error);
                    undo.Add(added.Value);
                }
                foreach (var debit in payment)
                {
                    if (debit.Count == debit.Item.StackObjectsCount)
                    {
                        var removed = ItemManipulator.Remove(debit.Item, controller, false);
                        if (removed.Failed) throw new InvalidOperationException("Native currency removal rejected: " + removed.Error);
                        undo.Add(removed.Value); events.Add(removed.Value);
                    }
                    else
                    {
                        var split = ItemManipulator.SplitToNowhere(debit.Item, debit.Count, controller, controller, false);
                        if (split.Failed) throw new InvalidOperationException("Native partial currency removal rejected: " + split.Error);
                        undo.Add(split.Value); events.Add(split.Value);
                    }
                }
                foreach (var product in products)
                {
                    // A gun, backpack, rig, armour or helmet goes straight into its empty equipment slot (as in the native
                    // trader screen); everything else - and gear whose slot is taken - into free carried space.
                    MoveResult move = null;
                    foreach (var slotName in DirectSlots)
                    {
                        var slot = controller.Inventory.Equipment.GetSlot(slotName);
                        if (slot == null || slot.ContainedItem != null) continue;
                        var direct = ItemManipulator.Move(product, slot.CreateItemAddress(), controller, false);
                        if (direct.Failed) continue;
                        undo.Add(direct.Value);
                        move = direct.Value as MoveResult;
                        if (move == null) throw new InvalidOperationException("Native slot placement returned an unexpected operation kind.");
                        break;
                    }
                    if (move == null)
                    {
                        var placed = ItemManipulator.QuickFindAppropriatePlace(product, controller,
                            new[] { controller.Inventory.Equipment }, ItemManipulator.EMoveItemOrder.IgnoreItemParent, false);
                        if (placed.Failed)
                            throw new InvalidOperationException("Native carried-inventory placement rejected: " + placed.Error);
                        // Retain every successful native undo result before checking
                        // its kind; an unexpected transfer must still be reversible.
                        undo.Add(placed.Value);
                        move = placed.Value as MoveResult;
                        if (move == null)
                            throw new InvalidOperationException("Native placement returned an unexpected operation kind.");
                    }
                    events.Add(move);
                }
                RequireCurrent(world, actor, contact, quoteStillValid);
                var after = NativeCheckpointProbe.EquipmentOf(actor);
                var expected = new List<ItemRecord>();
                foreach (var product in products)
                {
                    var arrived = after.Single(item => item.Id == product.Id.ToString());
                    foreach (var record in originalProducts[product])
                        expected.Add(new ItemRecord { Id = record.Id, TemplateId = record.TemplateId,
                            ParentId = record.Id == product.Id.ToString() ? arrived.ParentId : record.ParentId,
                            AddressJson = record.Id == product.Id.ToString() ? arrived.AddressJson : record.AddressJson,
                            NativeStateJson = record.NativeStateJson });
                }
                store.CommitObservedTraderPurchase(saved.Revision, offer, quantity, sequence, before, after, expected,
                    payment.Select(debit => debit.Item.Id.ToString()).ToArray(), FlatItemRecords.ReadStack,
                    NativeCheckpointProbe.PositionOf(world, actor), NativeCheckpointProbe.HealthOf(actor),
                    world.GameDateTime?.Calculate().Ticks, now, NativeQuestProgress.Capture(actor.Profile));
                // Publication is authoritative. No later event/UI exception may
                // roll back currency or products into an already committed save.
                outcome.Published = true;
                foreach (var operation in events) operation.RaiseEvents(controller, CommandStatus.Begin);
                foreach (var operation in events) operation.RaiseEvents(controller, CommandStatus.Succeed);
                outcome.EventsCompleted = true;
                GC.KeepAlive(stagingOwner);
                return outcome;
            }
            catch (Exception error)
            {
                outcome.Error = error.GetBaseException().Message;
                if (outcome.Published)
                {
                    faulted = true;
                    outcome.RequiresRestart = true;
                    log?.LogError("Purchase published; native event completion failed. No rollback or replay is allowed: " + outcome.Error);
                    return outcome;
                }
                bool rolledBack = true;
                for (int index = undo.Count - 1; index >= 0; index--)
                    try { undo[index].RollBack(); }
                    catch (Exception rollbackError) { rolledBack = false; log?.LogError("Purchase rollback failed: " + rollbackError.Message); }
                try
                {
                    if (before != null) NativeInventorySnapshot.VerifyMatch(before, NativeInventorySnapshot.Capture(actor.InventoryController.Inventory.Equipment));
                    foreach (var product in originalProducts)
                        NativeInventorySnapshot.VerifyMatch(product.Value, NativeInventorySnapshot.Capture(product.Key));
                }
                catch (Exception mismatch) { rolledBack = false; log?.LogError("Purchase rollback mismatch: " + mismatch.Message); }
                outcome.RollbackVerified = rolledBack;
                if (!rolledBack) { faulted = true; outcome.RequiresRestart = true; }
                return outcome;
            }
            finally { busy = false; }
        }

        internal static void RequireCurrent(GameWorld world, Player actor, NativeWorldTraderTasks contact, Func<bool> quoteStillValid)
        {
            if (SynchronizationContext.Current?.GetType().FullName != "UnityEngine.UnitySynchronizationContext")
                throw new InvalidOperationException("Native purchase requires the Unity main thread.");
            if (world == null || actor == null || !actor.IsYourPlayer || actor.Side == EPlayerSide.Savage ||
                world.MainPlayer != actor || actor.HealthController?.IsAlive != true ||
                !SurvivalProfile.Matches(actor.ProfileId) || !NativeCheckpointRestore.CanCheckpoint(world) ||
                !Singleton<AbstractGame>.Instantiated || !(Singleton<AbstractGame>.Instance is LocalGame game) ||
                game.Status != GameStatus.Started || game.GameWorld != world ||
                contact?.CanPurchaseAtContact(world, actor) != true || quoteStillValid?.Invoke() != true)
                throw new InvalidOperationException("A current Survival actor at the validated field contact with an unchanged quote is required.");
        }
    }
}
