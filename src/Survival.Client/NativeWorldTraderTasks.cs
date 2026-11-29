using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using BepInEx.Configuration;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using EFT.InputSystem;
using EFT.InventoryLogic;
using EFT.Quests;
using EFT.UI;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using QuestFinishResult = Diz.LanguageExtensions.OperationResult<EFT.InventoryLogic.ConditionalFinishResult<EFT.Quests.Quest>>;

namespace TarkovSurvival.Client
{
    // The native trader group configures the menu stash. Retain only its task
    // pane before menu teardown and bind it to the raid inventory instead.
    internal sealed class NativeWorldTraderTasks : IDisposable
    {
        private const string Therapist = NativeTraderRoster.Therapist;
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static NativeWorldTraderTasks active;
        private readonly ConfigEntry<bool> enabled;
        private readonly ConfigEntry<KeyCode> interact;
        private readonly NativeCheckpointProbe checkpoint;
        private readonly ManualLogSource log;
        private readonly NativeTraderShop shop;
        private readonly NativeTraderTruce truce;
        // contact = Therapist's desk (kept by name: the supplies shop and private QA bind to it).
        private GameObject template, contact;
        private readonly Dictionary<string, GameObject> contacts = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private readonly List<NativeTraderFigure> figures = new List<NativeTraderFigure>();
        private string activeTrader = Therapist, overrideTrader;
        private QuestsScreen pane;
        private readonly NativeTraderSafety safety;
        private GameWorld world;
        private Player player;
        private float nextCheck;
        private float nextActionRefresh;
        private bool saving, refreshing, disposed, wasAvailableInRaid;
        private int refreshGeneration;
        private bool Busy => saving || refreshing;
        private bool hasAvailabilityOverride;
        private string status;
        private readonly Dictionary<Component, string> handoverCaptions = new Dictionary<Component, string>();

        public NativeWorldTraderTasks(ConfigFile config, ManualLogSource log, NativeCheckpointProbe checkpoint, Harmony harmony)
        {
            this.log = log; this.checkpoint = checkpoint;
            enabled = config.Bind("WorldTraders", "EnableTherapistTaskDesk", true,
                "Trader camps in the world: take and hand in tasks and claim rewards at each trader's camp.");
            interact = NativeStorageProbe.OffNumpad(config.Bind("Controls", "InteractWithTraderTasks", KeyCode.F10,
                "Talk to the trader when you are within three metres of their camp."), KeyCode.Keypad0);
            shop = new NativeTraderShop(config, this, checkpoint, log);
            truce = new NativeTraderTruce(config, log, harmony, () => contacts);
            safety = new NativeTraderSafety(config, log, harmony);
            active = this;
            harmony.Patch(AccessTools.DeclaredMethod(typeof(QuestView), "StartQuest", Type.EmptyTypes),
                prefix: new HarmonyMethod(typeof(NativeWorldTraderTasks), nameof(BeforeStart)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(QuestView), "FinishQuest", Type.EmptyTypes),
                prefix: new HarmonyMethod(typeof(NativeWorldTraderTasks), nameof(BeforeFinish)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(QuestControllerClientLocalGame), "FinishQuest",
                new[] { typeof(Quest), typeof(bool) }),
                prefix: new HarmonyMethod(typeof(NativeWorldTraderTasks), nameof(BeforeNativeFinish)),
                postfix: new HarmonyMethod(typeof(NativeWorldTraderTasks), nameof(AfterNativeFinish)),
                finalizer: new HarmonyMethod(typeof(NativeWorldTraderTasks), nameof(FailedNativeFinish)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(QuestObjectiveView), "QuestHandover", Type.EmptyTypes),
                prefix: new HarmonyMethod(typeof(NativeWorldTraderTasks), nameof(BeforeHandover)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(QuestControllerClientLocalGame), "HandoverItem",
                new[] { typeof(Quest), typeof(ConditionItem), typeof(Item[]), typeof(bool) }),
                prefix: new HarmonyMethod(typeof(NativeWorldTraderTasks), nameof(BeforeNativeHandover)),
                postfix: new HarmonyMethod(typeof(NativeWorldTraderTasks), nameof(AfterNativeHandover)),
                finalizer: new HarmonyMethod(typeof(NativeWorldTraderTasks), nameof(FailedNativeHandover)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(HandoverQuestItemsWindow), "Show",
                new[] { typeof(Condition), typeof(double), typeof(Item[]), typeof(Profile), typeof(ItemController), typeof(Action<Item[]>), typeof(bool) }),
                postfix: new HarmonyMethod(typeof(NativeWorldTraderTasks), nameof(AfterHandoverWindow)));
        }

        private float nextTemplateSearch;
        public void PrepareTemplate()
        {
            if (disposed || !enabled.Value || template != null) return;
            // The menu scan below walks every loaded object; try at most every 2 seconds until the template exists.
            if (Time.realtimeSinceStartup < nextTemplateSearch) return;
            nextTemplateSearch = Time.realtimeSinceStartup + 2f;
            if (!TarkovApplication.Exist(out var app) ||
                app.Session?.Profile == null || !SurvivalProfile.Matches(app.Session.Profile.Id)) return;
            var menu = Resources.FindObjectsOfTypeAll<MenuUI>().FirstOrDefault(value => value != null && value.gameObject.scene.IsValid());
            var source = menu?.TraderScreensGroup == null ? null :
                AccessTools.Field(typeof(TraderScreensGroup), "_questsScreen").GetValue(menu.TraderScreensGroup) as QuestsScreen;
            if (source == null) return;
            var retained = UnityEngine.Object.Instantiate(source.gameObject);
            retained.name = "Survival trader task template";
            retained.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(retained);
            if (ReferenceEquals(AccessTools.Field(typeof(UIElement), "UI").GetValue(source),
                AccessTools.Field(typeof(UIElement), "UI").GetValue(retained.GetComponent<QuestsScreen>())))
            {
                UnityEngine.Object.Destroy(retained);
                throw new InvalidOperationException("The retained native task pane shares source disposables.");
            }
            template = retained;
            log.LogInfo("Retained an isolated native trader task pane before menu teardown.");
        }

