using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;

namespace TarkovSurvival.Client
{
    [BepInPlugin("com.shmees.tarkovsurvival.world", "Shmees-TarkovSurvivalWorld", "0.9.9")]
    [BepInDependency("com.SPT.core", "4.1.6")]
    public sealed class NativeStorageProbe : BaseUnityPlugin, ISurvivalStoragePlacement, ISurvivalStorageRemoval, ISurvivalWorkbench
    {
        private ConfigEntry<KeyCode> checkKey;
        private ConfigEntry<KeyCode> crateKey;
        private ConfigEntry<KeyCode> craftKey;
        private ConfigEntry<bool> testMoveRollback;
        private ConfigEntry<bool> testDurableStorageMoves;
        private ConfigEntry<bool> persistentStorage;
        private readonly List<NativeStorageContainer> placed = new List<NativeStorageContainer>();
        private NativeStorageContainer crate;
        private NativeStorageContainer testedBox;
        private GameWorld crateWorld;
        private GameWorld loadedWorld;
        private string loadedProfile;
        private Harmony harmony;
        private bool watchesMoves;
        private NativeCheckpointProbe checkpoint;
        private NativeScavReplenishmentPrototype scavPrototype;
        private BaseRaid baseRaid; private SupplyDrop supplyDrop; private Generator generator; private Salvage salvage;
        private NativeLootRestock lootRestock;
        private NativeBossSchedule bossSchedule;
        private NativeContinue continueMenu;
        private NativeWorldTraderTasks worldTasks;
        private NativeWorkbench workbench;
        private NativeQuestObjectiveBridge objectiveBridge;
        public bool RequestWorkbenchPlacement(object actor) => workbench?.RequestPlacement(actor)==true;
        public string WorkbenchPlacementProblem(object actor) => workbench==null ? "The workbench is not available right now." : workbench.PlacementProblem(actor);
        public string StoragePlacementProblem(object actor)
        {
            var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            var player = actor as Player;
            if (player == null || world?.MainPlayer != player) return "The storage box is not available right now.";
            return NativeStorageContainer.TryPlacement(world, RaidAim.CameraFor(player), out _, out string reason) ? null : reason;
        }
        // Picking an empty storage box back up (Dec 2). The box must be empty, so nothing in it can be lost; the
        // campaign record goes first (it re-checks that the box is empty), then the placement and its wood refund.
        internal static int StorageRemoved;   // QA counter
        private NativeStorageContainer BoxFor(object actor, object collider, out Player player, out GameWorld world, out string problem)
        {
            world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            player = actor as Player; problem = null;
            var target = (collider as Component)?.gameObject ?? collider as GameObject;
            var box = target == null ? null : placed.FirstOrDefault(candidate => candidate.Owns(target));
            if (box == null) { problem = "That storage box cannot be picked up."; return null; }
            if (player == null || world?.MainPlayer != player || !SurvivalProfile.Matches(player.ProfileId))
            { problem = "The storage box is not available right now."; return null; }
            if (!NativeCheckpointRestore.CanCheckpoint(world)) { problem = "Wait until the game can save, then try again."; return null; }
            int held = FlatItemRecords.Read(NativeInventorySnapshot.Capture(box.Root)).Count - 1;
            if (held > 0) { problem = "Empty the storage box first (" + held + (held == 1 ? " item" : " items") + " inside)."; return null; }
            return box;
        }

        public string StorageRemovalProblem(object actor, object collider)
        {
            try { BoxFor(actor, collider, out _, out _, out string problem); return problem; }
            catch (Exception) { return "That storage box cannot be picked up right now."; }
        }

        public string RemoveStorage(object actor, object collider)
        {
            try
            {
                var box = BoxFor(actor, collider, out var player, out var world, out string problem);
                if (box == null) return problem;
                string id = box.Root.Id.ToString(), map = world.LocationId;
                var campaign = NativeCheckpointProbe.OpenStore(player.ProfileId);
                var current = campaign.Load();
                if (current != null) campaign.CommitStorageRemoval(current.Revision, id, map);
                var rules = Rules.Load(Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "survival.json"));
                if (!Store(player).TryDemolish("storage", id, map, rules, 1f, out int wood, out string reason))
                    return reason;
                var at = box.Centre;
                placed.Remove(box);
                box.Remove();
                StorageRemoved++;
                SurvivalFeedback.WoodFall(at);
                Logger.LogInfo($"Picked up an empty storage box on {map}. Wood: {wood}.");
                return "Storage box picked up. Wood: " + wood + ".";
            }
            catch (Exception error)
            {
                Logger.LogWarning("Could not pick up a storage box: " + error.Message);
                return "The storage box could not be picked up. See the log.";
            }
        }

