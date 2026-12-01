using System;
using System.Collections.Generic;
using System.IO;
using BepInEx.Configuration;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using HarmonyLib;
using UnityEngine;

namespace TarkovSurvival.Client
{
    internal sealed class BaseSpawnPrototype
    {
        private static ManualLogSource log;
        private static Claim pending;
        private readonly ConfigEntry<KeyCode> craftKey;
        private readonly ConfigEntry<KeyCode> previewKey;
        private readonly ConfigEntry<KeyCode> foundationKey;
        private readonly ConfigEntry<KeyCode> doorPreviewKey;
        private readonly ConfigEntry<KeyCode> doorUseKey;
        private readonly ConfigEntry<bool> showWoodCounter;
        private int? displayedWood;
        private float nextWoodRead;
        private bool woodVisible;
        private GUIStyle woodStyle;
        private GUIStyle statusStyle;
        private readonly ConstructionMenu menus;
        private string menuAction;
        private Player menuActor;
        private GameWorld menuWorld;
        private float menuActionUntil;
        private readonly FoundationPlacement foundations = new FoundationPlacement();
        private readonly EdgeConstruction doors = new EdgeConstruction();
        private readonly Dictionary<GameObject, Building> placedFoundations = new Dictionary<GameObject, Building>();
        private GameObject foundationPreview;
        private string foundationHint;
        private ConfigEntry<KeyCode> rotateKey;
        // Rotate the stairs preview a quarter turn (bound by the plugin after construction).
        internal ConfigEntry<KeyCode> RotateKey { get => rotateKey; set { rotateKey = value; if (value != null) EdgeConstruction.RotateKeyName = KeyLabel.Of(value.Value); } }
        internal ConfigEntry<KeyCode> DoorKey => doorUseKey;
        // Build mode key and the mouse-builds switch (set by the plugin after construction, like the Rotate key).
        internal ConfigEntry<KeyCode> WheelKey { get; set; }
        // The piece build mode starts with: the one used last.
        private string lastBuildAction = "foundation";
        internal bool BuildMode => doors.PreviewEnabled || foundationPreview != null;
        internal ConfigEntry<bool> MouseBuilds { get; set; }
        private readonly BuildWheel wheel;
        private readonly PreviewMouse previewMouse = new PreviewMouse();
        internal BuildWheel Wheel => wheel;
        private bool foundationHintValid;
        private RaidArrivalTerrain previewTerrain;
        private Player previewPlayer;
        private float nextPreview;
        private GameWorld displayedWorld;
        private string displayedProfile;
        private readonly List<GameObject> bedrolls = new List<GameObject>();
        private string status;
        private float statusUntil;

        public BaseSpawnPrototype(ManualLogSource logger, ConfigEntry<KeyCode> craftKey,
                                  ConfigEntry<KeyCode> previewKey, ConfigEntry<KeyCode> foundationKey,
                                  ConfigEntry<KeyCode> doorPreviewKey, ConfigEntry<KeyCode> doorUseKey,
                                  ConfigEntry<bool> showWoodCounter, ConfigEntry<KeyCode> craftingMenuKey,
                                  ConfigEntry<KeyCode> buildingMenuKey)
        {
            log = logger;
            this.craftKey = craftKey;
            this.previewKey = previewKey;
            this.foundationKey = foundationKey;
            this.doorPreviewKey = doorPreviewKey;
            this.doorUseKey = doorUseKey;
            this.showWoodCounter = showWoodCounter;
            menus = new ConstructionMenu(craftingMenuKey, buildingMenuKey, QueueMenuAction, LoadRules,
                player => Store(player).LoadWood(), player => Store(player).LoadBedrolls(),
                (player, id, name) => Store(player).RenameBedroll(id, name, out string error) ? null : error);
            wheel = new BuildWheel(QueueMenuAction, LoadRules, player => Store(player).LoadWood(), KeyLabel.Of(buildingMenuKey));
        }

