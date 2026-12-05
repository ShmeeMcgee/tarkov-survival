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
using UnityEngine;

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

    // Fast travel (Soft edition, Dec 1). From your own base - standing by one of your bedrolls - you can go straight
    // back to any map you have already walked to. It rides the game's own map transit (so the save, your gear and the
    // world clock are handled exactly like a normal crossing), you arrive at your bedroll on that map when you have
    // one, and it costs time: a few seconds of packing up that moving or being hit cancels, and a rest between trips.
    // Labs is never a destination (it stays behind its keycard).
    internal sealed class FastTravel
    {
        internal const string PointName = "Fast travel";
        private const float BaseRadius = 8f, PackSeconds = 4f;
        private readonly ConfigEntry<KeyCode> key;
        private readonly ConfigEntry<bool> enabled;
        private readonly ConfigEntry<int> restMinutes;
        private readonly ManualLogSource log;
        private EFT.InputSystem.InputTree tree;
        private NativeTraderShopInput input;
        private GameWorld openWorld;
        private Player openActor;
        private List<Row> rows = new List<Row>();
        private Vector2 scroll;
        private Row leaving;
        private float leaveAt, leaveHealth;
        private Vector3 leaveFrom;
        private GUIStyle rowStyle, titleStyle, noteStyle, countStyle, promptStyle;
        internal bool IsOpen => input != null;
        internal static int Trips;            // QA
        internal static string LastRefusal;   // QA

        private sealed class Row { public string Map, Title, Detail; }

        internal FastTravel(ConfigFile config, ManualLogSource logger)
        {
            log = logger;
            key = config.Bind("Controls", "FastTravel", KeyCode.F5, "Soft edition: open fast travel while standing by one of your bedrolls.");
            enabled = config.Bind("FastTravel", "Enabled", true, "Soft edition only: fast travel from your base to maps you have already visited.");
            restMinutes = config.Bind("FastTravel", "RestMinutes", 10, "Minutes you must wait between two fast travels (0 = no wait).");
            sleepKey = config.Bind("Controls", "SleepUntilMorning", KeyCode.None, "Soft edition: optional key to sleep until morning by one of your bedrolls at night. Without a key, use the button in the fast travel window.");
            sleepEnabled = config.Bind("Sleep", "Enabled", true, "Soft edition only: sleep at your bedroll at night (21:00 - 05:00) and wake at 07:00.");
        }

        // Sleep (Soft edition, Dec 2): by one of your bedrolls at night, lie down for a few seconds (moving or being hit
        // cancels), the screen goes dark and the world clock is set to 07:00 - the same clock call the save uses.
        private const float LieDownSeconds = 5f;
        private readonly ConfigEntry<KeyCode> sleepKey;
        private readonly ConfigEntry<bool> sleepEnabled;
        private bool canSleep; private string travelNote;
        private bool sleeping; private float sleepAt, sleepHealth, wokeAt = -100f; private Vector3 sleepFrom;
        internal static int Nights;   // QA
        private static bool IsNight(GameWorld world, out DateTime now)
        {
            now = world.GameDateTime != null ? world.GameDateTime.Calculate() : DateTime.MinValue;
            return world.GameDateTime != null && (now.Hour >= 21 || now.Hour < 5);
        }

        internal string CheckSleep(GameWorld world, Player player)
        {
            if (!sleepEnabled.Value) return "Sleeping is switched off in the mod's settings.";
            if (!SurvivalProfile.IsSoft) return "Sleeping through the night belongs to the Soft edition.";
            if (leaving != null || NativeTransitAccess.RequiresRecovery || NativeTransitProbe.HasPendingDeparture(world)) return "A trip is already under way.";
            var here = Bedrolls(player.ProfileId).Where(bed => SameMap(bed.Position.Map, world.LocationId)).ToList();
            if (here.Count == 0) return "You sleep at your base. Place a bedroll on this map first.";
            float nearest = here.Min(bed => Vector3.Distance(new Vector3(bed.Position.X, bed.Position.Y, bed.Position.Z), player.Position));
            if (nearest > BaseRadius) return "You sleep at your base: stand by one of your bedrolls (" + Mathf.RoundToInt(nearest) + " m away).";
            if (!IsNight(world, out var now)) return "It is " + now.ToString("HH:mm") + ". You can only sleep at night (21:00 - 05:00).";
            return null;
        }

        internal void BeginSleep(Player player)
        {
            Close();
            sleeping = true; sleepAt = Time.realtimeSinceStartup + LieDownSeconds; sleepFrom = player.Position; sleepHealth = Health(player);
            SurvivalFeedback.Report("Lying down. Hold still.");
        }

        private void Wake(GameWorld world, Player player)
        {
            try
            {
                string refusal = CheckSleep(world, player);
                if (refusal != null) { SurvivalFeedback.Report(refusal); return; }
                var now = world.GameDateTime.Calculate();
                var morning = new DateTime(now.Year, now.Month, now.Day, 7, 0, 0, DateTimeKind.Utc);
                if (now.Hour >= 21) morning = morning.AddDays(1);
                world.GameDateTime.ResetForce(morning);
                wokeAt = Time.realtimeSinceStartup; Nights++;
                log.LogInfo("Slept at the bedroll on " + world.LocationId + ": " + now.ToString("HH:mm") + " -> 07:00.");
                SurvivalFeedback.Report("You slept until morning. It is 07:00.");
            }
            catch (Exception error)
            {
                log.LogWarning("Sleep failed: " + error.Message);
                SurvivalFeedback.Report("You could not sleep just now. Nothing was lost; try again.");
            }
        }

        private static string RestFile(string profileId) =>
            Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "fast-travel-" + profileId + ".txt");

        private int RestLeftSeconds(string profileId)
        {
            try
            {
                int wait = Math.Max(0, restMinutes.Value) * 60;
                if (wait == 0 || !File.Exists(RestFile(profileId))) return 0;
                long last = long.Parse(File.ReadAllText(RestFile(profileId)).Trim());
                return (int)Math.Max(0, last + wait - DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            }
            catch { return 0; }
        }

        private static float Health(Player player)
        {
            float total = 0;
            foreach (EBodyPart part in new[] { EBodyPart.Head, EBodyPart.Chest, EBodyPart.Stomach, EBodyPart.LeftArm, EBodyPart.RightArm, EBodyPart.LeftLeg, EBodyPart.RightLeg })
                total += player.HealthController.GetBodyPartHealth(part, false).Current;
            return total;
        }

        private static IReadOnlyList<Building> Bedrolls(string profileId) =>
            new BaseMarkerStore(Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "base-markers"), profileId).LoadBedrolls();

        private static bool SameMap(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        // Why fast travel is not possible right now (null = it is), and the destinations when it is.
        internal string Check(GameWorld world, Player player, out List<(string Map, string Title, string Detail)> destinations)
        {
            destinations = new List<(string, string, string)>();
            if (!enabled.Value) return "Fast travel is switched off in the mod's settings.";
            if (!SurvivalProfile.IsSoft) return "Fast travel belongs to the Soft edition.";
            if (NativeTransitAccess.RequiresRecovery || NativeTransitProbe.HasPendingDeparture(world)) return "A trip is already under way.";
            var beds = Bedrolls(player.ProfileId);
            var here = beds.Where(bed => SameMap(bed.Position.Map, world.LocationId)).ToList();
            if (here.Count == 0) return "Fast travel starts at your base. Place a bedroll on this map first.";
            float nearest = here.Min(bed => Vector3.Distance(new Vector3(bed.Position.X, bed.Position.Y, bed.Position.Z), player.Position));
            if (nearest > BaseRadius) return "Fast travel starts at your base: stand by one of your bedrolls (" + Mathf.RoundToInt(nearest) + " m away).";
            int rest = RestLeftSeconds(player.ProfileId);
            if (rest > 0) return "You are still worn out from the last trip. Rest another " + (rest >= 90 ? Mathf.CeilToInt(rest / 60f) + " min." : rest + " s.");
            var saved = NativeCheckpointProbe.OpenStore(player.ProfileId).Load();
            if (saved?.Maps == null) return "Your Survival save is not ready yet.";
            foreach (string map in saved.Maps.Keys.OrderBy(name => NativeTraderRoster.MapName(name), StringComparer.OrdinalIgnoreCase))
            {
                if (SameMap(map, world.LocationId) || SameMap(map, "laboratory") || SameMap(map, "hideout")) continue;
                var bed = beds.FirstOrDefault(candidate => SameMap(candidate.Position.Map, map));
                destinations.Add((map, NativeTraderRoster.MapName(map), bed != null
                    ? "You wake at your bedroll" + (string.IsNullOrWhiteSpace(bed.Name) ? "" : " \"" + bed.Name + "\"") + "."
                    : "No bedroll there: you arrive where the road brings you in."));
            }
            if (destinations.Count == 0) return "You have not walked to another map yet. Fast travel only goes where you have already been.";
            return null;
        }

        internal void Update(GameWorld world, Player player)
        {
            bool usable = world != null && player != null && player.IsYourPlayer && player.HealthController?.IsAlive == true &&
                player.Side != EPlayerSide.Savage && SurvivalProfile.Matches(player.ProfileId) && !string.IsNullOrEmpty(world.LocationId) && world.LocationId != "hideout";
            if (!usable) { Close(); leaving = null; sleeping = false; return; }
            if (sleeping)
            {
                if (Vector3.Distance(player.Position, sleepFrom) > 1.5f) { sleeping = false; SurvivalFeedback.Report("You got up: you moved."); return; }
                if (Health(player) < sleepHealth - .5f) { sleeping = false; SurvivalFeedback.Report("You woke with a start: you are losing health."); return; }   // a hit or a bleed
                if (Time.realtimeSinceStartup >= sleepAt) { sleeping = false; Wake(world, player); }
                return;
            }
            if (leaving != null)
            {
                if (Vector3.Distance(player.Position, leaveFrom) > 1.5f) { leaving = null; SurvivalFeedback.Report("Fast travel cancelled: you moved."); return; }
                if (Health(player) < leaveHealth - .5f) { leaving = null; SurvivalFeedback.Report("Fast travel cancelled: you are losing health."); return; }   // a hit or a bleed
                if (Time.realtimeSinceStartup >= leaveAt) { var row = leaving; leaving = null; Go(world, player, row.Map, row.Title); }
                return;
            }
            if (IsOpen)
            {
                if (!ReferenceEquals(openWorld, world) || !ReferenceEquals(openActor, player) || Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(key.Value)) Close();
                return;
            }
            TrackBase(world, player);
            if (sleepKey.Value != KeyCode.None && Input.GetKeyDown(sleepKey.Value) && Cursor.lockState == CursorLockMode.Locked)
            {
                string no;
                try { no = CheckSleep(world, player); } catch (Exception error) { log.LogWarning("Sleep check failed: " + error.Message); no = "You cannot sleep right now."; }
                LastRefusal = no;
                if (no != null) SurvivalFeedback.Report(no); else BeginSleep(player);
                return;
            }
            if (key.Value == KeyCode.None || !Input.GetKeyDown(key.Value) || Cursor.lockState != CursorLockMode.Locked) return;
            string refusal;
            List<(string Map, string Title, string Detail)> destinations;
            try { refusal = Check(world, player, out destinations); }
            catch (Exception error) { log.LogWarning("Fast travel check failed: " + error.Message); refusal = "Fast travel is not available right now."; destinations = null; }
            LastRefusal = refusal;
            // At night the same window offers sleep, even when there is nowhere to travel to yet.
            try { canSleep = CheckSleep(world, player) == null; } catch { canSleep = false; }
            if (refusal != null && !canSleep) { SurvivalFeedback.Report(refusal); return; }
            travelNote = refusal; if (refusal != null) destinations = null;
            // Maps where a bedroll waits come first and are marked: those are the trips that land you at home.
            rows = (destinations ?? new List<(string Map, string Title, string Detail)>()).Select(item => new Row { Map = item.Map, Title = item.Title, Detail = item.Detail })
                .OrderBy(row => row.Detail.StartsWith("You wake", StringComparison.Ordinal) ? 0 : 1).ToList();
            tree = GameObject.Find("___Input")?.GetComponent<EFT.InputSystem.InputTree>();
            if (tree == null) return;
            input = new GameObject("Survival Fast Travel Input").AddComponent<NativeTraderShopInput>();
            input.Blocking = true; tree.Add(input);
            openWorld = world; openActor = player; scroll = Vector2.zero;
            SurvivalFeedback.Sound(EFT.UI.EUISoundType.MenuInspectorWindowOpen);
        }

        // Walking up to one of your bedrolls shows, for a few seconds, that this is a place you can leave from.
        private float nextBaseCheck, promptUntil; private bool atBase; private List<Vector3> bedCache; private float nextBedRead; private string bedMap;
        private List<string> bedNames; private string baseName; private bool nightAtBase;
        private void TrackBase(GameWorld world, Player player)
        {
            if (!enabled.Value || !SurvivalProfile.IsSoft || Time.realtimeSinceStartup < nextBaseCheck) return;
            nextBaseCheck = Time.realtimeSinceStartup + 1f;
            try
            {
                if (bedCache == null || bedMap != world.LocationId || Time.realtimeSinceStartup >= nextBedRead)
                {
                    nextBedRead = Time.realtimeSinceStartup + 8f; bedMap = world.LocationId;
                    var here = Bedrolls(player.ProfileId).Where(bed => SameMap(bed.Position.Map, world.LocationId)).ToList();
                    bedCache = here.Select(bed => new Vector3(bed.Position.X, bed.Position.Y, bed.Position.Z)).ToList();
                    bedNames = here.Select(bed => bed.Name).ToList();
                }
                int nearest = -1; float best = BaseRadius;
                for (int index = 0; index < bedCache.Count; index++)
                {
                    float away = Vector3.Distance(bedCache[index], player.Position);
                    if (away <= best) { best = away; nearest = index; }
                }
                bool near = nearest >= 0;
                if (near) baseName = string.IsNullOrWhiteSpace(bedNames[nearest]) ? null : bedNames[nearest];
                if (near && !atBase) promptUntil = Time.realtimeSinceStartup + 7f;
                atBase = near;
                nightAtBase = near && sleepEnabled.Value && IsNight(world, out _);
            }
            catch { atBase = false; }
        }

        internal void Close()
        {
            if (input == null) return;
            input.Blocking = false;
            if (tree != null) tree.Remove(input);
            UnityEngine.Object.Destroy(input.gameObject);
            input = null; tree = null; openWorld = null; openActor = null;
        }

        // Starts the packing-up countdown for a destination (the window's buttons, and QA).
        internal void Begin(Player player, string map, string title)
        {
            Close();
            leaving = new Row { Map = map, Title = title };
            leaveAt = Time.realtimeSinceStartup + PackSeconds; leaveFrom = player.Position; leaveHealth = Health(player);
            SurvivalFeedback.Report("Packing up for " + title + ". Hold still.");
        }

        private void Go(GameWorld world, Player player, string map, string title)
        {
            try
            {
                var again = Check(world, player, out var destinations);
                if (again != null || !destinations.Any(item => SameMap(item.Map, map))) { SurvivalFeedback.Report(again ?? "That map is not a destination any more."); return; }
                if (!TransitController.Exist<LocalTransitController>(out var controller) || controller == null)
                { SurvivalFeedback.Report("This map has no road out right now. Try again in a moment."); return; }
                var locations = Singleton<ClientApplication<IEftSession>>.Instance.GetClientBackEndSession().LocationSettings.locations;
                var destination = locations.FirstOrDefault(pair => pair.Value != null && SameMap(pair.Value.Id, map));
                if (destination.Value == null) { SurvivalFeedback.Report("That map is not available in the installed game."); return; }
                var points = AccessTools.Field(typeof(TransitController), "pointsById").GetValue(controller) as System.Collections.IDictionary;
                TransitPoint road = null;
                if (points != null)
                    foreach (var value in points.Values)
                        if (value is TransitPoint candidate && candidate.parameters != null &&
                            controller.TryGetAccessToLocation(player, candidate.parameters.id, out string needed) && string.IsNullOrEmpty(needed))
                        { road = candidate; break; }
                if (road == null) { SurvivalFeedback.Report("Every road out of this map is locked. Fast travel needs an open one."); return; }
                // The game's own transit, pointed at the chosen map: the road's parameters are swapped for this one call.
                var original = road.parameters;
                road.parameters = new JsonType.LocationSettings.Location.TransitParameters
                {
                    id = original.id, active = true, name = PointName, description = original.description, conditions = original.conditions,
                    activateAfterSec = 0, time = original.time, target = destination.Key, location = destination.Value.Id,
                    events = false, hideIfNoKey = false, eventsEnable = original.eventsEnable
                };
                try
                {
                    var travellers = AccessTools.Field(typeof(TransitController), "transitPlayers").GetValue(controller) as Dictionary<string, int>;
                    if (travellers != null && !travellers.ContainsKey(player.ProfileId)) travellers[player.ProfileId] = player.Id;
                    controller.Transit(road, 1, Guid.NewGuid().ToString("N"),
                        new Dictionary<string, ProfileKey> { [player.ProfileId] = new ProfileKey { _id = player.ProfileId, keyId = string.Empty, isSolo = true } }, player);
                }
                finally { road.parameters = original; }
                if (!NativeTransitProbe.HasPendingDeparture(world)) return;   // the save layer refused and said why
                Directory.CreateDirectory(Path.GetDirectoryName(RestFile(player.ProfileId)));
                File.WriteAllText(RestFile(player.ProfileId), DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString());
                Trips++;
                log.LogInfo("Fast travel from " + world.LocationId + " to " + destination.Value.Id + " started.");
            }
            catch (Exception error)
            {
                log.LogWarning("Fast travel failed: " + error);
                SurvivalFeedback.Report("Fast travel did not start. Nothing was lost; try again.");
            }
        }

        // On arrival from a fast travel: wake at your bedroll on this map when its ground is there to stand on.
        internal static void ArriveAtBedroll(GameWorld world, Player player, ManualLogSource logger)
        {
            try
            {
                var bed = Bedrolls(player.ProfileId).FirstOrDefault(candidate => SameMap(candidate.Position.Map, world.LocationId));
                if (bed == null) return;
                var entry = player.Position;
                var terrain = RaidArrivalTerrain.WithSavedPlacements(world.LocationId, player.ProfileId, player.gameObject.transform);
                if (!ArrivalResolver.TryResolve(terrain, bed.Position, null, out var spot)) { logger?.LogInfo("Fast travel: no clear spot by the bedroll yet; arriving at the map entry."); return; }
                player.Move(Vector2.zero);
                player.Teleport(new Vector3(spot.X, spot.Y, spot.Z), false);
                if (!terrain.VerifyStanding(NativeCheckpointProbe.PositionOf(world, player)))
                {
                    player.Teleport(entry, false);
                    logger?.LogInfo("Fast travel: the bedroll's ground was not ready; arriving at the map entry.");
                    return;
                }
                logger?.LogInfo($"Fast travel: arrived at the bedroll on {world.LocationId} ({spot.X:F1}, {spot.Y:F1}, {spot.Z:F1}).");
                SurvivalFeedback.Report("You wake at your bedroll on " + NativeTraderRoster.MapName(world.LocationId) + ".");
            }
            catch (Exception error) { logger?.LogWarning("Fast travel bedroll arrival skipped: " + error.Message); }
        }

        internal void Draw()
        {
            // Sleep: the screen darkens while you lie down, stays black for a moment and clears after waking.
            if (Event.current.type == EventType.Repaint)
            {
                float dark = sleeping ? Mathf.Clamp01(1f - (sleepAt - Time.realtimeSinceStartup) / LieDownSeconds * 1.15f)
                    : 1f - Mathf.Clamp01((Time.realtimeSinceStartup - wokeAt - .8f) / 2.2f);
                if (dark > .001f)
                {
                    var was = GUI.color; int layer = GUI.depth; GUI.depth = -900;
                    GUI.color = new Color(0f, 0f, 0f, dark); GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
                    GUI.color = was; GUI.depth = layer;
                }
                if (sleeping)
                {
                    if (countStyle == null) countStyle = new GUIStyle(SurvivalSkin.Notice) { fontSize = 17, alignment = TextAnchor.MiddleCenter };
                    int left = Mathf.Max(1, Mathf.CeilToInt(sleepAt - Time.realtimeSinceStartup));
                    GUI.Box(new Rect((Screen.width - 560) * .5f, Screen.height * .5f + 90, 560, 36), "Lying down  ·  " + left + " s  ·  move to cancel", countStyle);
                }
            }
            if (leaving != null && Event.current.type == EventType.Repaint)
            {
                if (countStyle == null) countStyle = new GUIStyle(SurvivalSkin.Notice) { fontSize = 17, alignment = TextAnchor.MiddleCenter };
                int left = Mathf.Max(1, Mathf.CeilToInt(leaveAt - Time.realtimeSinceStartup));
                GUI.Box(new Rect((Screen.width - 560) * .5f, Screen.height * .5f + 90, 560, 36), "Packing up for " + leaving.Title + " · " + left + " s · move to cancel", countStyle);
            }
            if (!IsOpen && leaving == null && !sleeping && atBase && Time.realtimeSinceStartup < promptUntil && Cursor.lockState == CursorLockMode.Locked && Event.current.type == EventType.Repaint)
            {
                if (promptStyle == null) { promptStyle = new GUIStyle(SurvivalSkin.Notice) { fontSize = 14, alignment = TextAnchor.MiddleCenter }; promptStyle.normal.textColor = SurvivalSkin.DimText; }
                var before = GUI.color; GUI.color = new Color(1f, 1f, 1f, Mathf.Clamp01((promptUntil - Time.realtimeSinceStartup) / .8f));
                float pw = nightAtBase ? 640 : 460;
                GUI.Box(new Rect((Screen.width - pw) * .5f, Screen.height - 150, pw, 28), (baseName != null ? baseName + "  ·  your base  ·  " : "Your base  ·  ") + KeyLabel.Of(key) + ": fast travel" +
                    (nightAtBase ? " or sleep until morning" : ""), promptStyle);
                GUI.color = before;
            }
            if (!IsOpen) return;
            if (rowStyle == null)
            {
                rowStyle = new GUIStyle(GUI.skin.button) { fontSize = 18, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(16, 12, 6, 6), richText = false };
                titleStyle = new GUIStyle(SurvivalSkin.Header) { fontSize = 20 };
                noteStyle = new GUIStyle(GUI.skin.label) { fontSize = 15, wordWrap = true };
            }
            float width = Mathf.Min(640, Screen.width - 32), height = Mathf.Min(170 + rows.Count * 78 + 70, Screen.height - 60);
            var bounds = new Rect((Screen.width - width) * .5f, (Screen.height - height) * .5f, width, height);
            int depth = GUI.depth; var tint = GUI.color;
            GUI.depth = -1000;
            GUI.color = new Color(.055f, .06f, .055f, 1f); GUI.DrawTexture(bounds, Texture2D.whiteTexture); GUI.color = tint;
            try
            {
                GUI.ModalWindow(0x53465456, bounds, id =>
                {
                    GUI.Label(new Rect(24, 34, width - 48, 30), "WHERE TO?", titleStyle);
                    GUI.Label(new Rect(24, 68, width - 48, 62), travelNote ?? "From your base you can go back to any map you have already walked to. You take what you carry. Afterwards you rest " +
                        Math.Max(0, restMinutes.Value) + " minutes before the next trip.", noteStyle);
                    scroll = GUI.BeginScrollView(new Rect(16, 136, width - 32, height - 136 - 62), scroll, new Rect(0, 0, width - 56, rows.Count * 78));
                    try
                    {
                        for (int index = 0; index < rows.Count; index++)
                        {
                            var row = rows[index];
                            bool home = row.Detail.StartsWith("You wake", StringComparison.Ordinal);
                            var plain = GUI.contentColor; if (home) GUI.contentColor = SurvivalSkin.Gold;
                            bool go = GUI.Button(new Rect(8, index * 78, width - 72, 44), home ? row.Title + "   -   your base" : row.Title, rowStyle);
                            GUI.Label(new Rect(26, index * 78 + 46, width - 96, 24), row.Detail, noteStyle);
                            GUI.contentColor = plain;
                            if (go) { var actor = openActor; Begin(actor, row.Map, row.Title); return; }
                        }
                    }
                    finally { GUI.EndScrollView(); }
                    if (canSleep)
                    {
                        var plainText = GUI.contentColor; GUI.contentColor = SurvivalSkin.Gold;
                        bool rest = GUI.Button(new Rect(width * .5f - 250, height - 50, 280, 36), "Sleep until morning (07:00)");
                        GUI.contentColor = plainText;
                        if (rest) { var sleeper = openActor; BeginSleep(sleeper); return; }
                        if (GUI.Button(new Rect(width * .5f + 50, height - 50, 200, 36), "Stay here")) Close();
                    }
                    else if (GUI.Button(new Rect(width * .5f - 100, height - 50, 200, 36), "Stay here")) Close();
                }, "Fast travel");
            }
            finally { GUI.depth = depth; GUI.color = tint; }
        }
    }
}