        private float nextWorldTaskWarning;
        private Player placementRequester;
        private float placementRequestUntil;
        private string placementStatus;
        private float placementStatusUntil;

        public bool RequestStoragePlacement(object actor)
        {
            var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            var player = actor as Player;
            if (player != null && SurvivalProfile.Matches(player.ProfileId) && world != null && !Rules.AllowsBuilding(world.LocationId))
            { ShowPlacementStatus(Rules.BuildingMapMessage); return false; }
            if (player == null || world?.MainPlayer != player || !player.IsYourPlayer ||
                player.HealthController?.IsAlive != true || player.Side == EPlayerSide.Savage ||
                !SurvivalProfile.Matches(player.ProfileId) || !NativeCheckpointRestore.CanCheckpoint(world) ||
                (placementRequester != null && Time.realtimeSinceStartup <= placementRequestUntil))
                return false;
            placementRequester = player;
            placementRequestUntil = Time.realtimeSinceStartup + 3f;
            return true;
        }

        // Controls moved off the numpad (Nov 25: playable without a numpad). A saved value that is still the
        // old numpad default moves to the new default; a key the player chose themselves is kept.
        internal static BepInEx.Configuration.ConfigEntry<KeyCode> OffNumpad(BepInEx.Configuration.ConfigEntry<KeyCode> entry, KeyCode oldDefault)
        {
            if (entry != null && entry.Value == oldDefault) entry.Value = (KeyCode)entry.DefaultValue;
            return entry;
        }