        public void Update()
        {
            woodVisible = false;
            if (!Redeploy.Services.RespawnSessionState.IsInRaid)
            {
                if (displayedWorld != null || bedrolls.Count != 0 || placedFoundations.Count != 0)
                    Unload();
                return;
            }
            var world = Singleton<GameWorld>.Instance;
            var player = world?.MainPlayer;
            if (player == null || !player.IsYourPlayer || player.HealthController?.IsAlive != true ||
                player.Side == EPlayerSide.Savage || !SurvivalProfile.Matches(player.ProfileId))
            {
                menus.Close(); wheel.Close(); previewMouse.Sync(false);
                ClearMenuAction();
                if (foundationPreview != null)
                    foundationPreview.SetActive(false);
                doors.HidePreview();
                return;
            }

            try
            {
                if (!ReferenceEquals(displayedWorld, world) || displayedProfile != player.ProfileId)
                {
                    Unload();
                    displayedWorld = world;
                    displayedProfile = player.ProfileId;
                    var rebuildClock = System.Diagnostics.Stopwatch.StartNew();
                    var state = Store(player);
                    if (StarterBase.Wanted(player, world, state))
                    {
                        try { StarterBase.Place(player, world, state, LoadRules(), log); }
                        catch (Exception error) { log.LogWarning("Starter base failed: " + error); }
                    }
                    DisplayBedrolls(state.LoadBedrolls(), world.LocationId);
                    var savedFoundations = state.LoadFoundations(world.LocationId);
                    foreach (var saved in savedFoundations)
                        placedFoundations.Add(FoundationPlacement.Create(saved.Position, false), saved);
                    doors.Load(state.LoadEdgePieces(world.LocationId));
                    doors.LoadRoofs(savedFoundations, state.LoadRoofSupports(world.LocationId));
                    doors.LoadUpperRoofs(savedFoundations, state.LoadUpperRoofs(world.LocationId));
                    doors.LoadRamps(savedFoundations, state.LoadRoofRamps(world.LocationId));
                    doors.LoadFloors(state.LoadFloors(world.LocationId));
                    doors.LoadStairs(savedFoundations, state.LoadStairs(world.LocationId));
                    doors.LoadTriangles(state.LoadTriangles(world.LocationId));
                    doors.LoadTriangleWalls(state.LoadTriangleWalls(world.LocationId));
                    doors.LoadTriangleRoofs(state.LoadTriangleRoofs(world.LocationId));
                    doors.LoadSteps(state.LoadSteps(world.LocationId), savedFoundations);
                    doors.LoadDeployables(state.LoadDeployables(world.LocationId));
                    doors.LoadPitchedRoofs(savedFoundations, state.LoadPitchedRoofs(world.LocationId));
                    log.LogInfo($"Rebuilt the saved base on {world.LocationId}: {savedFoundations.Count} foundations in {rebuildClock.ElapsedMilliseconds} ms.");
                }

                bool menuHandled = menus.Update(world, player);
                if (menuHandled) wheel.Close();
                else menuHandled = wheel.Update(world, player);
                if (menuHandled || Cursor.lockState != CursorLockMode.Locked)
                {
                    previewMouse.Sync(false);
                    if (foundationPreview != null)
                        foundationPreview.SetActive(false);
                    doors.HidePreview();
                    return;
                }
                var requestedAction = TakeMenuAction(world, player);
                // Build mode: the key enters it with the last piece and leaves it again; inside, the left mouse button builds
                // and holding the right one brings up the wheel to switch piece.
                bool enteredBuildMode = false;
                bool buildKey = WheelKey != null && WheelKey.Value != KeyCode.None && Input.GetKeyDown(WheelKey.Value);
                bool mousePlace = previewMouse.Place;
                if (requestedAction == null && buildKey && Rules.AllowsBuilding(world.LocationId))
                {
                    enteredBuildMode = !BuildMode;
                    requestedAction = BuildMode ? "cancel" : lastBuildAction;
                    if (!enteredBuildMode) Show("Build mode off.");
                }
                else if (requestedAction == null && previewMouse.Wheel)
                {
                    wheel.Open(world, player, true);
                    if (foundationPreview != null) foundationPreview.SetActive(false);
                    doors.HidePreview(); previewMouse.Sync(false);
                    return;
                }
                if (requestedAction != null && requestedAction != "cancel" && requestedAction != "place" && requestedAction != "rotate" && requestedAction != "bedroll" &&
                    requestedAction != "storage" && requestedAction != "workbench" && requestedAction != "door" && requestedAction != "shutter" && requestedAction != "demolish")
                    lastBuildAction = requestedAction;
                if (requestedAction == "cancel")
                {
                    ClearPreviews();
                    return;
                }
                if (requestedAction == "storage")
                {
                    if (!Chainloader.PluginInfos.TryGetValue("com.shmees.tarkovsurvival.world", out var info) ||
                        !(info.Instance is ISurvivalStoragePlacement storage) || !storage.RequestStoragePlacement(player))
                        Show("Storage placement is unavailable. Try again after the world has loaded.");
                }
                if (requestedAction == "workbench")
                {
                    if (!Chainloader.PluginInfos.TryGetValue("com.shmees.tarkovsurvival.world", out var benchInfo) ||
                        !(benchInfo.Instance is ISurvivalWorkbench benchAdapter) || !benchAdapter.RequestWorkbenchPlacement(player))
                        Show("Workbench placement is unavailable. Try again after the world has loaded.");
                }
                if (requestedAction == "doorway" || requestedAction == "door" || requestedAction == "wall" ||
                    requestedAction == "roof" || requestedAction == "ramp" || requestedAction == "floor" || requestedAction == "demolish" ||
                    requestedAction == "window" || requestedAction == "shutter" || requestedAction == "stairs" || requestedAction == "triangle" ||
                    requestedAction == "halfwall" || requestedAction == "pitched-roof" || requestedAction == "hatch" || requestedAction == "bars" || requestedAction == "steps" || (requestedAction != null && requestedAction.StartsWith("deploy-", StringComparison.Ordinal)))
                {
                    ClearPreviews();
                    if (requestedAction.StartsWith("deploy-", StringComparison.Ordinal)) EdgeConstruction.DeployKind = requestedAction.Substring("deploy-".Length);
                    string piece = requestedAction == "door" ? "Doorway" : requestedAction == "shutter" ? "Window" : requestedAction == "halfwall" ? "HalfWall" : requestedAction == "hatch" ? "Hatch" :
                        requestedAction == "pitched-roof" ? "PitchedRoof" : requestedAction.StartsWith("deploy-", StringComparison.Ordinal) ? "Deploy" :
                        char.ToUpperInvariant(requestedAction[0]) + requestedAction.Substring(1);
                    doors.SelectPreview(piece);
                    Show(requestedAction == "door" ? "Aim at an empty doorway frame, then build the door." :
                        requestedAction == "shutter" ? "Aim at an empty window frame, then build the shutter." :
                        requestedAction == "bars" ? "Window bars selected. Aim at an empty window frame and build." :
                        requestedAction == "steps" ? "Steps selected. Aim at a raised foundation near the edge to step up from." :
                        requestedAction == "demolish" ? "Demolish selected. Aim at a piece you built and build. Full refund within a minute of placing it." :
                        requestedAction == "stairs" ? "Stairs selected. Aim at a foundation without a roof; " + EdgeConstruction.RotateKeyName + " turns them." :
                        requestedAction == "triangle" ? "Triangle foundation selected. Aim at the edge of a foundation or another triangle." :
                        requestedAction == "pitched-roof" ? "Pitched roof selected. Aim at a finished flat roof." :
                        requestedAction.StartsWith("deploy-", StringComparison.Ordinal) ? Deployable.Title(EdgeConstruction.DeployKind) + " selected. Aim at the ground or a floor; " + EdgeConstruction.RotateKeyName + " turns it." :
                        piece + " selected. Aim and build.");
                }
                if (enteredBuildMode) Show("Build mode: left click builds, hold right click to switch piece, " + KeyLabel.Of(WheelKey) + " leaves.");
                hintPlayer = player;
                woodVisible = showWoodCounter.Value;
                if (woodVisible && Time.realtimeSinceStartup >= nextWoodRead)
                {
                    nextWoodRead = Time.realtimeSinceStartup + 1f;
                    try { displayedWood = Store(player).LoadWood(); }
                    catch (Exception error)
                    {
                        if (displayedWood.HasValue)
                            log.LogWarning("Wood counter could not read the saved balance: " + error.Message);
                        displayedWood = null;
                    }
                }
                if (!Rules.AllowsBuilding(world.LocationId))
                {
                    ClearPreviews(); ClearMenuAction();
                    previewMouse.Sync(false);
                    if (requestedAction != null || buildKey || Input.GetKeyDown(craftKey.Value) || Input.GetKeyDown(previewKey.Value) ||
                        Input.GetKeyDown(foundationKey.Value) || Input.GetKeyDown(doorPreviewKey.Value)) Show(Rules.BuildingMapMessage);
                    if (Input.GetKeyDown(doorUseKey.Value))
                        doors.Update(player, placedFoundations, () => Store(player), LoadRules, world.LocationId, false, true, Show);
                    return;
                }
                if (Input.GetKeyDown(doorPreviewKey.Value))
                {
                    var selected = doors.CyclePreview();
                    if (doors.PreviewEnabled)
                    {
                        if (foundationPreview != null)
                            UnityEngine.Object.Destroy(foundationPreview);
                        foundationPreview = null;
                        Show(selected + " selected. " + BuildInstruction);
                    }
                }
                bool toggleFoundation = Input.GetKeyDown(previewKey.Value) ||
                    (requestedAction == "foundation" && foundationPreview == null);
                bool place = Input.GetKeyDown(foundationKey.Value) || requestedAction == "place" || mousePlace;
                if (toggleFoundation || requestedAction == "foundation")
                    doors.ClearPreview();
                if (!doors.PreviewEnabled)
                    UpdateFoundationPreview(world, player, toggleFoundation, place);
                if (doors.PreviewEnabled && ((RotateKey != null && RotateKey.Value != KeyCode.None && Input.GetKeyDown(RotateKey.Value)) || requestedAction == "rotate"))
                    doors.Rotate();
                MeleeHint(player);
                previewMouse.Sync((MouseBuilds == null || MouseBuilds.Value) && (doors.PreviewEnabled || foundationPreview != null));
                doors.MaintainShadows(placedFoundations.Keys);
                bool useDoor = Input.GetKeyDown(doorUseKey.Value);
                if (doors.PreviewEnabled || useDoor)
                    doors.Update(player, placedFoundations, () => Store(player), LoadRules, world.LocationId,
                        doors.PreviewEnabled && place, useDoor, Show);
                if (!Input.GetKeyDown(craftKey.Value) && requestedAction != "bedroll")
                    return;

                var store = Store(player);
                var rules = LoadRules();
                var feet = player.Position;
                var body = player.gameObject.transform;
                var requested = new WorldPosition
                {
                    Map = world.LocationId, X = feet.x, Y = feet.y, Z = feet.z, Yaw = body.eulerAngles.y
                };
                var terrain = new RaidArrivalTerrain(world.LocationId, body, true);
                if (!ArrivalResolver.TryResolve(terrain, requested, null, out var safe))
                {
                    Show("Stand on clear, level ground to place the bedroll.");
                    log.LogInfo($"Base marker placement rejected on {world.LocationId}. {terrain.DescribeRejectionAt(requested)}");
                    return;
                }
                if (!store.TryCraftBedroll(safe, rules, out int wood, out string reason))
                {
                    Show(reason + $" You have {wood} wood.");
                    return;
                }
                DisplayBedrolls(store.LoadBedrolls(), world.LocationId);
                Show("Bedroll placed. You can wake up here after dying.");
                log.LogInfo($"Saved base marker on {safe.Map} at ({safe.X:F2}, {safe.Y:F2}, {safe.Z:F2}). Crafted bedroll=True.");
            }
            catch (Exception error)
            {
                menus.Close(); wheel.Close(); previewMouse.Sync(false);
                ClearMenuAction();
                Show("That didn't work. Try again in a moment.");
                log.LogWarning(error.Message);
            }
        }

