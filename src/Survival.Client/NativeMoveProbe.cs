using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using BepInEx.Logging;
using Comfort.Common;
using Diz.LanguageExtensions;
using EFT;
using EFT.InventoryLogic;

namespace TarkovSurvival.Client
{
    internal static class NativeMoveProbe
    {
        private static Watch watch;
        private static readonly ConditionalWeakTable<IOperationResult, Observation> awaitingCompletion =
            new ConditionalWeakTable<IOperationResult, Observation>();

        public static void Arm(GameWorld world, ItemController player, ItemController container, ManualLogSource log,
                               bool testRollback)
        {
            watch = new Watch { World = world, Player = player, Container = container, Log = log, TestRollback = testRollback };
        }

        public static void ClearOutside(GameWorld world)
        {
            if (watch != null && !ReferenceEquals(watch.World, world))
                watch = null;
        }

        public static void BeforeMove(Item __0, ItemAddress __1, bool __3, out Observation __state) =>
            __state = __3 ? null : ObserveStart(__0, __1, wholeMove: true);

        public static void BeforeSplit(Item __0, ItemAddress __2, bool __5, out Observation __state) =>
            __state = __5 ? null : ObserveStart(__0, __2, wholeMove: false);

        public static void BeforeMerge(Item __0, Item __1, bool __3, out Observation __state) =>
            __state = __3 ? null : ObserveStart(__0, __1?.Parent, wholeMove: false);

        public static void BeforeTransfer(Item __0, Item __1, bool __4, out Observation __state) =>
            __state = __4 ? null : ObserveStart(__0, __1?.Parent, wholeMove: false);

        private static Observation ObserveStart(Item item, ItemAddress destination, bool wholeMove)
        {
            var active = watch;
            if (active == null || item == null || destination == null || (!wholeMove && active.TestRollback))
                return null;

            try
            {
                var from = item.Parent?.GetOwnerOrNull() as ItemController;
                var to = destination.GetOwnerOrNull() as ItemController;
                bool storing = ReferenceEquals(from, active.Player) && ReferenceEquals(to, active.Container);
                bool retrieving = ReferenceEquals(from, active.Container) && ReferenceEquals(to, active.Player);
                bool rearranging = wholeMove && ReferenceEquals(from, active.Container) && ReferenceEquals(to, active.Container);
                if (!storing && !retrieving && !rearranging)
                    return null;

                var sourceBefore = FlatItemRecords.Read(NativeInventorySnapshot.Capture(from.RootItem));
                var targetBefore = rearranging ? sourceBefore : FlatItemRecords.Read(NativeInventorySnapshot.Capture(to.RootItem));
                if (!sourceBefore.Any(record => record.Id == item.Id) || (!rearranging && targetBefore.Any(record => record.Id == item.Id)))
                {
                    active.Log.LogWarning("Move observation started after the item had already changed owners.");
                    return null;
                }

                return new Observation
                {
                    World = active.World,
                    Item = item, Source = from, Target = to, Deposit = storing, Log = active.Log,
                    SourceBefore = sourceBefore, TargetBefore = targetBefore, TestRollback = active.TestRollback
                };
            }
            catch (Exception error)
            {
                active.Log.LogWarning("Could not capture native move start: " + error.Message);
                return null;
            }
        }

        public static void AfterMove(ref OperationResult<MoveResult> __result, Observation __state)
        {
            if (__state == null || !__result.Succeeded)
                return;
            watch = null;
            var move = __result.Value;
            bool matches = move != null && ReferenceEquals(move.Item, __state.Item) &&
                           ReferenceEquals(move.From?.GetOwnerOrNull(), __state.Source) &&
                           ReferenceEquals(move.To?.GetOwnerOrNull(), __state.Target);
            if (!matches)
            {
                __state.Log.LogWarning("Could not verify synchronous native move: the rollback result describes a different move.");
                return;
            }
            try
            {
                VerifyMove(move, __state);
                if (!__state.TestRollback)
                {
                    AwaitCompletion(move, __state);
                }
            }
            catch (Exception error)
            {
                __state.Log.LogWarning("Could not verify synchronous native move: " + error.Message);
            }
            if (!__state.TestRollback)
                return;

            // Return a failure at the same synchronous boundary that produced the undo result.
            __result = new RollbackProbeError();
            try
            {
                move.RollBack();
                NativeInventorySnapshot.VerifyMatch(__state.SourceBefore, NativeInventorySnapshot.Capture(__state.Source.RootItem));
                if (!ReferenceEquals(__state.Source, __state.Target))
                {
                    NativeInventorySnapshot.VerifyMatch(__state.TargetBefore, NativeInventorySnapshot.Capture(__state.Target.RootItem));
                }
                __state.Log.LogInfo("Verified native move rollback. Both inventories match their original item trees.");
            }
            catch (Exception error)
            {
                __state.Log.LogError("Native move rollback could not be verified: " + error.Message);
            }
        }

        public static void AfterSplit(OperationResult<SplitResult> __result, Observation __state)
        {
            if (__state != null && __result.Succeeded)
                ObserveStack(__result.Value, __state, __result.Value._item, __result.Value._resultItem, "split", isSplit: true);
        }

        public static void AfterMerge(OperationResult<MergeResult> __result, Observation __state)
        {
            if (__state != null && __result.Succeeded)
                ObserveStack(__result.Value, __state, __result.Value.Item, __result.Value.TargetItem, "merge");
        }

        public static void AfterTransfer(OperationResult<TransferResult> __result, Observation __state)
        {
            if (__state != null && __result.Succeeded)
                ObserveStack(__result.Value, __state, __result.Value.Item, __result.Value.TargetItem, "transfer");
        }

