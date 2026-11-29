using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using BepInEx.Logging;
using Comfort.Common;
using Diz.LanguageExtensions;
using EFT;
using EFT.HealthSystem;
using EFT.InventoryLogic;
using EFT.InventoryLogic.Operations;
using HarmonyLib;
using Newtonsoft.Json;
using UnityEngine;
using InventoryOperation = EFT.InventoryLogic.Operations.AbstractOperation;

namespace TarkovSurvival.Client
{
    internal sealed class NativeCheckpointProbe
    {
        private readonly ConfigEntry<KeyCode> saveKey;
        private readonly ConfigEntry<int> interval;
        private readonly ConfigEntry<int> questCheckInterval;
        private readonly ManualLogSource log;
        private readonly ConditionalWeakTable<GameWorld, DeathObservation> deaths =
            new ConditionalWeakTable<GameWorld, DeathObservation>();
        private readonly ConditionalWeakTable<GameWorld, PendingProtectedDeath> pendingProtectedDeaths =
            new ConditionalWeakTable<GameWorld, PendingProtectedDeath>();
        private static NativeCheckpointProbe deathObserver;
        private static AccessTools.FieldRef<Player, EFT.Interactive.Corpse> nativeCorpse;
        private readonly Dictionary<string, LiveCorpse> liveCorpses = new Dictionary<string, LiveCorpse>();
        private GameWorld world;
        private WorldPosition initialSpawn;
        private Player consumptionPlayer;
        private FoodDrink activeProvision;
        private float energyBeforeProvision;
        private float hydrationBeforeProvision;
        private float resourceBeforeProvision;
        private float nextSave;
        private float nextCorpseSweep;
        private float nextQuestCheck;
        private float nextQuestSaveAttempt;
        private string observedQuestProgress;
        private string observedQuestItems;
        private bool questProgressDirty;
        private DurableMove corpseRecovery;
        private DurableMove storageTest;
        private bool canObserveRecovery;
        private bool canTestStorage;
        private bool canTestStacks;

        public NativeCheckpointProbe(ConfigFile config, ManualLogSource logger)
        {
            staticLog = logger;
            log = logger;
            saveKey = NativeStorageProbe.OffNumpad(config.Bind("Controls", "SaveCampaign", KeyCode.F11,
                "Save your game now (position, gear and health)."), KeyCode.Keypad9);
            interval = config.Bind("Checkpoint", "IntervalSeconds", 60,
                new ConfigDescription("Autosave every this many seconds (0 = off; saving after eating, drinking and quest changes still happens).",
                    new AcceptableValueRange<int>(0, 3600)));
            questCheckInterval = config.Bind("Checkpoint", "QuestJournalCheckSeconds", 2,
                new ConfigDescription("How often quest, XP and trader progress is checked for an extra save (0 = off).",
                    new AcceptableValueRange<int>(0, 60)));
        }

        public void Update(GameWorld current, Player player)
        {
            if (!Singleton<AbstractGame>.Instantiated ||
                !(Singleton<AbstractGame>.Instance is LocalGame game) || !game.InRaid)
                return;

            float now = Time.realtimeSinceStartup;
            if (!ReferenceEquals(world, current))
            {
                world = current;
                initialSpawn = PositionOf(current, player);
                nextSave = now;
                nextCorpseSweep = now;
                nextQuestCheck = now;
                nextQuestSaveAttempt = now;
                observedQuestProgress = null;
                observedQuestItems = null;
                questProgressDirty = false;
                liveCorpses.Clear();
                corpseRecovery = null;
            }
            if (deaths.TryGetValue(current, out var death))
            {
                if (!death.Verifying && !ReferenceEquals(player, death.Body) && player.HasGamePlayerOwner)
                {
                    death.Verifying = true;
                    current.StartCoroutine(FinishRespawnAfterPhysics(current, player, death));
                }
                return;
            }

            bool provisionFinished = ObserveProvision(player);
            if (now >= nextCorpseSweep)
            {
                nextCorpseSweep = now + 5f;
                SweepExpiredBodies(current, player);
            }

            int every = interval.Value;
            bool manual = Cursor.lockState == CursorLockMode.Locked && Input.GetKeyDown(saveKey.Value);
            if (activeProvision != null)
            {
                if (manual)
                    log.LogInfo("The survival save will wait for the current food or drink use to finish.");
                return;
            }
            ObserveQuestProgress(current, player, now);
            bool questSaveDue = questProgressDirty && now >= nextQuestSaveAttempt;
            if (!manual && !provisionFinished && !questSaveDue && (every == 0 || now < nextSave))
                return;
            nextSave = now + every;
            // A failed or deferred important-change save must remain dirty, with a
            // bounded retry rate rather than a disk write and warning every frame.
            nextQuestSaveAttempt = now + 5f;
            if (!NativeCheckpointRestore.CanCheckpoint(current))
            {
                if (manual)
                    log.LogWarning("The last checkpoint is protected until a restore is verified in the raid.");
                return;
            }

            try
            {
                if (Capture(current, player, manual) && questSaveDue)
                    log.LogInfo("Native quest progress triggered an automatic campaign checkpoint.");
            }
            catch (Exception error)
            {
                log.LogWarning("Player checkpoint failed: " + error);
            }
        }

        private void ObserveQuestProgress(GameWorld current, Player player, float now)
        {
            int seconds = questCheckInterval.Value;
            if (seconds == 0 || now < nextQuestCheck || !NativeCheckpointRestore.CanCheckpoint(current))
                return;
            nextQuestCheck = now + seconds;
            try
            {
                string progress = NativeQuestProgress.Capture(player.Profile);
                if (observedQuestProgress != null && !string.Equals(observedQuestProgress, progress, StringComparison.Ordinal))
                    questProgressDirty = true;
                observedQuestProgress = progress;
                var questItems = NativeQuestInventoryPrototype.CaptureIfQa(player.Profile);
                string items = questItems == null ? null : FlatItemRecords.Write(questItems);
                if (observedQuestItems != null && !string.Equals(observedQuestItems, items, StringComparison.Ordinal))
                    questProgressDirty = true;
                observedQuestItems = items;
            }
            catch (Exception error)
            {
                nextQuestCheck = now + Math.Max(seconds, 10);
                log.LogWarning("Quest journal observation failed; the last good checkpoint is retained: " + error.Message);
            }
        }