        private void UpdateFoundationPreview(GameWorld world, Player player, bool toggle, bool place)
        {
            if (toggle)
            {
                if (foundationPreview != null)
                {
                    UnityEngine.Object.Destroy(foundationPreview);
                    foundationPreview = null;
                    return;
                }
                foundationPreview = FoundationPlacement.Create(new WorldPosition { Map = world.LocationId }, true);
                foundationPreview.SetActive(false);
                previewTerrain = null;
                nextPreview = 0;
                Show("Aim at level ground or a foundation edge. " + BuildInstruction);
            }
            if (foundationPreview == null)
                return;
            if (previewTerrain == null || !ReferenceEquals(previewPlayer, player))
            {
                previewPlayer = player;
                previewTerrain = new RaidArrivalTerrain(world.LocationId);
            }
            if (!place && Time.realtimeSinceStartup < nextPreview)
                return;
            nextPreview = Time.realtimeSinceStartup + .1f;
            var camera = RaidAim.CameraFor(player);
            bool clear = foundations.TryGetPosition(camera, player, previewTerrain, placedFoundations, out var position);
            FoundationPlacement.Move(foundationPreview, position, clear, true);
            foundationHintValid = clear;
            foundationHint = position == null ? "Aim at level ground or a foundation edge." : clear ? "Ready - press Build to place." + Stability.Text(Stability.Foundation(FoundationPlacement.LastLegLength)) : (FoundationPlacement.LastRefusal ?? "The foundation needs level ground and a clear footprint.");
            if (!place)
                return;
            if (!clear)
            {
                Show(FoundationPlacement.LastRefusal ?? "The foundation needs level ground and a clear footprint.");
                log.LogInfo($"Foundation placement rejected ({FoundationPlacement.LastRefusal ?? (position == null ? "no position" : "no reason")}). {RaidAim.Describe(player, camera, FoundationPlacement.Range)}");
                return;
            }
            var rules = LoadRules();
            var piece = FoundationPlacement.Create(position, false, active: false);
            try
            {
                if (!Store(player).TryPlaceFoundation(position, rules, out var saved, out int wood))
                {
                    Show($"Can't build here. Foundation cost: {rules.WoodCosts["foundation"]}. Wood: {wood}.");
                    return;
                }
                piece.SetActive(true);
                placedFoundations.Add(piece, saved);
                EdgeConstruction.RecordPlaced(saved.Id);
                SurvivalFeedback.Hammer(piece.transform.position);
                piece = null;
                Show($"Foundation built. Wood left: {wood}.");
                log.LogInfo($"Built wood foundation on {position.Map} at ({position.X:F2}, {position.Y:F2}, {position.Z:F2}).");
            }
            finally
            {
                if (piece != null)
                    UnityEngine.Object.Destroy(piece);
            }
        }