        private void Awake()
        {
            checkKey = OffNumpad(Config.Bind("Controls", "InteractWithStorage", KeyCode.F7,
                "Open your storage box when you are within three metres of it."), KeyCode.Keypad8);
            crateKey = OffNumpad(Config.Bind("Probe", "RegistrationKey", KeyCode.None,
                "Developer test only (unbound by default): create or remove a locked test crate on nearby ground."), KeyCode.F5);
            craftKey = OffNumpad(Config.Bind("Controls", "PlaceStorage", KeyCode.F8,
                "Place a storage box (12x25) on clear, level ground."), KeyCode.Keypad7);
            persistentStorage = Config.Bind("Storage", "EnablePersistentStorage", true,
                "Your base storage boxes keep their contents between sessions.");
            testMoveRollback = Config.Bind("Probe", "TestMoveRollback", false,
                "Developer test only - leave off.");
            testDurableStorageMoves = Config.Bind("Probe", "TestDurableStorageMoves", false,
                "Developer test only - leave off.");
            checkpoint = new NativeCheckpointProbe(Config, Logger);
            RealTraderLooks.Start(Config, Logger);
            NativeSecurePouch.Configure(Config);
            scavPrototype = new NativeScavReplenishmentPrototype(Config, Logger, checkpoint);
            baseRaid = new BaseRaid(Config, Logger); supplyDrop = new SupplyDrop(Config, Logger);
            lootRestock = new NativeLootRestock(Config, Logger);
            bossSchedule = new NativeBossSchedule(Logger);
            continueMenu = new NativeContinue(Logger);
            harmony = new Harmony("com.shmees.tarkovsurvival.world");
            workbench = new NativeWorkbench(Config,checkpoint,Logger,harmony);
            generator = new Generator(Config, checkpoint, Logger); salvage = new Salvage(Config, checkpoint, Logger, harmony); TraderStanding.Bind(Config, Logger);
            objectiveBridge = new NativeQuestObjectiveBridge(Config, Logger);
            NativeQuestPickupCheckpoint.Attach(harmony, checkpoint, Logger);
            NativeTransitAccess.Attach(Config, harmony, Logger);
            fastTravel = new FastTravel(Config, Logger);
            NativeProgressBoundary.Attach(harmony, Logger);
            try { worldTasks = new NativeWorldTraderTasks(Config, Logger, checkpoint, harmony); }
            catch (Exception error) { Logger.LogWarning("World task contacts are unavailable: " + error.Message); }
            watchesMoves = AttachMoveObserver(nameof(ItemManipulator.Move), nameof(NativeMoveProbe.BeforeMove),
                nameof(NativeMoveProbe.AfterMove), typeof(Item), typeof(ItemAddress), typeof(ItemController), typeof(bool));
            watchesMoves |= AttachMoveObserver(nameof(ItemManipulator.SplitExact), nameof(NativeMoveProbe.BeforeSplit),
                nameof(NativeMoveProbe.AfterSplit), typeof(Item), typeof(int), typeof(ItemAddress), typeof(ItemController),
                typeof(IDatabaseIdGenerator), typeof(bool));
            watchesMoves |= AttachMoveObserver(nameof(ItemManipulator.Merge), nameof(NativeMoveProbe.BeforeMerge),
                nameof(NativeMoveProbe.AfterMerge), typeof(Item), typeof(Item), typeof(ItemController), typeof(bool));
            watchesMoves |= AttachMoveObserver(nameof(ItemManipulator.TransferMax), nameof(NativeMoveProbe.BeforeTransfer),
                nameof(NativeMoveProbe.AfterTransfer), typeof(Item), typeof(Item), typeof(int), typeof(ItemController), typeof(bool));
            if (watchesMoves)
            {
                try
                {
                    var transaction = AccessTools.DeclaredMethod(typeof(ItemController), nameof(ItemController.RunNetworkTransaction),
                        new[] { typeof(IOperationResult), typeof(Callback) });
                    if (transaction == null)
                        throw new MissingMethodException(typeof(ItemController).FullName, nameof(ItemController.RunNetworkTransaction));
                    harmony.Patch(transaction, prefix: new HarmonyMethod(typeof(NativeMoveProbe), nameof(NativeMoveProbe.BeforeRunTransaction)));
                }
                catch (Exception error)
                {
                    Logger.LogWarning("The native move completion observer could not attach: " + error.Message);
                }
            }
            try
            {
                NativeTransitProbe.Attach(harmony, Logger);
            }
            catch (Exception error)
            {
                Logger.LogWarning("The native transit observer could not attach: " + error.Message);
            }
            try
            {
                NativeCheckpointRestore.Attach(harmony, Config, Logger);
            }
            catch (Exception error)
            {
                Logger.LogWarning("The native checkpoint restore hook could not attach: " + error.Message);
            }
            try
            {
                checkpoint.AttachDeathObserver(harmony);
            }
            catch (Exception error)
            {
                Logger.LogWarning("The death checkpoint hook could not attach: " + error.Message);
            }
            try
            {
                checkpoint.AttachDurableMoves(harmony);
            }
            catch (Exception error)
            {
                Logger.LogWarning("A durable native move hook could not attach: " + error.Message);
            }
            try
            {
                continueMenu.AttachHomeReturn(harmony);
            }
            catch (Exception error)
            {
                Logger.LogWarning("The cross-map respawn hook could not attach: " + error.Message);
            }
            Logger.LogInfo($"Native storage probe ready. Aim at a container in an offline raid and press {checkKey.Value}.");
        }

        private bool AttachMoveObserver(string method, string before, string after, params Type[] signature)
        {
            try
            {
                var target = AccessTools.DeclaredMethod(typeof(ItemManipulator), method, signature);
                if (target == null)
                    throw new MissingMethodException(typeof(ItemManipulator).FullName, method);
                harmony.Patch(target, prefix: new HarmonyMethod(typeof(NativeMoveProbe), before),
                    postfix: new HarmonyMethod(typeof(NativeMoveProbe), after));
                return true;
            }
            catch (Exception error)
            {
                Logger.LogWarning($"The native {method} observer could not attach: {error.Message}");
                return false;
            }
        }