        public void Update()
        {
            shop.Update();
            if (!enabled.Value)
            {
                shop.Close();
                ClosePane();
                DestroyContacts(); safety?.Reset();
                return;
            }
            var current = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            if (!ReferenceEquals(world, current))
            {
                shop.Close();
                ClosePane();
                DestroyContacts(); truce.Reset(); safety.Reset();
                world = current; player = null; nextCheck = 0;
            }
            if (current?.MainPlayer == null || !current.MainPlayer.IsYourPlayer ||
                current.MainPlayer.Side == EPlayerSide.Savage || current.MainPlayer.HealthController?.IsAlive != true ||
                !SurvivalProfile.Matches(current.MainPlayer.ProfileId))
            { ClosePane(); safety.Reset(); return; }
            player = current.MainPlayer;
            truce.Update(current, player);
            safety.Update(current, player, contacts, shop.IsOpen ? ShopTrader : pane != null ? activeTrader : null);
            string trading = shop.IsOpen ? ShopTrader : pane != null ? activeTrader : null;
            TraderIdle.TradingDesk = trading != null && contacts.TryGetValue(trading, out var tradingDesk) ? tradingDesk : null;
            if (pane != null)
            {
                if (!MonoBehaviourSingleton<CommonUI>.Instance.InventoryScreen.isActiveAndEnabled) ClosePane();
                else RestrictActions();
            }
            // Only maps that are some trader's home have a camp (one trader per map, two on Woods, none on Labs).
            if (template == null || !NativeTraderRoster.HasCamp(current.LocationId)) return;
            if (contacts.Count == 0 && Time.realtimeSinceStartup >= nextCheck)
            {
                nextCheck = Time.realtimeSinceStartup + 5;
                TryCreateContacts(current, player);
            }
            string aimed = pane == null && contacts.Count != 0 && Cursor.lockState == CursorLockMode.Locked &&
                Input.GetKeyDown(interact.Value) ? AimedTrader() : null;
            if (aimed != null)
            {
                // Every camp opens that trader's supplies first (Tasks button inside); without supplies, the tasks.
                if (!shop.TryOpen(current, player, aimed)) OpenFor(current, player, aimed);
            }
        }