        // Up against a tree with a gun or empty hands: say once in a while that chopping needs the melee weapon.
        private float nextMeleeCheck, nextMeleeHint;
        internal static int MeleeHints;   // QA counter
        private void MeleeHint(Player player)
        {
            if (Time.realtimeSinceStartup < nextMeleeCheck || Time.realtimeSinceStartup < nextMeleeHint) return;
            nextMeleeCheck = Time.realtimeSinceStartup + .5f;
            if (player.HandsController is Player.BaseKnifeController || !Input.GetMouseButtonDown(0) && !Input.GetMouseButton(0)) return;
            var camera = RaidAim.CameraFor(player);
            if (camera == null || !RaidAim.TryHit(RaidAim.CenterRay(camera), player, 1.8f, out var hit)) return;
            if (TreeHarvestProbe.FindContactTree(hit.collider, hit.point) == null) return;
            nextMeleeHint = Time.realtimeSinceStartup + 90f; MeleeHints++;
            Show("Chopping wood needs your melee weapon - switch to it and swing at the trunk.");
        }

        public void StrikeTree(Player player, Collider collider, Vector3 contact)
        {
            if (!Redeploy.Services.RespawnSessionState.IsInRaid || !Singleton<GameWorld>.Instantiated)
                return;
            var world = Singleton<GameWorld>.Instance;
            if (world?.MainPlayer != player || player.HealthController?.IsAlive != true ||
                player.Side == EPlayerSide.Savage || !SurvivalProfile.Matches(player.ProfileId))
                return;
            try
            {
                var target = TreeHarvestProbe.FindContactTree(collider, contact);
                if (target == null)
                    return;
                var rules = LoadRules();
                var result = Store(player).StrikeTree(world.LocationId, target, DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    rules, out int wood, out int strikes);
                displayedWood = wood;
                try
                {
                    if (result == TreeHarvestResult.Depleted) SurvivalFeedback.Chop(contact);
                    else HarvestFeedback.Hit(contact, player.Position, collider);
                    if (result == TreeHarvestResult.Harvested) HarvestFeedback.Fell(contact, player.Position);
                }
                catch (Exception error) { log.LogWarning("Chop feedback failed: " + error.Message); }
                if (result == TreeHarvestResult.Damaged)
                    Show($"Chopping {strikes}/{BaseMarkerStore.MeleeStrikesPerHarvest}");
                else if (result == TreeHarvestResult.Depleted)
                    Show("This tree is chopped out. It grows back later - try another.");
                else
                {
                    Show($"Gathered +{rules.MeleeYield} wood (total {wood}).");
                    log.LogInfo($"Harvested wood on {world.LocationId} after {strikes} melee hits. Wood={wood}.");
                }
            }
            catch (Exception error)
            {
                log.LogWarning("Tree strike could not be saved: " + error.Message);
            }
        }
        private void DisplayBedrolls(IReadOnlyList<Building> saved, string map)
        {
            ClearBedrolls();
            foreach (var placement in saved)
            {
                var position = placement.Position;
                if (!string.Equals(position.Map, map, StringComparison.OrdinalIgnoreCase)) continue;
                var bedroll = GameObject.CreatePrimitive(PrimitiveType.Cube);
                bedrolls.Add(bedroll);
                bedroll.name = "Tarkov Survival Bedroll " + placement.Id;
                bedroll.GetComponent<Collider>().enabled = false;
                bedroll.transform.SetPositionAndRotation(new Vector3(position.X, position.Y + .055f, position.Z),
                    Quaternion.Euler(0, position.Yaw, 0));
                bedroll.transform.localScale = new Vector3(.75f, .1f, 1.85f);
                SurvivalMaterials.Apply(bedroll.GetComponent<Renderer>(), SurfaceKind.Canvas);
            }
        }

