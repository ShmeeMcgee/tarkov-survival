using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using HarmonyLib;

namespace TarkovSurvival.Client
{
    internal static class NativeTransitAccess
    {
        internal const string LabsCard = "5c94bbff86f7747ee735c08f";
        private static ConfigEntry<bool> atomicPrototype;
        private static ManualLogSource log;
        private static bool faulted;
        [ThreadStatic] private static Admission active;
        internal static bool RequiresRecovery => faulted;

        internal static void Attach(ConfigFile config, Harmony harmony, ManualLogSource logger)
        {
            log = logger;
            atomicPrototype = config.Bind("WorldTransit", "EnableAtomicEntrySaves", true,
                "Save safely when you travel between maps (turning this off disables travel).");
            var target = AccessTools.DeclaredMethod(typeof(LocalTransitController), "Transit",
                new[] { typeof(TransitPoint), typeof(int), typeof(string), typeof(Dictionary<string, ProfileKey>), typeof(Player) });
            var access = AccessTools.DeclaredMethod(typeof(ClientTransitController), nameof(ClientTransitController.TryGetAccessToLocation),
                new[] { typeof(Player), typeof(int), typeof(string).MakeByRefType() });
            var startupCost = AccessTools.DeclaredMethod(typeof(LocalGame).BaseType, "RemoveUsedLocationKeycard", new[] { typeof(Profile), typeof(string) });
            if (target == null || access == null || startupCost == null) throw new MissingMethodException(typeof(LocalTransitController).FullName, "Transit/access/startup cost");
            harmony.Patch(startupCost, prefix: new HarmonyMethod(typeof(NativeTransitAccess), nameof(BeforeStartupKeyCost)));
            // Install the callee before Harmony compiles the native caller copy.
            harmony.Patch(access,
                prefix: new HarmonyMethod(typeof(NativeTransitAccess), nameof(BeforeNativeAccess)));
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(NativeTransitAccess), nameof(BeforeTransit)) { priority = Priority.First },
                transpiler: new HarmonyMethod(typeof(NativeTransitAccess), nameof(ReplaceNativeEntryCheck)),
                finalizer: new HarmonyMethod(typeof(NativeTransitAccess), nameof(AfterTransit)));
        }

        private static bool BeforeStartupKeyCost(object __instance, Profile __0, string __1)
        {
            if (!(__instance is LocalGame game) || __0 == null || string.IsNullOrEmpty(__1) ||
                __0.Info?.Side == EPlayerSide.Savage || !ReferenceEquals(game.Profile, __0) ||
                !SurvivalProfile.Matches(__0.Id)) return true;
            try
            {
                string map = game.GameWorld?.LocationId;
                var saved = NativeCheckpointProbe.OpenStore(__0.Id).Load();
                if (saved == null || string.IsNullOrEmpty(map) || !string.Equals(saved.ResumeMap, map, StringComparison.OrdinalIgnoreCase)) return true;
                var item = __0.Inventory?.Equipment?.GetAllItems().SingleOrDefault(candidate => candidate.Id == __1);
                if (item == null || !saved.PlayerItems.Any(record => record.Id == __1 && record.TemplateId == item.TemplateId.ToString())) return true;
                // The base game's player factory charges another carried key by
                // template, independently of menu KeyId and transit consumption.
                // This exact identity belongs to the already-committed world.
                log?.LogInfo("Kept an already-saved access key while restoring " + map + ".");
                return false;
            }
            catch (Exception error)
            { throw new InvalidOperationException("Saved-world entry key validation failed before consumption.", error); }
        }

        private static IEnumerable<CodeInstruction> ReplaceNativeEntryCheck(IEnumerable<CodeInstruction> instructions)
        {
            var native = AccessTools.DeclaredMethod(typeof(ClientTransitController), nameof(ClientTransitController.TryGetAccessToLocation),
                new[] { typeof(Player), typeof(int), typeof(string).MakeByRefType() });
            var bridge = AccessTools.DeclaredMethod(typeof(NativeTransitAccess), nameof(ReadAccessForDispatch));
            var code = instructions.ToList(); int replaced = 0;
            foreach (var instruction in code)
                if (instruction.Calls(native))
                { instruction.opcode = OpCodes.Call; instruction.operand = bridge; replaced++; }
            if (replaced != 1) throw new InvalidOperationException("Unsupported native transit access call count.");
            return code;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool ReadAccessForDispatch(ClientTransitController controller, Player player, int pointId, out string keyId)
        {
            // Route the actual caller through this bridge so a compiled native
            // caller cannot bypass the committed-cost guard via an inlined query.
            keyId = string.Empty; bool result = false;
            if (!BeforeNativeAccess(controller, player, pointId, ref keyId, ref result)) return result;
            return controller.TryGetAccessToLocation(player, pointId, out keyId);
        }

        private static bool BeforeNativeAccess(ClientTransitController __instance, Player __0, int __1, ref string __2, ref bool __result)
        {
            var scope = active;
            if (scope == null || !scope.Published || !ReferenceEquals(scope.Controller, __instance) ||
                !ReferenceEquals(scope.Player, __0) || scope.PointId != __1) return true;
            // This exact dispatch has already committed its entry cost. The
            // original method must not consume a second carried access card.
            log?.LogInfo("Reused committed transit access without selecting another entry key.");
            __2 = string.Empty; __result = true; return false;
        }

        private static bool BeforeTransit(LocalTransitController __instance, TransitPoint __0, Player __4, out Admission __state)
        {
            __state = null;
            var player = __4;
            if (player == null || !player.IsYourPlayer || !SurvivalProfile.Matches(player.ProfileId)) return true;
            IRollable undo = null; IOperationResult operation = null;
            IReadOnlyList<ItemRecord> before = null;
            var scope = new Admission { Controller = __instance, Player = player, PointId = __0?.parameters?.id ?? -1 };
            try
            {
                if (faulted || active != null || __0?.parameters == null || player.Side == EPlayerSide.Savage ||
                    player.HealthController?.IsAlive != true || !Singleton<GameWorld>.Instantiated ||
                    Singleton<GameWorld>.Instance.MainPlayer != player || !Singleton<AbstractGame>.Instantiated ||
                    !(Singleton<AbstractGame>.Instance is LocalGame game) || game.Status != GameStatus.Started ||
                    game.GameWorld != Singleton<GameWorld>.Instance)
                    return Deny("Wait for your current world to finish loading before traveling.");
                var world = game.GameWorld;
                if (!__instance.TryGetLocation(__0.parameters.target, out var location) || location == null ||
                    location.Scene == null || location.Scene == ResourceKey.EmptyResourceKey ||
                    location.SpawnPointParams == null || location.SpawnPointParams.Length == 0 ||
                    !string.Equals(location.Id, __0.parameters.location, StringComparison.OrdinalIgnoreCase))
                    return Deny("This destination is not available in the installed game.");
                if (!__instance.TryGetAccessToLocation(player, scope.PointId, out var keyId))
                    return Deny("Carry and examine the required access keycard before traveling.");
                var controller = player.InventoryController;
                var key = string.IsNullOrEmpty(keyId) ? null : controller.Inventory.Equipment.GetAllItems().SingleOrDefault(item => item.Id == keyId);
                if (string.Equals(location.Id, "laboratory", StringComparison.OrdinalIgnoreCase) && key?.TemplateId.ToString() != LabsCard)
                    return Deny("Carry a Labs access keycard to enter Labs.");
                if (key != null && controller.SearchController.GetObserverItemState(key, key.CurrentAddress) != EObserverItemState.Known)
                    return Deny("Search your carried keycard before traveling.");
                if (!NativeCheckpointProbe.TryCaptureTransitPreflight(world, player))
                    return Deny("Your Survival save is not ready. Try the transit again after saving.");
                if (atomicPrototype?.Value != true)
                    return Deny("Travel is unavailable while Survival transit saving is disabled.");
                if (NativeTransitProbe.HasPendingDeparture(world)) return Deny("A transit is already pending.");
                before = NativeCheckpointProbe.EquipmentOf(player);
                if (key != null)
                {
                    if (!ReferenceEquals(key.Owner, controller) || key.GetAllItems().Count() != 1 || key.StackObjectsCount != 1)
                        return Deny("The entry keycard must be one usable carried item.");
                    var removed = ItemManipulator.Remove(key, controller, false);
                    if (removed.Failed) throw new InvalidOperationException("Native entry-card removal rejected: " + removed.Error);
                    undo = removed.Value; operation = removed.Value;
                }
                var after = NativeCheckpointProbe.EquipmentOf(player);
                var store = NativeCheckpointProbe.OpenStore(player.ProfileId);
                var saved = store.Load();
                if (saved == null) throw new InvalidDataException("The living preflight checkpoint is missing.");
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                string journal = NativeQuestProgress.Capture(player.Profile);
                var questItems = NativeQuestInventoryPrototype.CaptureIfQa(player.Profile);
                Campaign committed = key == null
                    ? store.CommitTransitDeparture(saved.Revision, NativeCheckpointProbe.PositionOf(world, player), NativeCheckpointProbe.HealthOf(player),
                        after, world.GameDateTime?.Calculate().Ticks, now, location.Id, __0.parameters.name,
                        questProgressJson: journal, questItems: questItems)
                    : store.CommitPaidTransitDeparture(saved.Revision, NativeCheckpointProbe.PositionOf(world, player), NativeCheckpointProbe.HealthOf(player),
                        before, after, key.TemplateId.ToString(), key.Id, FlatItemRecords.ReadStack, world.GameDateTime?.Calculate().Ticks, now,
                        location.Id, __0.parameters.name, journal, questItems);
                scope.Published = true;
                NativeTransitProbe.RecordCommittedDeparture(world, player, committed);
                if (operation != null)
                { operation.RaiseEvents(controller, CommandStatus.Begin); operation.RaiseEvents(controller, CommandStatus.Succeed); }
                scope.Location = location; scope.ForceOnline = location.ForceOnlineRaidInPVE;
                location.ForceOnlineRaidInPVE = false;
                active = scope; __state = scope;
                return true;
            }
            catch (Exception error)
            {
                if (!scope.Published)
                {
                    try
                    {
                        undo?.RollBack();
                        if (before != null) NativeInventorySnapshot.VerifyMatch(before, NativeInventorySnapshot.Capture(player.InventoryController.Inventory.Equipment));
                    }
                    catch (Exception rollback) { faulted = true; log?.LogError("Native transit rollback failed: " + rollback.Message); }
                }
                else faulted = true;
                log?.LogWarning("Survival transit admission failed: " + error.Message);
                return Deny(faulted ? "Your save needs to recover. Quit the game, start it again and press Continue Survival." : "Travel could not be saved. Your carried items were restored; try again.");
            }
        }

        private static Exception AfterTransit(Exception __exception, Admission __state)
        {
            if (__state == null) return __exception;
            if (__state.Location != null) __state.Location.ForceOnlineRaidInPVE = __state.ForceOnline;
            if (ReferenceEquals(active, __state)) active = null;
            if (__exception != null && __state.Published)
            { faulted = true; log?.LogError("Transit departure is saved; native dispatch failed. Restart to recover its destination: " + __exception.Message); }
            return __exception;
        }

        private static bool Deny(string reason)
        {
            log?.LogInfo("Survival transit denied: " + reason);
            EFT.Communications.NotificationManager.DisplayMessageNotification(reason);
            return false;
        }

        private sealed class Admission
        {
            internal LocalTransitController Controller;
            internal Player Player;
            internal int PointId;
            internal bool Published, ForceOnline;
            internal JsonType.LocationSettings.Location Location;
        }
    }
}