        private static void ObserveStack(IOperationResult result, Observation state, Item source, Item target, string action,
                                         bool isSplit = false)
        {
            watch = null;
            try
            {
                if (!ReferenceEquals(source, state.Item) || !ReferenceEquals(target?.Parent?.GetOwnerOrNull(), state.Target))
                    throw new InvalidOperationException("The result describes a different stack transfer.");
                state.SourceAfter = FlatItemRecords.Read(NativeInventorySnapshot.Capture(state.Source.RootItem));
                state.TargetAfter = FlatItemRecords.Read(NativeInventorySnapshot.Capture(state.Target.RootItem));
                InventoryTransfer.VerifyStackMove(state.SourceBefore, state.TargetBefore, source.Id, target.Id,
                    state.SourceAfter, state.TargetAfter, FlatItemRecords.ReadStack);
                if (isSplit)
                    state.ProvisionalSplitId = target.Id;
                AwaitCompletion(result, state);
                state.Log.LogInfo($"Verified synchronous native stack {action}.");
            }
            catch (Exception error)
            {
                state.Log.LogWarning($"Could not verify native stack {action}: {error.Message}");
            }
        }

        private static void AwaitCompletion(IOperationResult result, Observation state)
        {
            awaitingCompletion.Remove(result);
            awaitingCompletion.Add(result, state);
        }

        public static void BeforeRunTransaction(IOperationResult __0, ref Callback __1)
        {
            if (__0 == null || !awaitingCompletion.TryGetValue(__0, out var observed))
                return;
            awaitingCompletion.Remove(__0);
            var original = __1;
            bool reported = false;
            __1 = result =>
            {
                try
                {
                    if (!reported)
                    {
                        reported = true;
                        ObserveCompletion(observed, result);
                    }
                }
                catch (Exception error)
                {
                    observed.Log.LogWarning("Native move completion could not be verified: " + error.Message);
                }
                finally
                {
                    original?.Invoke(result);
                }
            };
        }

        private static void ObserveCompletion(Observation observed, IResult result)
        {
            if (!Singleton<GameWorld>.Instantiated || !ReferenceEquals(Singleton<GameWorld>.Instance, observed.World))
                return;
            bool accepted = result?.Succeed == true;
            if (accepted && observed.ProvisionalSplitId != null)
            {
                var actualSource = FlatItemRecords.Read(NativeInventorySnapshot.Capture(observed.Source.RootItem));
                var actualTarget = FlatItemRecords.Read(NativeInventorySnapshot.Capture(observed.Target.RootItem));
                InventoryTransfer.VerifyCompletedSplit(observed.SourceBefore, observed.TargetBefore, observed.SourceAfter,
                    observed.TargetAfter, observed.ProvisionalSplitId, actualSource, actualTarget);
                observed.Log.LogInfo("Verified native split completion against the final stack identity and contents.");
                return;
            }
            NativeInventorySnapshot.VerifyMatch(accepted ? observed.SourceAfter : observed.SourceBefore,
                NativeInventorySnapshot.Capture(observed.Source.RootItem));
            if (!ReferenceEquals(observed.Source, observed.Target))
                NativeInventorySnapshot.VerifyMatch(accepted ? observed.TargetAfter : observed.TargetBefore,
                    NativeInventorySnapshot.Capture(observed.Target.RootItem));
            observed.Log.LogInfo(accepted
                ? "Verified native transaction completion. The accepted move matches the observed item trees."
                : "Verified native transaction rejection. Both inventories match the pre-move state.");
        }

        private static void VerifyMove(MoveResult move, Observation state)
        {
            var sourceAfter = state.SourceAfter = FlatItemRecords.Read(NativeInventorySnapshot.Capture(state.Source.RootItem));
            if (ReferenceEquals(state.Source, state.Target))
            {
                InventoryTransfer.VerifyRearrangement(state.SourceBefore, move.Item.Id, sourceAfter);
                state.Log.LogInfo($"Verified synchronous native item rearrangement across {sourceAfter.Count} records.");
                return;
            }
            var targetAfter = state.TargetAfter = FlatItemRecords.Read(NativeInventorySnapshot.Capture(state.Target.RootItem));
            InventoryTransfer.VerifyWholeMove(state.SourceBefore, state.TargetBefore, move.Item.Id, sourceAfter, targetAfter);
            state.Log.LogInfo($"Verified synchronous native item {(state.Deposit ? "deposit" : "retrieval")}. " +
                $"Rollback result captured. Source {state.SourceBefore.Count}->{sourceAfter.Count}, " +
                $"destination {state.TargetBefore.Count}->{targetAfter.Count}.");
        }

        private sealed class RollbackProbeError : InventoryError
        {
            public override string ToString() => "Survival Lab rollback test rejected this move.";
        }

        internal sealed class Observation
        {
            public GameWorld World;
            public Item Item;
            public ItemController Source;
            public ItemController Target;
            public bool Deposit;
            public bool TestRollback;
            public ManualLogSource Log;
            public IReadOnlyList<ItemRecord> SourceBefore;
            public IReadOnlyList<ItemRecord> TargetBefore;
            public IReadOnlyList<ItemRecord> SourceAfter;
            public IReadOnlyList<ItemRecord> TargetAfter;
            public string ProvisionalSplitId;
        }

        private sealed class Watch
        {
            public GameWorld World;
            public ItemController Player;
            public ItemController Container;
            public bool TestRollback;
            public ManualLogSource Log;
        }
    }
}