        private void ClearBedrolls()
        {
            foreach (var bedroll in bedrolls)
                if (bedroll != null) UnityEngine.Object.Destroy(bedroll);
            bedrolls.Clear();
        }

        public void Unload()
        {
            menus.Close(); wheel.Close(); previewMouse.Sync(false);
            ClearMenuAction();
            if (foundationPreview != null)
                UnityEngine.Object.Destroy(foundationPreview);
            foundationPreview = null;
            previewTerrain = null;
            previewPlayer = null;
            foreach (var foundation in placedFoundations.Keys)
                if (foundation != null)
                    UnityEngine.Object.Destroy(foundation);
            placedFoundations.Clear();
            doors.Unload();
            ClearBedrolls();
            displayedWorld = null;
            displayedProfile = null;
            statusUntil = 0;
            displayedWood = null;
            nextWoodRead = 0;
            woodVisible = false;
        }

        // The placement hint as shown, Rust-style with the piece's cost next to "Ready" (doors/shutters fitted into frames
        // say their own). Also read by QA.
        internal string DisplayHint(out bool ok)
        {
            string hint = doors.PreviewEnabled ? doors.Hint : foundationPreview != null ? foundationHint : null;
            ok = doors.PreviewEnabled ? doors.HintValid : foundationHintValid;
            if (wheel.IsOpen) return null;   // the wheel has the middle of the screen
            // In build mode the mouse builds: say so instead of "press Build".
            if (hint != null && (MouseBuilds == null || MouseBuilds.Value))
                hint = hint.Replace("press Build to place", "left click to place").Replace("press Build", "left click");
            string recipe = doors.PreviewEnabled ? doors.CurrentRecipe : "foundation";
            if (hint == null || !ok || recipe == null || !hint.StartsWith("Ready", StringComparison.Ordinal)) return hint;
            // With the wood counter switched off, read the balance here (once a second) so the cost still shows.
            if (!woodVisible && Time.realtimeSinceStartup >= nextHintWoodRead && hintPlayer != null)
            {
                nextHintWoodRead = Time.realtimeSinceStartup + 1f;
                try { displayedWood = Store(hintPlayer).LoadWood(); } catch { }
            }
            if (!displayedWood.HasValue) return hint;
            if (costs == null || Time.realtimeSinceStartup >= nextCostRead)
            {
                nextCostRead = Time.realtimeSinceStartup + 10f;
                try { costs = LoadRules().WoodCosts; } catch { costs = null; }
            }
            return costs != null && costs.TryGetValue(recipe, out int cost) ? hint.TrimEnd('.') + ". " + cost + " wood (you have " + displayedWood.Value + ")." : hint;
        }