        private void Update()
        {
            try { worldTasks?.PrepareTemplate(); worldTasks?.Update(); }
            catch (Exception error) { ReportWorldTaskIssue(error); }
            continueMenu?.Update();
            try { workbench?.Update(); }
            catch(Exception error) { ReportWorldTaskIssue(error); }
            try { objectiveBridge?.Update(); }
            catch(Exception error) { ReportWorldTaskIssue(error); }
            var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            try { fastTravel?.Update(world, world?.MainPlayer); } catch (Exception error) { ReportWorldTaskIssue(error); }
            try { NativeSecurePouch.EnsureStarter(world, world?.MainPlayer, checkpoint, Logger); }
            catch (Exception error) { ReportWorldTaskIssue(error); }
            try { SoftDeathKit.Log = Logger; SoftDeathKit.Tick(); SeasonSync.Tick(Logger); } catch (Exception error) { ReportWorldTaskIssue(error); }
            NativeMoveProbe.ClearOutside(world);
            if (crate != null && !ReferenceEquals(crateWorld, world))
                RemoveCrate();
            if (!ReferenceEquals(loadedWorld, world))
                UnloadStorage();
            bool check = Input.GetKeyDown(checkKey.Value);
            bool toggleCrate = Input.GetKeyDown(crateKey.Value);
            bool craft = Input.GetKeyDown(craftKey.Value);
            var player = world?.MainPlayer;
            scavPrototype?.Tick(world, player);
            baseRaid?.Tick(world, player); supplyDrop?.Tick(world, player); generator?.Tick(world, player); salvage?.Tick(world, player);
            lootRestock?.Tick(world, player);
            bossSchedule?.Tick(world, player);
            SurvivalMaterials.Tick(Logger);
            if (player == null || string.IsNullOrEmpty(world.LocationId) || world.LocationId == "hideout" ||
                !player.IsYourPlayer || player.Side == EPlayerSide.Savage || player.HealthController?.IsAlive != true ||
                !Singleton<ItemFactory>.Instantiated || !SurvivalProfile.Matches(player.ProfileId))
            {
                placementRequester = null;
                CloseTestBox();
                return;
            }

            if (loadedWorld == null || loadedProfile != player.ProfileId)
                LoadStorage(world, player);
            if (placementRequester != player || Time.realtimeSinceStartup > placementRequestUntil)
                placementRequester = null;
            if (placementRequester != null && Cursor.lockState == CursorLockMode.Locked)
            {
                placementRequester = null;
                craft = true;
            }
            if (testedBox != null && (!(persistentStorage.Value || testDurableStorageMoves.Value) || !checkpoint.IsStorageTestFor(player)))
                CloseTestBox();
            checkpoint.Update(world, player);
            if ((!check && !toggleCrate && !craft) || Cursor.lockState != CursorLockMode.Locked)
                return;
            var camera = RaidAim.CameraFor(player);
            try
            {
                if (craft)
                {
                    CraftStorage(world, player, camera);
                    return;
                }
                if (toggleCrate)
                {
                    ToggleCrate(world, camera);
                    return;
                }
                checkpoint.DisarmCorpseRecovery();
                NativeMoveProbe.ClearOutside(null);
                CloseTestBox();
                if (camera == null || !RaidAim.TryHit(RaidAim.CenterRay(camera), player, 3f, out var hit))
                {
                    Logger.LogInfo($"Storage inspection missed. {RaidAim.Describe(player, camera, 3f)}");
                    return;
                }
                var container = hit.collider.GetComponentInParent<LootableContainer>();
                var corpse = hit.collider.GetComponentInParent<EFT.Interactive.Corpse>();
                if (container != null && (persistentStorage.Value || testDurableStorageMoves.Value))
                {
                    var box = placed.FirstOrDefault(candidate => candidate.Matches(container));
                    if (box != null)
                    {
                        checkpoint.BindStorageTest(world, player, box.Owner);
                        testedBox = box;
                        box.SetTestAccess(true);
                        OpenTestBox(world, player, box);
                        Logger.LogInfo("Opened saved toolbox with durable native inventory transfers.");
                        return;
                    }
                }
                var owner = container?.ItemOwner ?? corpse?.Item?.Owner as ItemController;
                var root = owner?.RootItem;
                if (root == null)
                {
                    Logger.LogInfo($"Aim at the interactable part of a nearby loot container or corpse and try {checkKey.Value} again.");
                    return;
                }
                int count = NativeInventorySnapshot.CheckRoundTrip(root);
                Logger.LogInfo($"Native storage round trip passed in {world.LocationId}. Item count including container: {count}.");
                if (!testMoveRollback.Value && checkpoint.TryArmCorpseRecovery(world, player, corpse))
                {
                    Logger.LogInfo("Armed a durable whole-item move from this Survival corpse into player equipment.");
                    return;
                }
                if (watchesMoves && container?.NoInteractionsAllowed != true && !owner.Locked)
                {
                    NativeMoveProbe.Arm(world, player.InventoryController, owner, Logger, testMoveRollback.Value);
                    Logger.LogInfo(testMoveRollback.Value
                        ? "Armed a one-move rollback test for this container."
                        : "Watching the next item move or stack transfer involving this inventory.");
                }
            }
            catch (Exception exception)
            {
                if (toggleCrate)
                    RemoveCrate();
                if (check)
                    CloseTestBox();
                Logger.LogWarning((craft ? "Toolbox could not be crafted: " :
                    toggleCrate ? "Native toolbox registration failed: " : "Native storage round trip failed: ")
                    + exception.Message);
                if (craft) ShowPlacementStatus("The storage box could not be placed. Try a clearer spot.");
            }
        }