        private bool ObserveProvision(Player player)
        {
            if (!ReferenceEquals(consumptionPlayer, player))
            {
                consumptionPlayer = player;
                activeProvision = null;
            }
            if (!(player.HealthController is ActiveHealthController health))
                return false;

            // Native food/drink uses the meds hands controller. EFT applies the final resource
            // drain and any interruption adjustment before it puts those hands away.
            var provision = player.HandsController is Player.MedsController hands ? hands.Item as FoodDrink : null;
            if (ReferenceEquals(activeProvision, provision))
                return false;

            bool finished = activeProvision != null;
            if (finished)
                log.LogInfo($"Food/drink use finished. Energy {energyBeforeProvision:F1} -> {health.Energy.Current:F1}/{health.Energy.Maximum:F1}, " +
                    $"hydration {hydrationBeforeProvision:F1} -> {health.Hydration.Current:F1}/{health.Hydration.Maximum:F1}, " +
                    $"resource {resourceBeforeProvision:F1} -> {activeProvision.FoodDrinkComponent.HpPercent:F1}.");
            activeProvision = provision;
            if (provision != null)
            {
                energyBeforeProvision = health.Energy.Current;
                hydrationBeforeProvision = health.Hydration.Current;
                resourceBeforeProvision = provision.FoodDrinkComponent.HpPercent;
            }
            return finished;
        }

        internal bool CanCaptureImportantChange(GameWorld current, Player player) =>
            current != null && ReferenceEquals(world, current) && ReferenceEquals(current.MainPlayer, player) &&
            player != null && player.IsYourPlayer && player.HealthController?.IsAlive == true &&
            SurvivalProfile.Matches(player.ProfileId) && activeProvision == null &&
            !(player.HandsController is Player.MedsController) && NativeCheckpointRestore.CanCheckpoint(current);

        internal bool TryCaptureImportantChange(GameWorld current, Player player)
        {
            if (!CanCaptureImportantChange(current, player)) return false;
            try
            {
                bool saved = Capture(current, player, reportDeferral: false);
                if (saved) nextSave = Time.realtimeSinceStartup + interval.Value;
                return saved;
            }
            catch (Exception error)
            {
                log.LogWarning("Important-change checkpoint remains pending: " + error.Message);
                return false;
            }
        }

        internal void RequestQuestInventorySave(GameWorld current, Player player)
        {
            if (!ReferenceEquals(world, current) || !ReferenceEquals(current?.MainPlayer, player)) return;
            questProgressDirty = true;
            nextQuestSaveAttempt = Time.realtimeSinceStartup + 5f;
            if (TryCaptureImportantChange(current, player))
                log.LogInfo("Committed a native world quest pickup checkpoint.");
            else
                log.LogWarning("Native quest pickup save remains pending; bounded checkpoint retry is armed.");
        }

        public void CapturePlacedStorage(GameWorld current, Player player)
        {
            // Placement has already been saved. If this checkpoint is unavailable, the next
            // eligible checkpoint can still register the locked box from its placement ID.
            if (!ReferenceEquals(world, current) || !NativeCheckpointRestore.CanCheckpoint(current))
                return;
            try
            {
                if (Capture(current, player, reportDeferral: true))
                    nextSave = Time.realtimeSinceStartup + interval.Value;
            }
            catch (Exception error)
            {
                log.LogWarning("The crafted toolbox placement is saved. Inventory registration is pending: " + error.Message);
            }
        }

        private bool Capture(GameWorld current, Player player, bool reportDeferral)
        {
            var lap = System.Diagnostics.Stopwatch.StartNew(); var laps = new List<string>();
            void Lap(string name) { laps.Add(name + " " + lap.ElapsedMilliseconds); lap.Restart(); }
            var store = OpenStore(player.ProfileId);
            var previous = store.Load();
            Lap("load");
            if (previous?.PendingArrival != null || (previous != null && previous.Position.Map != current.LocationId))
            {
                if (reportDeferral)
                    log.LogWarning("Player checkpoint paused until a pending arrival or map change can be reconciled.");
                return false;
            }
            var position = RestorablePositionOf(current, player);
            Lap("position");
            var equipment = EquipmentOf(player);
            var healthState = HealthOf(player);
            Lap("equipment");
            var questProgress = NativeQuestProgress.Capture(player.Profile);
            var questItems = NativeQuestInventoryPrototype.CaptureIfQa(player.Profile);
            Lap("quests");
            long? worldClock = current.GameDateTime?.Calculate().Ticks;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var basePath = Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "base-markers");
            var placements = new BaseMarkerStore(basePath, player.ProfileId).LoadStorage(current.LocationId);
            int expiredCorpses = 0;
            var saved = store.Commit(previous?.Revision ?? 0, campaign =>
            {
                if (previous == null)
                    campaign.Start(initialSpawn, healthState);
                campaign.Checkpoint(position, healthState, equipment, worldClock, now, questProgress);
                if (questItems != null) campaign.CheckpointQuestInventory(questItems);
                foreach (var placement in placements)
                {
                    var item = current.FindOwnerById(placement.Id)?.RootItem;
                    if (item == null)
                        continue;
                    var records = FlatItemRecords.Read(NativeInventorySnapshot.Capture(item));
                    campaign.RegisterNativeStorage(placement.Id, placement.Position, records);
                }
                expiredCorpses = campaign.CleanupExpiredCorpses(now);
                Lap("storage");
            });
            Lap("commit");
            log.LogInfo($"Player checkpoint {saved.Revision} saved on {current.LocationId}; {equipment.Count} equipment records. ({string.Join(", ", laps)} ms)");
            observedQuestProgress = questProgress;
            observedQuestItems = questItems == null ? null : FlatItemRecords.Write(questItems);
            questProgressDirty = false;
            nextQuestSaveAttempt = 0;
            MarkCommittedExpirations(saved, current.LocationId, now);
            if (expiredCorpses > 0)
                log.LogInfo($"Removed {expiredCorpses} expired corpse records from the campaign.");
            return true;
        }