        private void TryCreateContacts(GameWorld current, Player actor)
        {
            if (!NativeCheckpointRestore.CanCheckpoint(current)) return;
            var controller = current.ExfiltrationController;
            var anchors = new List<KeyValuePair<string, Vector3>>();
            foreach (var point in (controller?.ExfiltrationPoints ?? Array.Empty<EFT.Interactive.ExfiltrationPoint>())
                .Concat(controller?.ScavExfiltrationPoints ?? Array.Empty<EFT.Interactive.ScavExfiltrationPoint>()))
            {
                if (point == null || string.IsNullOrEmpty(point.Settings?.Name) || anchors.Any(pair => pair.Key == point.Settings.Name)) continue;
                // Never set up shop inside boss/Rogue territory where the camp truce cannot protect anyone.
                if (DangerZones.Any(zone => point.Settings.Name.IndexOf(zone, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                var anchorCollider = point.GetComponent<Collider>() ?? point.GetComponentInChildren<Collider>();
                anchors.Add(new KeyValuePair<string, Vector3>(point.Settings.Name, anchorCollider == null ? point.transform.position : anchorCollider.bounds.center));
            }
            if (anchors.Count == 0) return;
            log.LogInfo("Camp landmarks on " + current.LocationId + ": " + string.Join(", ", anchors.Select(pair => pair.Key)));
            var uses = anchors.ToDictionary(pair => pair.Key, pair => 0, StringComparer.Ordinal);
            var terrain = new RaidArrivalTerrain(current.LocationId, actor.gameObject.transform, requireNavigation: true);
            var used = new HashSet<string>(StringComparer.Ordinal);
            walkFrom = WalkOrigins();
            // Native quest zones (the game's own named places, e.g. "Jaeger's camp" on Woods) give each trader a spot
            // that suits them; exfil landmarks remain the fallback.
            var zones = new Dictionary<string, Vector3>(StringComparer.Ordinal);
            foreach (var trigger in UnityEngine.Object.FindObjectsOfType<EFT.Interactive.TriggerWithId>())
            {
                if (trigger == null || string.IsNullOrEmpty(trigger.Id) || zones.ContainsKey(trigger.Id)) continue;
                var zoneCollider = trigger.GetComponent<Collider>();
                zones[trigger.Id] = zoneCollider != null ? zoneCollider.bounds.center : trigger.transform.position;
            }
            foreach (var spot in NativeTraderRoster.All.Where(spot => string.Equals(spot.Map, current.LocationId, StringComparison.OrdinalIgnoreCase)))
            {
                foreach (string zone in spot.Zones ?? Array.Empty<string>())
                {
                    if (contacts.ContainsKey(spot.Id)) continue;
                    if (!zones.TryGetValue(zone, out var zoneCenter)) { log.LogInfo(spot.Name + ": quest place " + zone + " is not on this map."); continue; }
                    if (!TryPlaceCamp(current, actor, terrain, spot, zoneCenter, 1f, out var zoneDesk, true)) continue;
                    contacts[spot.Id] = zoneDesk;
                    if (spot.Id == Therapist) contact = zoneDesk;
                    log.LogInfo(spot.Name + "'s camp placed at quest place " + zone + " at " + zoneDesk.transform.position + " (walkable from " + lastReach + "/" + walkFrom.Count + " sampled player spawns)");
                }
                if (contacts.ContainsKey(spot.Id)) continue;
                if ((spot.Zones?.Length ?? 0) > 0) log.LogInfo(spot.Name + ": none of the preferred quest places (" + string.Join(", ", spot.Zones) + ") had safe, walkable ground; using exfil landmarks.");
                // Preferred landmark, else any unused one, so every trader always gets a camp.
                var choices = spot.Anchors.Select(name => anchors.FirstOrDefault(pair => pair.Key == name)).Where(pair => pair.Key != null && !used.Contains(pair.Key))
                    .Concat(anchors.Where(pair => !used.Contains(pair.Key))).ToList();
                foreach (var anchor in choices)
                {
                    if (!TryPlaceCamp(current, actor, terrain, spot, anchor.Value, 1f, out var desk)) continue;
                    used.Add(anchor.Key); uses[anchor.Key]++; contacts[spot.Id] = desk;
                    if (spot.Id == Therapist) contact = desk;
                    log.LogInfo(spot.Name + "'s camp placed near " + anchor.Key + " at " + desk.transform.position + " (walkable from " + lastReach + "/" + walkFrom.Count + " sampled player spawns)");
                    break;
                }
                // More traders than free landmarks: camp further out along a shared landmark's approach.
                for (int ring = 2; ring <= 4 && !contacts.ContainsKey(spot.Id); ring++)
                    foreach (var anchor in anchors.OrderBy(pair => uses[pair.Key]))   // spread over the least-used landmarks
                    {
                        if (!TryPlaceCamp(current, actor, terrain, spot, anchor.Value, ring, out var desk)) continue;
                        uses[anchor.Key]++; contacts[spot.Id] = desk;
                        log.LogInfo(spot.Name + "'s camp placed on the approach to " + anchor.Key + " at " + desk.transform.position + " (walkable from " + lastReach + "/" + walkFrom.Count + " sampled player spawns)");
                        break;
                    }
                if (!contacts.ContainsKey(spot.Id)) log.LogWarning("No safe ground for " + spot.Name + "'s camp on " + current.LocationId + ".");
            }
        }

        // Shoreline health resort (Sanitar + guards) and Lighthouse water-treatment/industrial zone (Rogues).
        // Stable, deterministic search pattern: 12 directions at 4, 6, 8 and 11 m (scaled by the ring spread).
        private static readonly Vector3[] CampOffsets = BuildOffsets(new[] { 4f, 6f, 8f, 11f });
        // Quest places are the spot itself: try right next to it first, then the usual rings.
        private static readonly Vector3[] ZoneOffsets = BuildOffsets(new[] { 2f, 3f, 4f, 6f, 8f, 11f, 14f });
        private static Vector3[] BuildOffsets(float[] radii)
        {
            var list = new List<Vector3>();
            foreach (float radius in radii)
                for (int step = 0; step < 12; step++)
                    list.Add(Quaternion.Euler(0, step * 30f + radius * 7f, 0) * Vector3.forward * radius);
            return list.ToArray();
        }

        private List<Vector3> walkFrom = new List<Vector3>();
        private int lastReach;

        // Up to 40 native player spawn points (spread over the map), snapped onto the NavMesh.
        private static List<Vector3> WalkOrigins()
        {
            var points = new List<Vector3>();
            var markers = UnityEngine.Object.FindObjectsOfType<EFT.Game.Spawning.SpawnPointMarker>()
                .Where(m => m?.SpawnPoint != null && (m.SpawnPoint.Categories & EFT.Game.Spawning.ESpawnCategoryMask.Player) != 0).ToList();
            int step = Math.Max(1, markers.Count / 40);
            for (int i = 0; i < markers.Count && points.Count < 40; i += step)
                if (UnityEngine.AI.NavMesh.SamplePosition(markers[i].SpawnPoint.Position, out var hit, 3f, UnityEngine.AI.NavMesh.AllAreas)) points.Add(hit.position);
            return points;
        }

        private bool Walkable(Vector3 visitor, out int reached)
        {
            reached = 0;
            if (walkFrom.Count == 0) return true;   // no navigation data for this map: keep the old ground checks only
            if (!UnityEngine.AI.NavMesh.SamplePosition(visitor, out var end, 2f, UnityEngine.AI.NavMesh.AllAreas)) return false;
            int needed = Math.Max(2, (walkFrom.Count + 9) / 10);
            var path = new UnityEngine.AI.NavMeshPath();
            foreach (var start in walkFrom)
            {
                if (UnityEngine.AI.NavMesh.CalculatePath(start, end.position, UnityEngine.AI.NavMesh.AllAreas, path) && path.status == UnityEngine.AI.NavMeshPathStatus.PathComplete)
                    reached++;
            }
            return reached >= needed;
        }

        private static bool Foliage(Collider collider)
        {
            // The ground itself (terrain slices) is not an obstacle; slope is limited by the ground ray instead.
            if (collider.GetType().Name == "TerrainCollider" || collider.name.StartsWith("Slice_", StringComparison.Ordinal)) return true;
            string name = collider.name;
            return name.IndexOf("Grass", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Bush", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Fern", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static readonly string[] DangerZones = { "Gym", "Adm Basement", "Resort", "Industrial", "Dorms" };

        private bool TryPlaceCamp(GameWorld current, Player actor, RaidArrivalTerrain terrain, TraderSpot spot, Vector3 anchorPosition, float spread, out GameObject desk, bool zone = false)
        {
            desk = null;
            // Stable, local offsets around a fixed native map landmark, never the player's spawn.
            int tried = 0, noGround = 0, blocked = 0, unreachable = 0;
            var blockedBy = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var offset in zone ? ZoneOffsets : CampOffsets)
            {
                tried++; bool grounded = false, roomy = false;
                var guess = anchorPosition + offset * spread;
                // Keep camps visibly separate from each other.
                if (contacts.Values.Any(other => other != null && Vector3.Distance(other.transform.position, guess) < 8f)) continue;
                // Quest places can be indoors (stores, workshops): probe from just above the zone, not from above the roof.
                var hits = Physics.RaycastAll(guess + Vector3.up * (zone ? 1.8f : 4f), Vector3.down, zone ? 14f : 10f,
                    LayersMaskController.PlayerCollisionsMask, QueryTriggerInteraction.Ignore);
                foreach (var hit in hits.OrderBy(value => value.distance))
                {
                    if (hit.normal.y < (zone ? .9f : .75f) || hit.collider.attachedRigidbody != null || hit.transform.IsChildOf(actor.gameObject.transform)) continue;
                    var feet = new WorldPosition { Map = current.LocationId, X = hit.point.x, Y = hit.point.y + .025f, Z = hit.point.z };
                    if (!terrain.VerifyStanding(feet)) continue;
                    grounded = true;
                    var center = new Vector3(feet.X, feet.Y + .4f, feet.Z);
                    // Room for the desk and the trader standing behind it.
                    // Grass/foliage colliders (e.g. Woods "TerrainGrass_*") are walked through in game and must not count.
                    var blockers = Physics.OverlapBox(center + Vector3.up * .5f, new Vector3(.9f, .9f, .9f), Quaternion.identity,
                        LayersMaskController.PlayerCollisionsMask, QueryTriggerInteraction.Ignore).Where(c => c != null && !Foliage(c)).ToArray();
                    if (blockers.Length != 0) { if (zone) foreach (var b in blockers.Take(2)) blockedBy[b.name] = blockedBy.TryGetValue(b.name, out int n) ? n + 1 : 1; continue; }
                    roomy = true;
                    var facing = Quaternion.LookRotation(Vector3.ProjectOnPlane(anchorPosition - center, Vector3.up).normalized + Vector3.forward * 1e-4f);
                    // Every camp must be reachable on foot: a complete native NavMesh path from several player spawns.
                    if (!Walkable(center + facing * new Vector3(0, 0, 1.6f), out int reached)) continue;
                    lastReach = reached;
                    // A plank trestle table: one solid box collider on the unscaled root (aim + blocking), visual parts below.
                    desk = new GameObject(spot.Name + "'s field task desk");
                    desk.transform.SetPositionAndRotation(center, facing);
                    var solid = desk.AddComponent<BoxCollider>(); solid.center = Vector3.zero; solid.size = new Vector3(1.3f, .8f, .72f);
                    TablePart(desk.transform, "Table top", new Vector3(0, .345f, 0), new Vector3(1.3f, .06f, .72f), SurfaceKind.Planks);
                    foreach (var corner in new[] { new Vector3(-.56f, 0, -.28f), new Vector3(.56f, 0, -.28f), new Vector3(-.56f, 0, .28f), new Vector3(.56f, 0, .28f) })
                        TablePart(desk.transform, "Table leg", corner + new Vector3(0, -.04f, 0), new Vector3(.07f, .72f, .07f), SurfaceKind.Logs);
                    TablePart(desk.transform, "Table stretcher", new Vector3(0, -.22f, 0), new Vector3(1.12f, .05f, .05f), SurfaceKind.Logs);
                    TablePart(desk.transform, "Supply crate", new Vector3(.38f, .55f, .06f), new Vector3(.36f, .26f, .3f), SurfaceKind.Crate);
                    // The trader stands behind the desk, facing the road; an invisible capsule makes them aimable/solid.
                    var stand = new GameObject(spot.Name);
                    stand.transform.position = new Vector3(feet.X, feet.Y, feet.Z) + facing * new Vector3(0, 0, -.85f);
                    // The native menu rig turns the body 180° (to face a menu camera); compensate so the trader
                    // faces the desk's visitor side. QA measured poser-forward · stand-forward = -1 before this.
                    stand.transform.rotation = facing * Quaternion.Euler(0, 180f, 0);
                    var body = stand.AddComponent<CapsuleCollider>(); body.center = new Vector3(0, .9f, 0); body.height = 1.8f; body.radius = .3f;
                    stand.transform.SetParent(desk.transform, true);
                    CampDressing.Dress(desk, spot, actor, log);
                    CampGoods.ReplaceAll(log);
                    Physics.SyncTransforms();
                    SpawnFigure(spot, stand.transform);
                    return true;
                }
                if (!grounded) noGround++; else if (!roomy) blocked++; else unreachable++;
            }
            if (zone) log.LogInfo(spot.Name + " quest place: " + tried + " spots tried, " + noGround + " without standable ground, " + blocked + " too cramped, " + unreachable + " not reachable on foot" + (blockedBy.Count == 0 ? "" : "; blocked by " + string.Join(", ", blockedBy.OrderByDescending(p => p.Value).Take(5).Select(p => p.Key + " x" + p.Value))) + ".");
            return false;
        }

        private static void TablePart(Transform root, string name, Vector3 local, Vector3 size, SurfaceKind kind)
        {
            var part = GameObject.CreatePrimitive(PrimitiveType.Cube);
            part.name = name;
            UnityEngine.Object.Destroy(part.GetComponent<Collider>());
            part.transform.SetParent(root, false);
            part.transform.localPosition = local; part.transform.localScale = size;
            SurvivalMaterials.Apply(part.GetComponent<Renderer>(), kind);
        }

        private async void SpawnFigure(TraderSpot spot, Transform stand)
        {
            var figure = await NativeTraderFigure.Spawn(spot, stand, log);
            if (figure == null) return;
            if (stand == null || disposed) { figure.Clear(); return; }
            figures.Add(figure);
            TraderIdle.Attach(stand, spot.Name.GetHashCode(), spot.Name);
            log.LogInfo(spot.Name + " is standing at their camp (native body).");
        }

        private void DestroyContacts()
        {
            foreach (var figure in figures) figure.Clear();
            figures.Clear();
            foreach (var desk in contacts.Values) if (desk != null) UnityEngine.Object.Destroy(desk);
            contacts.Clear(); contact = null;
        }

        private string AimedTrader()
        {
            var camera = RaidAim.CameraFor(player);
            if (camera == null || !RaidAim.TryHit(RaidAim.CenterRay(camera), player, 3f, out var hit)) return null;
            foreach (var pair in contacts)
                if (pair.Value != null && hit.collider.transform.IsChildOf(pair.Value.transform)) return pair.Key;
            return null;
        }

        // The camp whose supplies the shop shows (Therapist by default; the aimed camp when the shop opens).
        internal string ShopTrader { get; private set; } = Therapist;
        internal void SelectShop(string traderId) { if (NativeTraderRoster.Find(traderId) != null) ShopTrader = traderId; }
        private bool IsAimingAtContact() => contacts.TryGetValue(ShopTrader, out var desk) && desk != null && AimedTrader() == ShopTrader;

        internal bool CanPurchaseAtContact(GameWorld current, Player actor)
        {
            return !disposed && enabled.Value && !Busy && contacts.ContainsKey(ShopTrader) &&
                ReferenceEquals(world, current) && ReferenceEquals(player, actor) && current?.MainPlayer == actor &&
                actor?.HealthController?.IsAlive == true && IsAimingAtContact();
        }

        // Kept for the supplies shop's "Tasks" button and private QA: Therapist's pane.
        internal bool Open(GameWorld current, Player actor) => OpenFor(current, actor, Therapist);

        internal bool OpenFor(GameWorld current, Player actor, string traderId)
        {
            if (NativeTraderRoster.Find(traderId) == null) return false;
            if (disposed || Busy || template == null || pane != null || !ReferenceEquals(current, world) ||
                !ReferenceEquals(current.MainPlayer, actor) || actor.HealthController?.IsAlive != true ||
                !NativeCheckpointRestore.CanCheckpoint(current) || !TarkovApplication.Exist(out var app)) return false;
            var inventory = MonoBehaviourSingleton<CommonUI>.Instance.InventoryScreen;
            if (inventory.isActiveAndEnabled) return false;
            try
            {
                var trader = app.Session.GetTrader(traderId);
                if (trader == null) return false;
                var game = Singleton<AbstractGame>.Instance as LocalGame;
                if (game?.PlayerOwner?.Player != actor) return false;
                var settings = Singleton<GlobalConfiguration>.Instance.TradersSettings[traderId];
                wasAvailableInRaid = settings.AvailableInRaid; hasAvailabilityOverride = true; overrideTrader = traderId; activeTrader = traderId;
                settings.AvailableInRaid = true;
                actor.QuestController.Quests.LoadAll(); // Native prerequisites remain authoritative.
                game.PlayerOwner.TranslateInventoryScreenInput(ECommand.ToggleInventory);
                if (!inventory.isActiveAndEnabled) throw new InvalidOperationException("The native raid inventory did not open.");
                var context = ItemUiContext.Instance;
                var right = AccessTools.Field(typeof(ItemUiContext), "_rightPanelItem").GetValue(context) as EFT.InventoryLogic.CompoundItem[];
                var left = AccessTools.Field(typeof(ItemUiContext), "_leftPanelItem").GetValue(context);
                var stash = actor.InventoryController.Inventory.Stash;
                if (!ReferenceEquals(AccessTools.Field(typeof(ItemUiContext), "_inventoryController").GetValue(context), actor.InventoryController) ||
                    (stash != null && (ReferenceEquals(left, stash) || right?.Any(item => ReferenceEquals(item, stash)) == true)))
                    throw new InvalidOperationException("The task pane requires the live raid inventory without a menu stash root.");
                var clone = UnityEngine.Object.Instantiate(template, inventory.transform, false);
                pane = clone.GetComponent<QuestsScreen>();
                if (ReferenceEquals(AccessTools.Field(typeof(UIElement), "UI").GetValue(template.GetComponent<QuestsScreen>()),
                    AccessTools.Field(typeof(UIElement), "UI").GetValue(pane)))
                    throw new InvalidOperationException("The live task pane shares template disposables.");
                clone.name = NativeTraderRoster.NameOf(traderId) + " field tasks";
                var rect = (RectTransform)clone.transform;
                rect.anchorMin = Vector2.zero; rect.anchorMax = Vector2.one;
                rect.offsetMin = new Vector2(12, 0); rect.offsetMax = new Vector2(-12, -70); rect.localScale = Vector3.one;
                var background = new GameObject("Task background", typeof(RectTransform), typeof(Image));
                background.transform.SetParent(clone.transform, false); background.transform.SetAsFirstSibling();
                var back = (RectTransform)background.transform;
                back.anchorMin = Vector2.zero; back.anchorMax = Vector2.one; back.offsetMin = back.offsetMax = Vector2.zero;
                background.GetComponent<Image>().color = new Color(.06f, .065f, .06f, .98f);
                pane.Show(app.Session, actor.InventoryController, actor.QuestController, trader);
                player = actor; status = null; RestrictActions();
                log.LogInfo("Opened " + NativeTraderRoster.NameOf(traderId) + "'s native task pane against the living raid inventory.");
                RefreshAvailability();
                return true;
            }
            catch (Exception error)
            {
                log.LogWarning("Could not open world tasks: " + error.Message);
                ClosePane();
                (Singleton<AbstractGame>.Instance as LocalGame)?.PlayerOwner?.CloseInventoryIfOpen();
                return false;
            }
        }

        private bool Owns(Component view) => pane != null && view != null && view.transform.IsChildOf(pane.transform);

        private async void RefreshAvailability()
        {
            if (disposed || !enabled.Value || Busy || pane == null || !NativeQuestInventoryPrototype.AppliesTo(player?.Profile)) return;
            var current = world; var actor = player; var currentPane = pane;
            int generation = ++refreshGeneration;
            bool Current() => !disposed && enabled.Value && generation == refreshGeneration && ReferenceEquals(world, current) &&
                ReferenceEquals(player, actor) && ReferenceEquals(pane, currentPane) && currentPane != null &&
                ReferenceEquals(current?.MainPlayer, actor) && actor?.HealthController?.IsAlive == true;
            refreshing = true; status = "Refreshing tasks…"; RestrictActions();
            try
            {
                if (!checkpoint.TryCaptureImportantChange(current, actor))
                { status = "Tasks could not refresh until the current progress can be saved."; return; }
                var definitions = await NativeQuestAvailabilityClient.Fetch(current, actor, Current);
                if (!Current()) return;
                actor.QuestController.Quests.AddTemplates(definitions);
                while (Current())
                {
                    if (checkpoint.TryCaptureImportantChange(current, actor))
                    {
                        if (!TarkovApplication.Exist(out var app)) throw new InvalidOperationException("Native task session closed.");
                        currentPane.Close();
                        currentPane.Show(app.Session, actor.InventoryController, actor.QuestController, app.Session.GetTrader(activeTrader));
                        status = "Tasks refreshed and saved.";
                        log.LogInfo("Refreshed native quest availability at the field desk and saved it in the same world.");
                        return;
                    }
                    status = "Tasks refreshed. Waiting to save…";
                    await Task.Delay(5000);
                }
            }
            catch (Exception error)
            {
                if (Current()) { status = "Task refresh unavailable; existing tasks retained."; log.LogWarning("Field task refresh: " + error.Message); }
            }
            finally
            {
                if (generation == refreshGeneration) { refreshing = false; nextActionRefresh = 0; RestrictActions(); }
            }
        }
        private static void AfterHandoverWindow(HandoverQuestItemsWindow __instance, ItemController __4)
        {
            var owner = active;
            if (owner?.pane == null || !ReferenceEquals(__4, owner.player?.InventoryController)) return;
            try
            {
                foreach (var label in __instance.GetComponentsInChildren<Component>(true))
                {
                    if (label == null || label.GetType().Name != "TextMeshProUGUI") continue;
                    var text = label.GetType().GetProperty("text");
                    var value = text?.GetValue(label) as string;
                    if (value == null || !value.Contains("Items in stash selected")) continue;
                    if (!owner.handoverCaptions.ContainsKey(label)) owner.handoverCaptions.Add(label, value);
                    text.SetValue(label, value.Replace("Items in stash selected", "World inventory items selected"));
                }
            }
            catch (Exception error) { owner.log.LogWarning("Could not update the field hand-in caption: " + error.Message); }
        }
        private static bool BeforeStart(QuestView __instance)
        {
            if (active?.Owns(__instance) != true) return true;
            active.Accept(__instance); return false;
        }
        private static bool BeforeFinish(QuestView __instance)
        {
            if (active?.Owns(__instance) != true) return true;
            var quest = AccessTools.Field(typeof(QuestView), "_quest").GetValue(__instance) as Quest;
            return !active.Busy && CanFinish(quest, active.player?.Profile) &&
                active.checkpoint.CanCaptureImportantChange(active.world, active.player);
        }

        private static bool BeforeNativeFinish(QuestControllerClientLocalGame __instance, Quest __0,
            ref Task<QuestFinishResult> __result, out CompletionAttempt __state)
        {
            __state = null;
            var actor = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance?.MainPlayer : null;
            if (actor == null || !actor.IsYourPlayer || !ReferenceEquals(__instance, actor.QuestController) ||
                !SurvivalProfile.Matches(actor.ProfileId)) return true;
            var owner = active;
            if (owner?.pane == null || owner.Busy || !ReferenceEquals(owner.player, actor) ||
                __0?.Template?.TraderId != owner.activeTrader || !CanFinish(__0, actor.Profile) ||
                !actor.QuestController.Quests.Any(quest => ReferenceEquals(quest, __0)) ||
                !owner.checkpoint.TryCaptureImportantChange(owner.world, actor))
            {
                QuestFinishResult denied = new Diz.LanguageExtensions.StringError(
                    "Complete a supported ready task at the field desk with a writable Survival save.");
                __result = Task.FromResult(denied);
                return false;
            }
            __state = new CompletionAttempt { Owner = owner, Player = actor, World = owner.world, Quest = __0 };
            owner.saving = true; owner.status = "Completing task…";
            return true;
        }

        private static bool CanFinish(Quest quest, Profile profile)
        {
            if (quest?.QuestStatus != EQuestStatus.AvailableForFinish || profile?.Info == null ||
                !quest.Rewards.TryGetValue(EQuestStatus.Success, out var rewards) || rewards == null) return false;
            double experience = 0;
            foreach (var reward in rewards)
            {
                if (reward == null || float.IsNaN(reward.value) || float.IsInfinity(reward.value)) return false;
                switch (reward.type)
                {
                    case ERewardType.Experience:
                        if (reward.value < 0) return false;
                        experience += reward.value;
                        break;
                    case ERewardType.Item:
                        if (reward.items == null || reward.items.Length == 0) return false;
                        break;
                    case ERewardType.TraderStanding:
                        if (string.IsNullOrEmpty(reward.target) || profile.TradersInfo == null ||
                            !profile.TradersInfo.ContainsKey(reward.target) || profile.TradersInfo[reward.target] == null) return false;
                        break;
                    default: return false;
                }
            }
            return profile.Info.Experience >= 0 && experience <= int.MaxValue - (double)profile.Info.Experience;
        }

        private static void AfterNativeFinish(CompletionAttempt __state, ref Task<QuestFinishResult> __result)
        {
            if (__state != null) __result = __state.Owner.SaveCompletion(__result, __state);
        }

        private static Exception FailedNativeFinish(Exception __exception, CompletionAttempt __state)
        {
            if (__exception != null && __state != null)
            {
                __state.Owner.saving = false;
                __state.Owner.status = "The task could not be completed. Try again.";
                __state.Owner.log.LogWarning("Native completion threw: " + __exception.Message);
            }
            return __exception;
        }

        private async Task<QuestFinishResult> SaveCompletion(Task<QuestFinishResult> operation, CompletionAttempt attempt)
        {
            bool committed = false;
            try
            {
                var result = await operation;
                if (result.Failed)
                {
                    status = result.Error is NoFreeSpaceError ? "Make room in your carried inventory for all rewards." : "The task could not be completed.";
                    return result;
                }
                if (attempt.Quest.QuestStatus != EQuestStatus.Success)
                    throw new InvalidOperationException("Native completion returned without committing its quest status.");
                // Rewards go straight onto the player; fold new cash stacks into existing ones so
                // completions do not eat carried cells (no stash in Survival). Value is conserved.
                try
                {
                    int merged = await NativeCurrencyStacks.Consolidate(attempt.Player);
                    if (merged > 0) log.LogInfo("Merged " + merged + " reward currency stack(s) into existing carried stacks.");
                }
                catch (Exception error) { log.LogWarning("Reward currency merge skipped: " + error.Message); }
                while (!disposed && ReferenceEquals(world, attempt.World) && attempt.World.MainPlayer == attempt.Player &&
                    attempt.Player.HealthController.IsAlive)
                {
                    if (checkpoint.TryCaptureImportantChange(attempt.World, attempt.Player))
                    {
                        status = "Task completed. Rewards saved.";
                        log.LogInfo("World task completion checkpoint committed with reward items, XP, standing and journal together.");
                        committed = true;
                        return result;
                    }
                    status = "Task completed. Waiting to save rewards…";
                    await Task.Delay(5000);
                }
                QuestFinishResult changed = new Diz.LanguageExtensions.StringError("The world changed before rewards could be acknowledged saved.");
                return changed;
            }
            finally { saving = false; RestrictActions(); if (committed) RefreshAvailability(); }
        }

        private sealed class CompletionAttempt
        {
            public NativeWorldTraderTasks Owner;
            public Player Player;
            public GameWorld World;
            public Quest Quest;
        }
        private static bool BeforeHandover(QuestObjectiveView __instance)
        {
            if (active?.Owns(__instance) != true) return true;
            return !active.Busy && ObjectiveCondition(__instance) is ConditionHandoverItem &&
                active.checkpoint.CanCaptureImportantChange(active.world, active.player);
        }

        private static bool BeforeNativeHandover(QuestControllerClientLocalGame __instance, Quest __0,
            ConditionItem __1, Item[] __2, ref Task<IResult> __result, out HandoverAttempt __state)
        {
            __state = null;
            var owner = active;
            if (owner?.player == null || !ReferenceEquals(__instance, owner.player.QuestController)) return true;
            if (owner.pane == null || owner.Busy || __0?.Template?.TraderId != owner.activeTrader ||
                __0.QuestStatus != EQuestStatus.Started || !(__1 is ConditionHandoverItem) ||
                !__0.ProgressCheckers.ContainsKey(__1) ||
                __0.ProgressCheckers[__1].CurrentValue >= __1.value ||
                !owner.player.QuestController.Quests.Any(quest => ReferenceEquals(quest, __0)) ||
                !owner.WorldSelection(__2) || !owner.EligibleSelection(__0, __1, __2) ||
                !owner.checkpoint.TryCaptureImportantChange(owner.world, owner.player))
            {
                owner.status = "Bring the required items (found in raid - not bought - searched, in your pockets, rig or bag) to hand them in.";
                __result = new FailedResult("Bring the required items (found in raid - not bought - searched, in your pockets, rig or bag) to this trader's desk to hand them in.", 0).Task;
                return false;
            }
            __state = new HandoverAttempt { Owner = owner, Player = owner.player, World = owner.world };
            owner.saving = true; owner.status = "Saving hand-in…";
            return true;
        }

        private bool WorldSelection(Item[] selected)
        {
            if (selected == null || selected.Length == 0 || selected.Length > 8192 || selected.Any(item => item == null)) return false;
            var carried = player.InventoryController.Inventory.Equipment.GetAllItems().ToDictionary(item => item.Id);
            if (selected.Any(item => !carried.ContainsKey(item.Id)))
                foreach (var item in NativeQuestInventoryPrototype.HandInItemsIfQa(player.Profile) ?? Array.Empty<Item>())
                    carried.Add(item.Id, item);
            var seen = new HashSet<MongoID>();
            return selected.All(item => seen.Add(item.Id) && carried.TryGetValue(item.Id, out var actual) &&
                actual.TemplateId == item.TemplateId && item.StackObjectsCount > 0 &&
                item.StackObjectsCount <= actual.StackObjectsCount);
        }

        private bool EligibleSelection(Quest quest, ConditionItem condition, Item[] selected)
        {
            var eligible = QuestController.GetItemsForCondition(player.InventoryController.Inventory, condition)
                .Select(item => item.Id).ToHashSet();
            return selected.All(item => eligible.Contains(item.Id)) &&
                selected.Sum(item => (long)item.StackObjectsCount) <= condition.value - quest.ProgressCheckers[condition].CurrentValue;
        }

        private static void AfterNativeHandover(HandoverAttempt __state, ref Task<IResult> __result)
        {
            if (__state != null) __result = __state.Owner.SaveHandover(__result, __state);
        }

        private static Exception FailedNativeHandover(Exception __exception, HandoverAttempt __state)
        {
            if (__exception != null && __state != null)
            {
                __state.Owner.saving = false;
                __state.Owner.status = "The items could not be handed in. Try again.";
                __state.Owner.log.LogWarning("Native hand-in threw before completion: " + __exception.Message);
            }
            return __exception;
        }

        private async Task<IResult> SaveHandover(Task<IResult> operation, HandoverAttempt attempt)
        {
            try
            {
                var result = await operation;
                if (result.Failed) { status = "The selected items could not be handed in."; return result; }
                while (!disposed && ReferenceEquals(world, attempt.World) && attempt.World.MainPlayer == attempt.Player &&
                    attempt.Player.HealthController.IsAlive)
                {
                    if (checkpoint.TryCaptureImportantChange(attempt.World, attempt.Player))
                    {
                        status = "Items handed in and saved.";
                        log.LogInfo("World task hand-in checkpoint committed with inventory and journal together.");
                        return result;
                    }
                    status = "Items handed in. Waiting to save…";
                    await Task.Delay(5000);
                }
                return new FailedResult("Something changed before the hand-in was saved. Check your items and try again.", 0);
            }
            finally { saving = false; RestrictActions(); }
        }

        private sealed class HandoverAttempt
        {
            public NativeWorldTraderTasks Owner;
            public Player Player;
            public GameWorld World;
        }

        private static bool CanAccept(Quest quest) => quest?.QuestStatus == EQuestStatus.AvailableForStart &&
            (!quest.Rewards.TryGetValue(EQuestStatus.Started, out var rewards) || rewards.Count == 0);

        private static Condition ObjectiveCondition(QuestObjectiveView view) =>
            AccessTools.Field(typeof(QuestObjectiveView), "Condition").GetValue(view) as Condition;

        private void RestrictActions()
        {
            if (pane == null) return;
            if (!Busy && Time.realtimeSinceStartup < nextActionRefresh) return;
            nextActionRefresh = Time.realtimeSinceStartup + .2f;
            var view = AccessTools.Field(typeof(QuestsScreen), "_questView").GetValue(pane) as QuestView;
            if (view == null) return;
            var quest = AccessTools.Field(typeof(QuestView), "_quest").GetValue(view) as Quest;
            if (!Busy && quest?.QuestStatus == EQuestStatus.AvailableForFinish && !CanFinish(quest, player?.Profile))
                status = "This task's rewards aren't available yet.";
            var button = AccessTools.Field(typeof(QuestView), "_button").GetValue(view) as DefaultUIButton;
            if (button != null) button.Interactable = !Busy && (CanAccept(quest) || CanFinish(quest, player?.Profile)) &&
                checkpoint.CanCaptureImportantChange(world, player);
            var reroll = AccessTools.Field(typeof(QuestView), "_buttonReRoll").GetValue(view) as DefaultUIButton;
            if (reroll != null) reroll.Interactable = false;
            var objectives = AccessTools.Field(typeof(QuestView), "_objectivesBlock").GetValue(view) as Component;
            if (objectives != null)
                foreach (var objective in objectives.GetComponentsInChildren<QuestObjectiveView>(true))
                {
                    var handover = AccessTools.Field(typeof(QuestObjectiveView), "_handoverButton").GetValue(objective) as DefaultUIButton;
                    if (handover == null) continue;
                    var condition = ObjectiveCondition(objective) as ConditionHandoverItem;
                    var progress = AccessTools.Field(typeof(QuestObjectiveView), "ConditionProgressChecker").GetValue(objective) as ConditionProgressChecker;
                    handover.Interactable = !Busy && quest?.QuestStatus == EQuestStatus.Started && condition != null &&
                        progress != null && progress.CurrentValue < condition.value &&
                        checkpoint.CanCaptureImportantChange(world, player) &&
                        QuestController.GetItemsForCondition(player.InventoryController.Inventory, condition)
                            .Any(item => WorldSelection(new[] { item }));
                }
        }

        private async void Accept(QuestView view)
        {
            var actor = player; var current = world;
            var quest = AccessTools.Field(typeof(QuestView), "_quest").GetValue(view) as Quest;
            if (Busy || !CanAccept(quest) || !checkpoint.CanCaptureImportantChange(current, actor)) return;
            saving = true; status = "Saving task…"; RestrictActions();
            bool committed = false;
            try
            {
                var result = await actor.QuestController.AcceptQuest(quest, false);
                if (result.Failed) { status = "The task could not be accepted."; return; }
                while (!disposed && ReferenceEquals(world, current) && current?.MainPlayer == actor && actor.HealthController.IsAlive)
                {
                    if (checkpoint.TryCaptureImportantChange(current, actor))
                    { status = "Task accepted and saved."; log.LogInfo("World task acceptance checkpoint committed."); committed = true; return; }
                    status = "Task accepted. Waiting to save…";
                    await Task.Delay(5000);
                }
            }
            catch (Exception error) { status = "Task save pending."; log.LogWarning("World task acceptance failed: " + error.Message); }
            finally { saving = false; RestrictActions(); if (committed) RefreshAvailability(); }
        }

        private void ClosePane()
        {
            if (pane != null || refreshing) { refreshGeneration++; refreshing = false; }
            foreach (var caption in handoverCaptions)
                if (caption.Key != null) caption.Key.GetType().GetProperty("text")?.SetValue(caption.Key, caption.Value);
            handoverCaptions.Clear();
            if (pane != null) { pane.Close(); UnityEngine.Object.Destroy(pane.gameObject); pane = null; }
            if (hasAvailabilityOverride && Singleton<GlobalConfiguration>.Instantiated &&
                overrideTrader != null && Singleton<GlobalConfiguration>.Instance.TradersSettings.TryGetValue(overrideTrader, out var settings))
                settings.AvailableInRaid = wasAvailableInRaid;
            hasAvailabilityOverride = false; overrideTrader = null;
        }

        public void Draw()
        {
            if (!enabled.Value) return;
            truce.Draw();
            shop.Draw();
            if (shop.IsOpen) return;
            if (pane != null)
            {
                GUI.Label(new Rect(26, 47, 800, 24), NativeTraderRoster.NameOf(activeTrader) + " — field tasks" + (status == null ? "" : "  |  " + status));
                return;
            }
            string aimed = contacts.Count != 0 && player != null && Cursor.lockState == CursorLockMode.Locked ? AimedTrader() : null;
            if (aimed != null)
                GUI.Label(new Rect(Screen.width / 2f - 200, Screen.height / 2f + 45, 400, 26), NativeTraderRoster.NameOf(aimed) + "  —  talk  [" + interact.Value + "]");
        }

        public void Dispose()
        {
            disposed = true; shop.Dispose(); ClosePane();
            DestroyContacts();
            if (template != null) UnityEngine.Object.Destroy(template);
            if (ReferenceEquals(active, this)) active = null;
        }
    }
}