        private FastTravel fastTravel;
        internal FastTravel Travel => fastTravel;

        private void OnGUI()
        {
            using (SurvivalSkin.Use()) DrawSurvivalGui();
        }

        private void DrawSurvivalGui()
        {
            workbench?.Draw();
            continueMenu?.Draw();
            try { fastTravel?.Draw(); } catch (Exception error) { ReportWorldTaskIssue(error); }
            try { worldTasks?.Draw(); }
            catch (Exception error) { ReportWorldTaskIssue(error); }
            if (Event.current.type == EventType.Repaint && Time.realtimeSinceStartup < placementStatusUntil)
                GUI.Box(new Rect((Screen.width - 460) * .5f, 80, 460, 34), placementStatus, SurvivalSkin.Notice);
        }

        private void ReportWorldTaskIssue(Exception error)
        {
            if (Time.realtimeSinceStartup < nextWorldTaskWarning) return;
            nextWorldTaskWarning = Time.realtimeSinceStartup + 10;
            Logger.LogWarning("World task contact update failed; core survival updates remain enabled: " + error.Message);
        }

        private void ToggleCrate(GameWorld world, Camera camera)
        {
            if (crate != null)
            {
                RemoveCrate();
                return;
            }
            if (SurvivalProfile.Matches(world.MainPlayer?.ProfileId) && !Rules.AllowsBuilding(world.LocationId))
            {
                ShowPlacementStatus(Rules.BuildingMapMessage);
                return;
            }
            if (!NativeStorageContainer.TryPlacement(world, camera, out var position, out var reason))
            {
                Logger.LogInfo("Storage registration rejected. " + reason + " " +
                    RaidAim.Describe(world.MainPlayer, camera, NativeStorageContainer.PlacementRange));
                return;
            }
            crate = NativeStorageContainer.SpawnLocked(world, position, MongoID.Generate(false).ToString());
            crateWorld = world;
            int count = NativeInventorySnapshot.CheckRoundTrip(crate.Root);
            Logger.LogInfo($"Native toolbox registered and verified in {world.LocationId}. Item count including toolbox: {count}.");
        }