        internal static SaveStore OpenStore(string profileId)
        {
            if (NativeWorkbench.RequiresRecovery || NativeTraderPurchasePrototype.RequiresRecovery || NativeTransitAccess.RequiresRecovery)
                throw new InvalidOperationException("A native transaction requires recovery. Restart Survival Lab to recover the committed checkpoint.");
            return new SaveStore(Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "player-checkpoints", profileId + ".json"));
        }

        internal static bool TryCaptureTransitPreflight(GameWorld current, Player player) =>
            deathObserver?.TryCaptureImportantChange(current, player) == true;

        public void AttachDeathObserver(Harmony harmony)
        {
            var target = AccessTools.DeclaredMethod(typeof(LocalPlayer), "OnDead", new[] { typeof(EDamageType) });
            if (target == null)
                throw new MissingMethodException(typeof(LocalPlayer).FullName, "OnDead");
            deathObserver = this;
            var prefix = new HarmonyMethod(typeof(NativeCheckpointProbe), nameof(BeforeLocalDeath)) { priority = Priority.First };
            harmony.Patch(target, prefix: prefix);
            log.LogInfo("Death checkpoint observer attached to the local player.");
            nativeCorpse = AccessTools.FieldRefAccess<Player, EFT.Interactive.Corpse>("Corpse");
        }

        public void AttachDurableMoves(Harmony harmony)
        {
            AttachMoveResult(harmony, typeof(MoveResult));
            canObserveRecovery = true;
            var dispatch = AccessTools.DeclaredMethod(typeof(ItemController), nameof(ItemController.Execute),
                new[] { typeof(InventoryOperation), typeof(Callback) });
            if (dispatch == null)
                throw new MissingMethodException(typeof(ItemController).FullName, nameof(ItemController.Execute));
            harmony.Patch(dispatch, prefix: new HarmonyMethod(typeof(NativeCheckpointProbe), nameof(GuardStorageOperation)));
            canTestStorage = true;
            foreach (var type in new[] { typeof(SplitResult), typeof(MergeResult), typeof(TransferResult) })
                AttachMoveResult(harmony, type);
            canTestStacks = true;
        }

        private static void AttachMoveResult(Harmony harmony, Type resultType)
        {
            var execute = AccessTools.DeclaredMethod(resultType, nameof(MoveResult.Execute), Type.EmptyTypes);
            if (execute == null || execute.ReturnType != typeof(OperationResult))
                throw new MissingMethodException(resultType.FullName, nameof(MoveResult.Execute));
            harmony.Patch(execute,
                prefix: new HarmonyMethod(typeof(NativeCheckpointProbe), nameof(BeforeDurableMove)),
                postfix: new HarmonyMethod(typeof(NativeCheckpointProbe), nameof(AfterDurableMove)));
        }

        public bool TryArmCorpseRecovery(GameWorld current, Player player, EFT.Interactive.Corpse body)
        {
            if (!canObserveRecovery || body == null || body.ItemOwner == null || world != current)
                return false;
            var tracked = liveCorpses.FirstOrDefault(entry => entry.Value.Body == body);
            if (tracked.Key == null || tracked.Value.ExpiredInSave)
                return false;
            corpseRecovery = new DurableMove
            {
                World = current, Player = player, Owner = body.ItemOwner, Id = tracked.Key
            };
            return true;
        }

        public void DisarmCorpseRecovery() => corpseRecovery = null;

        public void BindStorageTest(GameWorld current, Player player, ItemController owner)
        {
            if (!canTestStorage || world != current || !NativeCheckpointRestore.CanCheckpoint(current))
                throw new InvalidOperationException("Native storage testing is unavailable until the checkpoint is ready.");
            var saved = OpenStore(player.ProfileId).Load();
            if (saved?.PendingArrival != null || saved?.Position.Map != current.LocationId ||
                !saved.Maps.TryGetValue(current.LocationId, out var map))
                throw new InvalidOperationException("Storage testing requires a living checkpoint on this map.");
            var box = map.Buildings.SingleOrDefault(piece => piece.Kind == "storage" && piece.Id == owner.RootItem.Id);
            if (box == null || !ReferenceEquals(current.FindOwnerById(box.Id), owner))
                throw new InvalidOperationException("The toolbox inventory has not been registered in the campaign.");
            NativeInventorySnapshot.VerifyMatch(box.Items, NativeInventorySnapshot.Capture(owner.RootItem));
            storageTest = new DurableMove { World = current, Player = player, Owner = owner, Id = box.Id, IsStorage = true };
        }

        public void ClearStorageTest() => storageTest = null;

        public bool IsStorageTestFor(Player player) =>
            storageTest != null && !storageTest.Faulted && storageTest.Player == player;

        private static bool GuardStorageOperation(ItemController __instance, InventoryOperation __0, Callback __1)
        {
            var observer = deathObserver;
            var test = observer?.storageTest;
            if (test == null || __0 == null || !Singleton<GameWorld>.Instantiated || Singleton<GameWorld>.Instance != test.World)
                return true;
            if (!TouchesStorage(__0, test.Owner))
                return true;
            if (!test.Faulted && ReferenceEquals(__instance, test.Player.InventoryController) &&
                (__0 is MoveOperation || (observer.canTestStacks && IsStackOperation(__0))) &&
                __0 is IOneItemOperation move)
            {
                // TransferOperation.To1 returns the source address in EFT 40743.
                var to = __0 is ITwoItemOperation second ? second.Item2?.Parent : move.To1;
                if (CanMoveWithBox(test, move.From1?.GetOwnerOrNull(), to?.GetOwnerOrNull()))
                    return true;
            }
            __0.Dispose();
            __1?.Fail("This isn't available in Survival.");
            return false;
        }

        private static bool IsStackOperation(InventoryOperation operation) =>
            operation is SplitOperation || operation is MergeOperation || operation is TransferOperation;

        private static bool TouchesStorage(InventoryOperation operation, ItemController owner)
        {
            if (operation is IOneItemOperation first && (ReferenceEquals(first.From1?.GetOwnerOrNull(), owner) ||
                                                        ReferenceEquals(first.To1?.GetOwnerOrNull(), owner)))
                return true;
            if (operation is ITwoItemOperation second && (ReferenceEquals(second.From2?.GetOwnerOrNull(), owner) ||
                                                         ReferenceEquals(second.To2?.GetOwnerOrNull(), owner)))
                return true;
            return operation.Items.Any(item => item != null && ReferenceEquals(item.Owner, owner)) ||
                   (operation is IParentOperation parent && parent.InternalOperation != null &&
                    TouchesStorage(parent.InternalOperation, owner));
        }

        private static bool CanMoveWithBox(DurableMove test, IItemOwner from, IItemOwner to)
        {
            var player = test.Player.InventoryController;
            return (ReferenceEquals(from, test.Owner) && (ReferenceEquals(to, player) || ReferenceEquals(to, test.Owner))) ||
                   (ReferenceEquals(from, player) && ReferenceEquals(to, test.Owner));
        }

        private static ItemAddress DestinationOf(IItemOperationResult result) =>
            result is IToEmptyAddressResult empty ? empty.To : (result as ITransferOrMergeResult)?.TargetItem?.Parent;

        private static bool BeforeDurableMove(IItemOperationResult __instance, ref OperationResult __result,
                                             out MoveObservation __state)
        {
            __state = null;
            var observer = deathObserver;
            var test = observer?.storageTest;
            var armed = observer?.corpseRecovery;
            if (test == null && armed == null)
                return true;
            var from = __instance.From?.GetOwnerOrNull();
            var to = DestinationOf(__instance)?.GetOwnerOrNull();
            bool stack = !(__instance is MoveResult);
            DurableMove binding;
            if (test != null && (ReferenceEquals(from, test.Owner) || ReferenceEquals(to, test.Owner)))
                binding = test;
            else if (!stack && armed != null && ReferenceEquals(from, armed.Owner) &&
                     ReferenceEquals(to, armed.Player.InventoryController))
            {
                binding = armed;
                observer.corpseRecovery = null;
            }
            else
                return true;
            try
            {
                if (binding.Faulted || !Singleton<GameWorld>.Instantiated || Singleton<GameWorld>.Instance != binding.World ||
                    binding.World.MainPlayer != binding.Player || binding.Player.HealthController?.IsAlive != true ||
                    !NativeCheckpointRestore.CanCheckpoint(binding.World) ||
                    !ReferenceEquals(__instance.Item.Parent?.GetOwnerOrNull(), from) ||
                    (stack && !observer.canTestStacks) ||
                    (binding.IsStorage && !CanMoveWithBox(binding, from, to)))
                    throw new InvalidOperationException("An inventory owner changed before the native move executed.");
                __state = new MoveObservation
                {
                    Binding = binding, ItemId = __instance.Item.Id, From = from, To = to,
                    ResultType = __instance.GetType(),
                    StackTargetId = (__instance as ITransferOrMergeResult)?.TargetItem?.Id,
                    PlayerBefore = EquipmentOf(binding.Player), ContainerBefore = CaptureItems(binding.Owner)
                };
                return true;
            }
            catch (Exception error)
            {
                observer.log.LogWarning("Durable move could not start: " + error.Message);
                __result = new DurableMoveError();
                return false;
            }
        }

        private static void AfterDurableMove(ref OperationResult __result, MoveObservation __state)
        {
            if (__state == null || !__result.Succeeded)
                return;
            var observer = deathObserver;
            var rolled = __result.Value;
            var executed = rolled as IItemOperationResult;
            var binding = __state.Binding;
            try
            {
                if (executed == null || executed.GetType() != __state.ResultType || executed.Item.Id != __state.ItemId ||
                    !ReferenceEquals(executed.From?.GetOwnerOrNull(), __state.From) ||
                    !ReferenceEquals(DestinationOf(executed)?.GetOwnerOrNull(), __state.To))
                    throw new InvalidOperationException("Tarkov executed a different move.");
                string stackId = null;
                if (!(executed is MoveResult))
                {
                    var stack = executed is ITransferOrMergeResult transfer ? transfer.TargetItem : executed.ResultItem;
                    if (stack == null || !ReferenceEquals(stack.Parent?.GetOwnerOrNull(), __state.To) ||
                        (__state.StackTargetId != null && __state.StackTargetId != stack.Id))
                        throw new InvalidOperationException("Tarkov executed a different stack transfer.");
                    stackId = stack.Id;
                }
                CommitDurableMove(__state, stackId);
            }
            catch (Exception error)
            {
                // This is the executed result before the async operation announces success.
                __result = new DurableMoveError();
                try
                {
                    if (rolled == null)
                        throw new InvalidOperationException("Tarkov did not supply the executed move rollback.");
                    rolled.RollBack();
                    NativeInventorySnapshot.VerifyMatch(__state.PlayerBefore, NativeInventorySnapshot.Capture(
                        binding.Player.InventoryController.Inventory.Equipment));
                    NativeInventorySnapshot.VerifyMatch(__state.ContainerBefore, NativeInventorySnapshot.Capture(
                        binding.Owner.RootItem));
                    observer.log.LogWarning("Rejected and rolled back an unsaved native move: " + error.Message);
                }
                catch (Exception rollbackError)
                {
                    binding.Faulted = true;
                    observer.log.LogError("Native item rollback could not be verified: " + rollbackError.Message);
                }
                return;
            }
            observer.log.LogInfo(binding.IsStorage ? "Committed a durable native toolbox move."
                : "Committed a native corpse item recovery and its player checkpoint together.");
        }

        private static void CommitDurableMove(MoveObservation move, string stackId)
        {
            var binding = move.Binding;
            var player = binding.Player;
            var current = binding.World;
            var store = OpenStore(player.ProfileId);
            var previous = store.Load() ?? throw new InvalidDataException("There is no committed campaign.");
            if (previous.PendingArrival != null || previous.Position.Map != current.LocationId)
                throw new InvalidOperationException("The native move requires a living checkpoint on this map.");
            var contents = CaptureItems(binding.Owner);
            if (binding.IsStorage && ReferenceEquals(move.From, move.To))
            {
                NativeInventorySnapshot.VerifyMatch(move.PlayerBefore,
                    NativeInventorySnapshot.Capture(player.InventoryController.Inventory.Equipment));
                if (stackId == null)
                    store.CommitObservedStorageRearrangement(previous.Revision, binding.Id, move.ItemId, move.ContainerBefore, contents);
                else
                    store.CommitObservedStorageStackRearrangement(previous.Revision, binding.Id, move.ItemId, stackId,
                        move.ContainerBefore, contents, FlatItemRecords.ReadStack);
                return;
            }
            var equipment = EquipmentOf(player);
            var position = RestorablePositionOf(current, player);
            var health = HealthOf(player);
            var clock = current.GameDateTime?.Calculate().Ticks;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            // A native quest operation may have changed both gear and progress
            // since the last checkpoint. Do not publish one half through a move.
            string questProgress = NativeQuestProgress.Capture(player.Profile);
            if (binding.IsStorage && stackId != null)
                store.CommitObservedStorageStackMove(previous.Revision, binding.Id, ReferenceEquals(move.To, binding.Owner),
                    move.ItemId, stackId, move.PlayerBefore, move.ContainerBefore, equipment, contents,
                    FlatItemRecords.ReadStack, position, health, clock, now, questProgress);
            else if (binding.IsStorage)
                store.CommitObservedStorageMove(previous.Revision, binding.Id, ReferenceEquals(move.To, binding.Owner),
                    move.ItemId, move.PlayerBefore, move.ContainerBefore, equipment, contents, position, health, clock, now, questProgress);
            else
                store.CommitObservedCorpseRecovery(previous.Revision, binding.Id, move.ItemId, move.PlayerBefore,
                    move.ContainerBefore, equipment, contents, position, health, clock, now, questProgress);
        }

        private static IReadOnlyList<ItemRecord> CaptureItems(ItemController owner) =>
            FlatItemRecords.Read(NativeInventorySnapshot.Capture(owner.RootItem));

        private static void BeforeLocalDeath(LocalPlayer __instance)
        {
            var observer = deathObserver;
            if (observer == null || !Singleton<GameWorld>.Instantiated)
                return;
            try
            {
                var current = Singleton<GameWorld>.Instance;
                if (current == null || !ReferenceEquals(current.MainPlayer, __instance) ||
                    !SurvivalProfile.Matches(__instance.ProfileId))
                    return;
                observer.CaptureDeath(current, __instance);
            }
            catch (Exception error)
            {
                observer.log.LogWarning("Death checkpoint could not be committed: " + error.Message);
            }
        }

        private void CaptureDeath(GameWorld current, Player player)
        {
            if (deaths.TryGetValue(current, out _))
                return;
            if (pendingProtectedDeaths.TryGetValue(current, out var pending))
            {
                if (!ReferenceEquals(pending.Body, player)) throw new InvalidOperationException("Protected death actor changed.");
                RecordCommittedDeath(current, player, pending.Publish());
                return;
            }
            var store = OpenStore(player.ProfileId);
            var previous = store.Load();
            if (previous != null && (previous.PendingArrival != null
                ? !previous.IsPendingTransitDestination(current.LocationId)
                : previous.Position.Map != current.LocationId))
                return;
            var root = Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival");
            WorldPosition claim = null;
            try
            {
                claim = new BaseMarkerStore(Path.Combine(root, "base-markers"), player.ProfileId).LoadBedroll();
            }
            catch (Exception error) when (error is IOException || error is InvalidDataException || error is UnauthorizedAccessException)
            {
                log.LogWarning("Cannot read the current base claim. Using the campaign's saved respawn target.");
            }
            var rules = Rules.Load(Path.Combine(root, "survival.json"));
            var position = PositionOf(current, player);
            var firstSpawn = InitialPositionOf(current, player);
            // Freeze the entire ownership transfer before attempting publication.
            // Retrying must never take a later snapshot of a lootable dead actor.
            var equipment = EquipmentOf(player);
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long? clock = current.GameDateTime?.Calculate().Ticks;
            string progress = NativeQuestProgress.Capture(player.Profile);
            var questItems = NativeQuestInventoryPrototype.CaptureIfQa(player.Profile);
            bool protect = NativeSecurePouch.PreservationEnabled(player);
            string pouch = protect ? player.InventoryController.Inventory.Equipment.GetSlot(EquipmentSlot.SecuredContainer)?.ContainedItem?.Id : null;
            Func<Campaign> publish = () => store.CommitDeath(previous?.Revision ?? 0, position, equipment,
                now, rules, claim, initialSpawn: firstSpawn, gameClockTicks: clock, destroyCarriedItems: true,
                questProgressJson: progress, questItems: questItems, securePouchId: pouch);
            if (protect) pendingProtectedDeaths.Add(current, new PendingProtectedDeath { Body = player, Publish = publish });
            RecordCommittedDeath(current, player, publish());
        }

        public static bool RetryProtectedDeath(string profileId, string map)
        {
            var observer = deathObserver;
            var current = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            var player = current?.MainPlayer;
            if (observer == null || current == null || current.LocationId != map || player?.ProfileId != profileId ||
                player.HealthController?.IsAlive != false || !SurvivalProfile.Matches(profileId)) return false;
            if (observer.deaths.TryGetValue(current, out var committed)) return ReferenceEquals(committed.Body, player);
            if (!observer.pendingProtectedDeaths.TryGetValue(current, out _)) return false;
            observer.CaptureDeath(current, player);
            return observer.deaths.TryGetValue(current, out _);
        }

        // ---- Death bedroll chooser (called by the auto-respawn plugin through reflection) ----
        // Rows "id\tname\tmap\tdefault" for the committed death on this map; null when no choice is possible
        // (no committed death here, a choice was already made, or another flow owns the respawn).
        public static string[] RespawnChoices(string profileId, string map)
        {
            var observer = deathObserver;
            var current = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            if (observer == null || current == null || current.LocationId != map || !SurvivalProfile.Matches(profileId) ||
                !observer.deaths.TryGetValue(current, out var death)) return null;
            var saved = OpenStore(profileId).Load();
            var pending = saved?.PendingArrival;
            if (saved?.Revision != death.Revision || pending?.Kind != "respawn" || pending.BedrollChoices != null || pending.RandomSpawn) return null;
            var beds = OwnedBedrolls(profileId);
            int index = 0;
            return beds.Select(bed => string.Join("\t", bed.Id, string.IsNullOrWhiteSpace(bed.Name) ? "Bedroll " + (++index) : bed.Name,
                bed.Position.Map, SamePlace(bed.Position, pending.PreferredPosition) ? "1" : "0")).ToArray();
        }

        // Atomically records the chosen bedroll id (or Campaign.RandomWoodsRespawn) for the committed death.
        // Returns null on success, otherwise a player-facing reason; the committed default respawn stays valid.
        public static string SelectRespawn(string profileId, string map, string choiceId)
        {
            var observer = deathObserver;
            var current = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            if (observer == null || current == null || current.LocationId != map || !observer.deaths.TryGetValue(current, out var death))
                return "The death is no longer pending on this map.";
            try
            {
                var store = OpenStore(profileId);
                var selected = store.SelectRespawnAfterDeath(death.Revision, OwnedBedrolls(profileId), choiceId);
                death.Revision = selected.Revision; // later respawn commits compare against the selection revision
                observer.log.LogInfo($"Respawn choice '{choiceId}' committed at revision {selected.Revision}: {selected.PendingArrival.Map}" +
                    (selected.PendingArrival.RandomSpawn ? " (random native spawn)." : "."));
                return null;
            }
            catch (Exception error) when (error is IOException || error is InvalidOperationException || error is InvalidDataException || error is UnauthorizedAccessException)
            {
                observer.log.LogWarning("Respawn choice not saved; the committed default remains: " + error.Message);
                return error is IOException ? "The save is busy. Try again in a moment." : "That choice is no longer available.";
            }
        }

        private static IReadOnlyList<Building> OwnedBedrolls(string profileId) =>
            new BaseMarkerStore(Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "base-markers"), profileId).LoadBedrolls();

        private static bool SamePlace(WorldPosition a, WorldPosition b) => a != null && b != null && a.Map == b.Map &&
            Math.Abs(a.X - b.X) < .01f && Math.Abs(a.Y - b.Y) < .01f && Math.Abs(a.Z - b.Z) < .01f;

        private void RecordCommittedDeath(GameWorld current, Player player, Campaign saved)
        {
            var root = Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival");
            var position = PositionOf(current, player);
            deaths.Add(current, new DeathObservation
            {
                Body = player, Revision = saved.Revision, Corpse = saved.Maps[position.Map].Corpses.Last()
            });
            pendingProtectedDeaths.Remove(current);
            try { new BaseMarkerStore(Path.Combine(root, "base-markers"), player.ProfileId).ClearCarriedWood(); }
            catch (Exception error) { log.LogWarning("Death is saved. Clearing carried wood will retry at respawn: " + error.Message); }
            log.LogInfo($"Committed death checkpoint {saved.Revision} on {current.LocationId}; respawn is pending.");
        }

        private IEnumerator FinishRespawnAfterPhysics(GameWorld current, Player player, DeathObservation death)
        {
            yield return new WaitForFixedUpdate();
            yield return null;
            try
            {
                bool moved = false;
                try
                {
                    VerifyReplacement(current, player);
                    moved = CorrectReplacementPosition(current, player, death);
                }
                catch (Exception error)
                {
                    log.LogWarning("Respawn checkpoint remains pending: " + error.Message);
                    yield break;
                }
                if (moved)
                {
                    yield return new WaitForFixedUpdate();
                    yield return null;
                }
                try
                {
                    VerifyReplacement(current, player);
                    FinishRespawn(current, player, death);
                }
                catch (Exception error)
                {
                    log.LogWarning("Respawn checkpoint remains pending: " + error.Message);
                }
            }
            finally
            {
                deaths.Remove(current);
            }
        }

        private static void VerifyReplacement(GameWorld current, Player player)
        {
            if (current == null || current.MainPlayer != player || player.HealthController?.IsAlive != true)
                throw new InvalidOperationException("The replacement player is no longer active.");
        }

        private bool CorrectReplacementPosition(GameWorld current, Player player, DeathObservation death)
        {
            var saved = OpenStore(player.ProfileId).Load();
            var pending = saved?.PendingArrival;
            if (saved?.Revision != death.Revision || pending?.Kind != "respawn" ||
                pending.Map != current.LocationId || pending.PointId == null || pending.PreferredPosition == null)
                return false; // random Woods: native random spawn, nothing to correct toward
            var claim = pending.PreferredPosition;
            var expected = new Vector3(claim.X, claim.Y, claim.Z);
            var currentPosition = PositionOf(current, player);
            var terrain = RaidArrivalTerrain.WithSavedPlacements(current.LocationId, player.ProfileId, player.gameObject.transform);
            if ((player.Position - expected).sqrMagnitude <= 16f && terrain.VerifyStanding(currentPosition))
                return false;
            if (!ArrivalResolver.TryResolve(terrain, claim, null, out var safe))
                throw new InvalidOperationException("The replacement could not reach a safe point near the claimed base. " +
                    terrain.DescribeRejectionAt(claim));
            var target = new Vector3(safe.X, safe.Y, safe.Z);
            if ((player.Position - target).sqrMagnitude < .0025f)
                throw new InvalidOperationException("The replacement did not have verified clearance at the claimed base. " +
                    terrain.LastRejection);
            player.Teleport(target, false);
            log.LogInfo($"Corrected the live replacement to the validated base spawn on {current.LocationId} at {target:F2}.");
            return true;
        }

        private void FinishRespawn(GameWorld current, Player player, DeathObservation death)
        {
            var store = OpenStore(player.ProfileId);
            var saved = store.Load();
            if (saved?.Revision != death.Revision || saved.PendingArrival?.Kind != "respawn")
                return;
            var position = PositionOf(current, player);
            var pending = saved.PendingArrival;
            if (pending.Map != position.Map)
                throw new InvalidOperationException("The replacement is on the wrong map.");
            if (pending.PointId != null && pending.PreferredPosition != null)
            {
                var basePosition = pending.PreferredPosition;
                var offset = player.Position - new Vector3(basePosition.X, basePosition.Y, basePosition.Z);
                if (offset.sqrMagnitude > 16f)
                    throw new InvalidOperationException("The replacement did not reach the claimed base.");
                var terrain = RaidArrivalTerrain.WithSavedPlacements(position.Map, player.ProfileId, player.gameObject.transform);
                if (!terrain.VerifyStanding(position))
                    throw new InvalidOperationException("The replacement has no verified standing clearance at the claimed base. " +
                        terrain.LastRejection);
            }
            var completed = SaveReplacement(current, player, death.Revision);
            MarkCommittedExpirations(completed, current.LocationId, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            nextSave = Time.realtimeSinceStartup + interval.Value;
            log.LogInfo($"Committed replacement checkpoint {completed.Revision} on {position.Map}.");
            if (nativeCorpse != null)
                current.StartCoroutine(CaptureCorpseAppearance(current, player.ProfileId, death));
        }

        private IEnumerator CaptureCorpseAppearance(GameWorld current, string profileId, DeathObservation death)
        {
            yield return new WaitForSecondsRealtime(2f);
            if (current == null || !Singleton<GameWorld>.Instantiated || Singleton<GameWorld>.Instance != current ||
                death.Body == null)
                yield break;
            try
            {
                var body = nativeCorpse(death.Body);
                if (body == null || body.Item == null || !current.LootList.Contains(body))
                {
                    log.LogWarning("The saved death has no registered native body to capture.");
                    yield break;
                }
                if (death.Corpse.DestroyedItemIds != null)
                {
                    current.DestroyLoot(body);
                    log.LogInfo("Removed the Survival corpse after its carried inventory was permanently discarded.");
                    yield break;
                }
                var entry = new LiveCorpse { Body = body, ExpiresAt = death.Corpse.ExpiresAt };
                liveCorpses[death.Corpse.Id] = entry;
                var store = OpenStore(profileId);
                var saved = store.Load();
                if (saved == null || saved.PendingArrival != null || saved.Position.Map != current.LocationId)
                    yield break;
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                MarkCommittedExpirations(saved, current.LocationId, now);
                if (entry.ExpiresAt <= now)
                    yield break;
                var bones = body.GetTransformSync();
                if (bones == null || bones.Length == 0 || body.Customization == null)
                    yield break;
                var position = body.transform.position;
                var rotation = body.transform.eulerAngles;
                // JsonCorpse uses EFT's loot serializer, which also expects an Item tree.
                // Save the appearance separately so the campaign remains the sole inventory owner.
                var appearance = JsonConvert.SerializeObject(new
                {
                    ProfileID = profileId,
                    Customization = body.Customization,
                    Side = body.Side,
                    Position = new[] { position.x, position.y, position.z },
                    Rotation = new[] { rotation.x, rotation.y, rotation.z },
                    Bones = bones.Select(bone => new
                    {
                        Position = new[] { bone.Position.x, bone.Position.y, bone.Position.z },
                        Rotation = new[] { bone.Rotation.x, bone.Rotation.y, bone.Rotation.z, bone.Rotation.w }
                    }).ToArray()
                }, EftJsonConverters.SerializerSettings);
                store.Commit(saved.Revision, campaign => campaign.RecordCorpseAppearance(current.LocationId,
                    death.Corpse.Id, body.Item.Id, appearance, now));
                log.LogInfo($"Captured native corpse appearance on {current.LocationId} with {bones.Length} bone transforms.");
            }
            catch (Exception error)
            {
                log.LogWarning("Native corpse appearance remains unavailable: " + error.Message);
            }
        }

        private void MarkCommittedExpirations(Campaign saved, string map, long now)
        {
            if (liveCorpses.Count == 0 || !saved.Maps.TryGetValue(map, out var mapState))
                return;
            var retained = new HashSet<string>(mapState.Corpses.Select(corpse => corpse.Id));
            foreach (var entry in liveCorpses)
                if (entry.Value.ExpiresAt <= now && !retained.Contains(entry.Key))
                    entry.Value.ExpiredInSave = true;
        }

        private void SweepExpiredBodies(GameWorld current, Player player)
        {
            if (liveCorpses.Count == 0)
                return;
            const float MinimumDistanceSquared = 15f * 15f;
            foreach (var entry in liveCorpses.ToArray())
            {
                var corpse = entry.Value;
                var body = corpse.Body;
                if (body == null || !current.LootList.Contains(body))
                {
                    liveCorpses.Remove(entry.Key);
                    continue;
                }
                if (!corpse.ExpiredInSave || Cursor.lockState != CursorLockMode.Locked ||
                    body.ItemOwner == null || body.ItemOwner.HasActiveEvents ||
                    (body.transform.position - player.Position).sqrMagnitude < MinimumDistanceSquared)
                    continue;
                try
                {
                    current.DestroyLoot(body);
                    liveCorpses.Remove(entry.Key);
                    log.LogInfo($"Despawned an expired Survival player corpse on {current.LocationId}.");
                }
                catch (Exception error)
                {
                    log.LogWarning("Expired Survival player corpse could not be despawned: " + error.Message);
                }
            }
        }

        internal static Campaign SaveReplacement(GameWorld current, Player player, long revision)
        {
            var store = OpenStore(player.ProfileId);
            var saved = store.Load();
            if (saved != null && saved.Maps.Values.Any(map => map.Corpses.Any(corpse => corpse.DestroyedItemIds != null)))
                new BaseMarkerStore(Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "base-markers"),
                    player.ProfileId).ClearCarriedWood();
            return store.CommitRespawn(revision, PositionOf(current, player), HealthOf(player),
                EquipmentOf(player), current.GameDateTime?.Calculate().Ticks, DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                NativeQuestProgress.Capture(player.Profile), NativeQuestInventoryPrototype.CaptureIfQa(player.Profile));
        }

        internal static Campaign SaveTransitArrival(GameWorld current, Player player, long revision,
                                                    IReadOnlyList<ItemRecord> equipment)
        {
            var position = PositionOf(current, player);
            var terrain = RaidArrivalTerrain.WithSavedPlacements(position.Map, player.ProfileId, player.gameObject.transform,
                requireNavigation: false);
            if (!terrain.VerifyStanding(position))
                throw new InvalidDataException("Transit arrival has no verified standing clearance. " + terrain.LastRejection);
            var priorQuestItems = OpenStore(player.ProfileId).Load()?.QuestItems;
            NativeQuestInventoryPrototype.VerifyArrival(player.Profile, priorQuestItems);
            return OpenStore(player.ProfileId).CommitTransitArrival(revision, position, HealthOf(player),
                equipment, current.GameDateTime?.Calculate().Ticks, DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                NativeQuestProgress.Capture(player.Profile),
                priorQuestItems == null ? null : NativeQuestInventoryPrototype.CaptureIfQa(player.Profile));
        }

        internal static WorldPosition PositionOf(GameWorld world, Player player)
        {
            var feet = player.Position;
            return new WorldPosition { Map = world.LocationId, X = feet.x, Y = feet.y,
                Z = feet.z, Yaw = player.gameObject.transform.eulerAngles.y };
        }

        // The position an autosave records (Claude, Nov 24): where the player stands if a restore can verify it; otherwise
        // the nearest spot that passes the same checks (3 m, then the nearest solid walkable ground within 30 m), else the
        // last restorable position on this map. Saves made mid-jump, over water or on rocks restore on solid ground.
        private static WorldPosition lastRestorable;
        internal static int AdjustedSaves;   // QA
        internal static long LastPositionCheckMs;   // QA
        private static ManualLogSource staticLog;
        internal static WorldPosition RestorablePositionOf(GameWorld world, Player player)
        {
            var position = PositionOf(world, player);
            // Cheap first: standing on a flat, solid, non-moving floor right under the feet is restorable as it is (the
            // full check builds the whole saved base and costs ~120 ms, so it only runs when this fails).
            var feet = player.Position;
            if (Physics.Raycast(feet + Vector3.up * .4f, Vector3.down, out var floor, .7f, LayersMaskController.PlayerCollisionsMask, QueryTriggerInteraction.Ignore) &&
                !floor.collider.transform.IsChildOf(player.gameObject.transform) && floor.collider.attachedRigidbody == null && floor.normal.y >= .75f &&
                Mathf.Abs(floor.point.y - feet.y) < .3f)
            { lastRestorable = position; LastPositionCheckMs = 0; return position; }
            try
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                var terrain = RaidArrivalTerrain.WithSavedPlacements(position.Map, player.ProfileId, player.gameObject.transform);
                if (terrain.VerifyStanding(position)) { lastRestorable = position; LastPositionCheckMs = timer.ElapsedMilliseconds; return position; }
                string rejected = terrain.LastRejection;
                WorldPosition chosen = null;
                // Straight below first (a save made mid-jump or mid-fall lands where the player will land).
                if (ArrivalResolver.TryResolveNearest(terrain, position, 0f, out var below, out _)) chosen = below;
                else if (ArrivalResolver.TryResolve(terrain, position, null, out var near)) chosen = near;
                else
                {
                    var walkable = RaidArrivalTerrain.WithSavedPlacements(position.Map, player.ProfileId, player.gameObject.transform,
                        requireNavigation: true);
                    if (ArrivalResolver.TryResolveNearest(walkable, position, NativeCheckpointRestore.NearestSolidGroundRadius, out var nearest, out _))
                        chosen = nearest;
                    else if (lastRestorable?.Map == position.Map) chosen = lastRestorable;
                }
                LastPositionCheckMs = timer.ElapsedMilliseconds;
                staticLog?.LogInfo($"Autosave position checked in {LastPositionCheckMs} ms: {rejected ?? "not verifiable"} -> " + (chosen == null ? "kept as is" : "saved the nearest verified spot"));
                if (chosen == null) return position;
                AdjustedSaves++;
                return chosen;
            }
            catch { return position; }
        }

        internal static WorldPosition InitialPositionOf(GameWorld world, Player player) =>
            ReferenceEquals(deathObserver?.world, world) ? deathObserver.initialSpawn : PositionOf(world, player);

        internal static IReadOnlyList<ItemRecord> EquipmentOf(Player player) =>
            FlatItemRecords.Read(NativeInventorySnapshot.Capture(player.InventoryController.Inventory.Equipment));

        internal static string HealthOf(Player player)
        {
            if (!(player.HealthController is ActiveHealthController health))
                throw new InvalidOperationException("The local health controller is unavailable.");
            // EFT fills metabolism and temperature when it allocates the snapshot.
            // A bare null binds to the overload that requires transit recovery settings.
            return JsonConvert.SerializeObject(health.Store((Profile.HealthInfo)null), EftJsonConverters.SerializerSettings);
        }

        private sealed class DeathObservation
        {
            public Player Body;
            public long Revision;
            public Corpse Corpse;
            public bool Verifying;
        }

        private sealed class PendingProtectedDeath
        {
            public Player Body;
            public Func<Campaign> Publish;
        }

        private sealed class LiveCorpse
        {
            public EFT.Interactive.Corpse Body;
            public long ExpiresAt;
            public bool ExpiredInSave;
        }

        private sealed class DurableMove
        {
            public GameWorld World;
            public Player Player;
            public ItemController Owner;
            public string Id;
            public bool IsStorage;
            public bool Faulted;
        }

        private sealed class MoveObservation
        {
            public DurableMove Binding;
            public string ItemId;
            public string StackTargetId;
            public Type ResultType;
            public IItemOwner From;
            public IItemOwner To;
            public IReadOnlyList<ItemRecord> PlayerBefore;
            public IReadOnlyList<ItemRecord> ContainerBefore;
        }

        private sealed class DurableMoveError : InventoryError
        {
            public override string ToString() => "Survival could not save this item move.";
        }
    }
}