        private GUIStyle hintStyle;
        private IReadOnlyDictionary<string, int> costs;
        private float nextHintWoodRead; private Player hintPlayer;
        private float nextCostRead;
        public void DrawStatus()
        {
            menus.Draw();
            wheel.Draw();
            string hint = DisplayHint(out bool ok);
            if (Event.current.type == EventType.Repaint && hint != null && Redeploy.Services.RespawnSessionState.IsInRaid)
            {
                if (hintStyle == null) hintStyle = new GUIStyle(SurvivalSkin.Notice) { fontSize = 14, alignment = TextAnchor.MiddleCenter };
                hintStyle.normal.textColor = ok ? SurvivalSkin.Good : SurvivalSkin.Bad;
                float hw = Mathf.Min(520, Screen.width - 40);
                GUI.Box(new Rect((Screen.width - hw) * .5f, Screen.height * .5f + 46, hw, 30), hint, hintStyle);
            }
            if (Event.current.type == EventType.Repaint && woodVisible)
            {
                if (woodStyle == null)
                    woodStyle = new GUIStyle(SurvivalSkin.Notice) { fontSize = 17, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { background = SurvivalSkin.Notice.normal.background, textColor = SurvivalSkin.Gold } };
                GUI.Box(new Rect((Screen.width - 160) * .5f, 10, 160, 32),
                    "WOOD  " + (displayedWood.HasValue ? displayedWood.Value.ToString() : "—"), woodStyle);
            }
            if (Event.current.type == EventType.Repaint && Time.realtimeSinceStartup < statusUntil)
            {
                if (statusStyle == null)
                    statusStyle = new GUIStyle(SurvivalSkin.Notice) { fontSize = 15, wordWrap = true, alignment = TextAnchor.MiddleCenter };
                float width = Mathf.Min(620, Screen.width - 32);
                GUI.Box(new Rect((Screen.width - width) * .5f, 80, width, 54), status, statusStyle);
            }
        }