        private void CraftStorage(GameWorld world, Player player, Camera camera)
        {
            if (!Rules.AllowsBuilding(world.LocationId)) { ShowPlacementStatus(Rules.BuildingMapMessage); return; }
            if (!NativeStorageContainer.TryPlacement(world, camera, out var position, out var reason))
            {
                ShowPlacementStatus("Aim at clear supported ground to place storage.");
                Logger.LogInfo("Toolbox placement rejected. " + reason + " " +
                    RaidAim.Describe(player, camera, NativeStorageContainer.PlacementRange));
                return;
            }
            var store = Store(player);
            var rules = Rules.Load(Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "survival.json"));
            string id = MongoID.Generate(false).ToString();
            var box = NativeStorageContainer.SpawnLocked(world, position, id);
            try
            {
                if (store.TryPlaceStorage(id, position, rules, out int wood))
                {
                    placed.Add(box);
                    Logger.LogInfo($"Placed and saved toolbox on {position.Map}. Wood remaining: {wood}.");
                    checkpoint.CapturePlacedStorage(world, player);
                    ShowPlacementStatus("Storage box placed. Wood left: " + wood + ".");
                    SurvivalFeedback.Hammer(new Vector3(position.X, position.Y + .3f, position.Z));
                    return;
                }
                Logger.LogInfo($"Toolbox placement was rejected. Cost: {rules.WoodCosts["storage"]}. Wood available: {wood}.");
                ShowPlacementStatus("Storage needs " + rules.WoodCosts["storage"] + " wood. Available: " + wood + ".");
            }
            catch
            {
                box.Remove();
                throw;
            }
            box.Remove();
        }

        private void LoadStorage(GameWorld world, Player player)
        {
            UnloadStorage();
            loadedWorld = world;
            loadedProfile = player.ProfileId;
            try
            {
                var campaign = NativeCheckpointProbe.OpenStore(player.ProfileId).Load();
                var savedMap = campaign != null && campaign.Maps.TryGetValue(world.LocationId, out var map) ? map : null;
                foreach (var saved in Store(player).LoadStorage(world.LocationId))
                {
                    try
                    {
                        var inventory = savedMap?.Buildings.SingleOrDefault(piece => piece.Kind == "storage" && piece.Id == saved.Id);
                        placed.Add(NativeStorageContainer.SpawnLocked(world, saved.Position, saved.Id, inventory?.Items));
                        Logger.LogInfo($"Restored saved toolbox on {world.LocationId}.");
                        if (NativeStorageInventory.Pending.TryGetValue(saved.Id, out var migration))
                        {
                            // Save the 12x25 layout at once, so checkpoints compare the box against what is really in it.
                            var store = NativeCheckpointProbe.OpenStore(player.ProfileId);
                            store.CommitStorageLayoutMigration(store.Load().Revision, saved.Id, migration.Saved, migration.Migrated);
                            NativeStorageInventory.Pending.Remove(saved.Id);
                            Logger.LogInfo($"Saved the 12x25 layout of a migrated toolbox on {world.LocationId}.");
                        }
                    }
                    catch (Exception error)
                    {
                        Logger.LogWarning("Could not restore one saved toolbox: " + error.Message);
                    }
                }
            }
            catch (Exception error)
            {
                Logger.LogWarning("Could not load saved toolbox placements: " + error.Message);
            }
        }

        private static BaseMarkerStore Store(Player player) =>
            new BaseMarkerStore(Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "base-markers"), player.ProfileId);

        private void UnloadStorage()
        {
            placementRequester = null;
            placementStatusUntil = 0;
            CloseTestBox();
            foreach (var box in placed)
                box.Remove();
            placed.Clear();
            loadedWorld = null;
            loadedProfile = null;
        }

        private void ShowPlacementStatus(string message)
        {
            if (SurvivalFeedback.Report(message)) { placementStatusUntil = 0; return; }
            placementStatus = message;
            placementStatusUntil = Time.realtimeSinceStartup + 4f;
        }

        private void CloseTestBox()
        {
            testedBox?.SetTestAccess(false);
            testedBox = null;
            checkpoint?.ClearStorageTest();
        }

        private static void OpenTestBox(GameWorld world, Player player, NativeStorageContainer box)
        {
            if (!Singleton<AbstractGame>.Instantiated || !(Singleton<AbstractGame>.Instance is LocalGame game) ||
                !game.InRaid || world.MainPlayer != player || game.PlayerOwner?.Player != player ||
                !(box.Root is CompoundItem root) ||
                !(player.InventoryController.SearchController is IPlayerSearchController search))
                throw new InvalidOperationException("The active local player cannot open this toolbox.");
            // A player-owned box is already searched. Register just its saved tree
            // with the native observer so Tarkov can resolve each grid address.
            RegisterStorageContents(search, root);
            try
            {
                game.PlayerOwner.ShowInventoryScreenLoot(root, () => { }, false);
                box.ShowOpened();
            }
            catch
            {
                player.SetInventoryOpened(false);
                throw;
            }
        }

        private static void RegisterStorageContents(IPlayerSearchController search, CompoundItem root)
        {
            foreach (var item in new[] { (Item)root }.Concat(root.GetAllItems()).Distinct())
            {
                if (!search.IsItemKnown(item, null))
                    search.SetItemAsKnown(item, false);
                if (item is SearchableItem searchable && !search.IsSearched(searchable))
                    search.SetItemAsSearched(searchable);
            }
        }

        private void OnDestroy()
        {
            workbench?.Dispose();
            try { scavPrototype?.Dispose(); }
            catch (Exception error) { Logger.LogWarning("Scav prototype cleanup failed: " + error.Message); }
            try { worldTasks?.Dispose(); }
            catch (Exception error) { Logger.LogWarning("World task contact cleanup failed: " + error.Message); }
            continueMenu?.DetachHomeReturn();
            NativeMoveProbe.ClearOutside(null);
            NativeTransitProbe.Clear();
            harmony?.UnpatchSelf();
            RemoveCrate();
            UnloadStorage();
        }

        private void RemoveCrate()
        {
            crate?.Remove();
            crate = null;
            crateWorld = null;
        }
    }
}