        private void Show(string message)
        {
            nextWoodRead = 0;
            if (SurvivalFeedback.Report(message)) { statusUntil = 0; return; }
            status = message;
            statusUntil = Time.realtimeSinceStartup + 4f;
        }

        private string BuildInstruction => foundationKey.Value == KeyCode.None
            ? "Use Building > Build selected preview."
            : MouseBuilds == null || MouseBuilds.Value ? "Left click builds (" + KeyLabel.Of(foundationKey.Value) + " too)."
            : "Build with " + KeyLabel.Of(foundationKey.Value) + " or from the Building menu.";

        private void ClearPreviews()
        {
            doors.ClearPreview();
            if (foundationPreview != null) UnityEngine.Object.Destroy(foundationPreview);
            foundationPreview = null;
        }

        private void QueueMenuAction(string action)
        {
            menuAction = action; menuWorld = displayedWorld; menuActor = displayedWorld?.MainPlayer;
            menuActionUntil = Time.realtimeSinceStartup + 3f;
        }

        private string TakeMenuAction(GameWorld world, Player player)
        {
            var action = menuAction;
            bool valid = menuWorld == world && menuActor == player && Time.realtimeSinceStartup <= menuActionUntil;
            ClearMenuAction();
            return valid ? action : null;
        }

        private void ClearMenuAction() { menuAction = null; menuWorld = null; menuActor = null; }

        public static void Prepare(MonoBehaviour game, GameWorld world, Player player)
        {
            pending = null;
            if (log == null || player.Side == EPlayerSide.Savage)
                return;
            try
            {
                // The committed death owns the target: the bedroll chosen on the death screen (or none for
                // random Woods, which keeps the native random spawn). Older saves fall back to the active bed.
                var committed = new SaveStore(Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "player-checkpoints",
                    player.ProfileId + ".json")).Load()?.PendingArrival;
                if (committed?.Kind == "respawn" && committed.RandomSpawn)
                {
                    pending = new Claim { Game = game, Map = world.LocationId, ProfileId = player.ProfileId, Random = true };
                    log.LogInfo("Respawning at a random native spawn on " + world.LocationId + " as chosen.");
                    return;
                }
                var saved = committed?.Kind == "respawn" && committed.PreferredPosition != null ? committed.PreferredPosition : Store(player).LoadBedroll();
                if (saved != null && Rules.AllowsBuilding(saved.Map) && saved.Map == world.LocationId)
                    pending = new Claim { Game = game, Map = world.LocationId, ProfileId = player.ProfileId, Position = saved };
            }
            catch (Exception error)
            {
                log.LogWarning("Cannot read base marker. Using a regular spawn: " + error.Message);
            }
        }

        public static bool BeforeResolve(MonoBehaviour __0, ref (Vector3, Quaternion) __result)
        {
            var claim = pending;
            if (claim == null || !ReferenceEquals(claim.Game, __0))
                return true;
            pending = null;
            try
            {
                var world = Singleton<GameWorld>.Instance;
                if (world == null || world.LocationId != claim.Map)
                {
                    log.LogWarning("The base map is unavailable. Using a regular spawn.");
                    return true;
                }
                var terrain = RaidArrivalTerrain.WithSavedPlacements(claim.Map, claim.ProfileId);
                if (claim.Random)
                {
                    // Uniformly random unblocked native PMC spawn marker, validated like every other arrival.
                    var markers = UnityEngine.Object.FindObjectsOfType<EFT.Game.Spawning.SpawnPointMarker>();
                    var candidates = new List<EFT.Game.Spawning.SpawnPointMarker>();
                    foreach (var marker in markers)
                    {
                        var point = marker?.SpawnPoint;
                        if (point != null && !point.SpawnBlocked && (point.Categories & EFT.Game.Spawning.ESpawnCategoryMask.Player) != 0 &&
                            (point.Categories & EFT.Game.Spawning.ESpawnCategoryMask.Boss) == 0) candidates.Add(marker); // never wake in a boss zone
                    }
                    for (int attempt = 0; attempt < 12 && candidates.Count > 0; attempt++)
                    {
                        int index = UnityEngine.Random.Range(0, candidates.Count);
                        var point = candidates[index].SpawnPoint; candidates.RemoveAt(index);
                        var wanted = new WorldPosition { Map = claim.Map, X = point.Position.x, Y = point.Position.y, Z = point.Position.z, Yaw = point.Rotation.eulerAngles.y };
                        if (!ArrivalResolver.TryResolve(terrain, wanted, null, out var spot)) continue;
                        __result = (new Vector3(spot.X, spot.Y, spot.Z), Quaternion.Euler(0, spot.Yaw, 0));
                        log.LogInfo($"Selected random native spawn {point.Name ?? point.Id} on {claim.Map} at ({spot.X:F2}, {spot.Y:F2}, {spot.Z:F2}) from {markers.Length} markers.");
                        return false;
                    }
                    log.LogWarning("No validated random player spawn marker; using the native spawn selector.");
                    return true;
                }
                if (!ArrivalResolver.TryResolve(terrain, claim.Position, null, out var safe))
                {
                    log.LogWarning("The base marker has no clear standing position. Using a regular spawn. " +
                        terrain.DescribeRejectionAt(claim.Position));
                    return true;
                }
                __result = (new Vector3(safe.X, safe.Y, safe.Z), Quaternion.Euler(0, safe.Yaw, 0));
                log.LogInfo($"Selected base respawn on {safe.Map} at ({safe.X:F2}, {safe.Y:F2}, {safe.Z:F2}).");
                return false;
            }
            catch (Exception error)
            {
                log.LogWarning("Base marker clearance check failed. Using a regular spawn: " + error.Message);
                return true;
            }
        }

        public static void Clear() => pending = null;

        private static Rules LoadRules() =>
            Rules.Load(Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "survival.json"));

        private static BaseMarkerStore Store(Player player)
        {
            return new BaseMarkerStore(Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "base-markers"), player.ProfileId);
        }

        private sealed class Claim
        {
            public MonoBehaviour Game;
            public string Map;
            public string ProfileId;
            public WorldPosition Position;
            public bool Random;   // death screen "random spot in Woods": any native player spawn
        }
    }
}
