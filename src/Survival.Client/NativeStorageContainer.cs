using System;
using System.Collections.Generic;
using System.IO;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using UnityEngine;

namespace TarkovSurvival.Client
{
    internal sealed class NativeStorageContainer
    {
        private const string ToolboxTemplate = NativeStorageInventory.Template;
        public const float PlacementRange = 4f;
        private const float MaximumSupportVariation = .14f;
        private static readonly Vector3 Size = new Vector3(BaseMarkerStore.StorageWidth,
            BaseMarkerStore.StorageHeight, BaseMarkerStore.StorageDepth);
        private readonly GameWorld world;
        private readonly LootableContainer container;

        // Opens the lid (and plays the open sound) while the box's inventory screen is up.
        internal void ShowOpened() { if (container != null) container.GetComponent<StorageLid>()?.Open(); }

        private NativeStorageContainer(GameWorld world, LootableContainer container)
        {
            this.world = world;
            this.container = container;
        }

        public Item Root => container.ItemOwner.RootItem;
        public ItemController Owner => container.ItemOwner;

        public bool Matches(LootableContainer candidate) => container != null && container == candidate;
        // The collider the player is aiming at belongs to this box.
        internal bool Owns(GameObject target) => container != null && target != null &&
            (target == container.gameObject || target.transform.IsChildOf(container.transform) || container.transform.IsChildOf(target.transform));
        internal Vector3 Centre => container != null ? container.transform.position : Vector3.zero;

        public void SetTestAccess(bool enabled)
        {
            if (container == null || container.ItemOwner == null)
                return;
            container.NoInteractionsAllowed = !enabled;
            container.ItemOwner.Locked = !enabled;
            container.ItemOwner.UpdateLockedStatus();
        }

        public static bool TryPlacement(GameWorld world, Camera camera, out WorldPosition position, out string reason)
        {
            position = null;
            var player = world?.MainPlayer;
            if (player == null || camera == null ||
                !RaidAim.TryHit(RaidAim.CenterRay(camera), player, PlacementRange, out var floor))
            {
                reason = "No surface in reach.";
                return false;
            }
            if (!CanSupportBox(floor))
            {
                reason = "The aimed surface is steep or movable.";
                return false;
            }

            var extent = Size * .5f;
            float highest = floor.point.y;
            float lowest = highest;
            for (int x = -1; x <= 1; x += 2)
                for (int z = -1; z <= 1; z += 2)
                {
                    var corner = floor.point + new Vector3(x * extent.x, MaximumSupportVariation, z * extent.z);
                    if (!RaidAim.TryHit(new Ray(corner, Vector3.down), player, MaximumSupportVariation * 2, out var support) ||
                        !CanSupportBox(support))
                    {
                        reason = "A corner of the storage box would have nothing under it - find flatter ground.";
                        return false;
                    }
                    highest = Mathf.Max(highest, support.point.y);
                    lowest = Mathf.Min(lowest, support.point.y);
                }
            if (highest - lowest > MaximumSupportVariation)
            {
                reason = "The ground is too uneven for the storage box here.";
                return false;
            }
            var center = new Vector3(floor.point.x, highest + extent.y + .02f, floor.point.z);
            reason = RoadGuard.Problem(center, new Vector2(extent.x, extent.z).magnitude);
            if (reason != null) return false;
            if (Vector3.Distance(player.Position, center) < .9f ||
                System.Linq.Enumerable.Any(Physics.OverlapBox(center, extent, Quaternion.identity, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore), other => !RaidAim.IsWater(other)))
            {
                reason = "Something is in the way of the storage box, or you are standing too close.";
                return false;
            }

            position = new WorldPosition { Map = world.LocationId, X = center.x, Y = center.y, Z = center.z };
            reason = null;
            return true;
        }

        private static bool CanSupportBox(RaycastHit floor) =>
            floor.collider.attachedRigidbody == null && floor.normal.y >= .85f;

        private static Item CreateEmptyRoot(string id)
        {
            var root = Singleton<ItemFactory>.Instance.CreateItem(id, ToolboxTemplate, null);
            NativeStorageInventory.PrepareEmptyRoot(root);
            return root;
        }

        public static NativeStorageContainer SpawnLocked(GameWorld world, WorldPosition position, string id,
                                                         IReadOnlyList<ItemRecord> savedItems = null)
        {
            if (world == null || position == null || position.Map != world.LocationId ||
                !Singleton<ItemFactory>.Instantiated)
                throw new InvalidOperationException("The storage box requires the active map and item database.");
            if (world.FindOwnerById(id) != null)
                throw new InvalidOperationException("An inventory owner with the saved box ID already exists.");
            var item = savedItems == null ? CreateEmptyRoot(id) : NativeStorageInventory.Restore(savedItems, id, null);
            bool current = item is CompoundItem sized && sized.Grids?.Length == 1 && sized.Grids[0].GridWidth == BaseMarkerStore.StorageColumns && sized.Grids[0].GridHeight == BaseMarkerStore.StorageRows;
            bool legacy = item is CompoundItem old && old.Grids?.Length == 1 && old.Grids[0].GridWidth == NativeStorageInventory.LegacyColumns && old.Grids[0].GridHeight == NativeStorageInventory.LegacyRows;
            if (item.TemplateId.ToString() != ToolboxTemplate || !(item is CompoundItem compound) || compound.Grids?.Length != 1 || !(current || legacy))
                throw new InvalidDataException("The toolbox has an unexpected template or inventory layout.");
            int interactionLayer = LayerMask.NameToLayer("Interactive");
            if (interactionLayer < 0)
                throw new InvalidOperationException("The native interaction layer is unavailable.");

            var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
            LootableContainer native = null;
            try
            {
                box.SetActive(false);
                box.name = "Tarkov Survival Storage Box";
                box.layer = interactionLayer;
                box.transform.position = new Vector3(position.X, position.Y, position.Z);
                box.transform.localScale = Size;
                native = box.AddComponent<LootableContainer>();
                native.Collider = box.GetComponent<Collider>();
                native.Id = id;
                native.Template = ToolboxTemplate;
                native.IsAlwaysLootable = true;
                native.SpawnType = ELootableContainerSpawnType.CanBeEmpty;
                native.NoInteractionsAllowed = true;
                native.interactWithoutAnimation = true;
                native._doorState = EDoorState.Open;
                native.InitialDoorState = EDoorState.Open;

                LootItem.CreateLootContainer(native, item, "Storage box", world, id);
                if (!native.IsInitialized || !ReferenceEquals(world.FindOwnerById(id), native.ItemOwner))
                    throw new InvalidOperationException("The world did not register the toolbox inventory owner.");
                native.ItemOwner.Locked = true;
                SurvivalMaterials.Apply(box.GetComponent<Renderer>(), SurfaceKind.Crate);
                box.AddComponent<StorageLid>();
                box.SetActive(true);
                return new NativeStorageContainer(world, native);
            }
            catch
            {
                if (native != null && native.ItemOwner != null && world.LootList.Contains(native))
                    world.DestroyLoot(native);
                if (box != null)
                    UnityEngine.Object.Destroy(box);
                throw;
            }
        }

        public void Remove()
        {
            if (container == null)
                return;
            var box = container.gameObject;
            if (world != null && world.LootList.Contains(container))
                world.DestroyLoot(container);
            if (box != null)
                UnityEngine.Object.Destroy(box);
        }
    }

    // Storage box lid (Nov 24): a plank lid on the box top, hinged at the back, that swings open while the box's
    // inventory screen is showing and closes after, with Tarkov's container sound and a wooden creak. A separate object
    // (not a child) so the box's non-uniform scale can't shear it; destroyed with the box.
    internal sealed class StorageLid : MonoBehaviour
    {
        private GameObject pivot; private float angle, target, openedAt; private bool watching;
        internal static int Opens;   // QA counter
        internal static float LastAngle;

        private void Start()
        {
            var size = transform.localScale;
            pivot = new GameObject("Storage lid hinge");
            pivot.transform.position = transform.position + new Vector3(0, size.y * .5f + .02f, -size.z * .5f);
            var lid = GameObject.CreatePrimitive(PrimitiveType.Cube);
            lid.name = "Storage lid";
            UnityEngine.Object.Destroy(lid.GetComponent<Collider>());
            lid.transform.SetParent(pivot.transform, false);
            lid.transform.localPosition = new Vector3(0, 0, size.z * .5f + .01f);
            lid.transform.localScale = new Vector3(size.x + .04f, .04f, size.z + .04f);
            SurvivalMaterials.Apply(lid.GetComponent<Renderer>(), SurfaceKind.Planks);

            // Dressing (Dec 2): corner posts, a base skirt, two iron straps that run up the front and over the lid, a
            // latch and side handles. Plain cubes without colliders on an unscaled root, so nothing shears or blocks.
            trim = new GameObject("Storage box trim");
            trim.transform.position = transform.position;
            float hx = size.x * .5f, hy = size.y * .5f, hz = size.z * .5f;
            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sz = -1; sz <= 1; sz += 2)
                    Trim(trim.transform, "Corner post", new Vector3(sx * hx, .005f, sz * hz), new Vector3(.055f, size.y + .01f, .055f), false);
                Trim(trim.transform, "Iron strap", new Vector3(sx * size.x * .27f, 0, hz + .007f), new Vector3(.05f, size.y, .014f), true);
                Trim(pivot.transform, "Iron strap", new Vector3(sx * size.x * .27f, .022f, hz + .01f), new Vector3(.05f, .014f, size.z + .05f), true);
                Trim(trim.transform, "Handle", new Vector3(sx * (hx + .014f), hy * .3f, 0), new Vector3(.028f, .035f, .17f), true);
                Trim(trim.transform, "Skirt board", new Vector3(0, -hy + .04f, sx * (hz + .006f)), new Vector3(size.x + .03f, .08f, .026f), false);
            }
            Trim(trim.transform, "Latch", new Vector3(0, hy - .075f, hz + .014f), new Vector3(.085f, .11f, .022f), true);
            Trim(pivot.transform, "Latch hasp", new Vector3(0, -.02f, size.z + .034f), new Vector3(.06f, .07f, .016f), true);
        }

        private GameObject trim;
        private static Texture2D iron;
        private static void Trim(Transform parent, string name, Vector3 at, Vector3 size, bool ironwork)
        {
            var part = GameObject.CreatePrimitive(PrimitiveType.Cube);
            part.name = name;
            var collider = part.GetComponent<Collider>(); if (collider != null) UnityEngine.Object.Destroy(collider);
            part.transform.SetParent(parent, false);
            part.transform.localPosition = at; part.transform.localScale = size;
            if (!ironwork) { SurvivalMaterials.Apply(part.GetComponent<Renderer>(), SurfaceKind.Logs); return; }
            if (iron == null)
            {
                iron = new Texture2D(1, 1, TextureFormat.RGBA32, false) { name = "Tarkov Survival iron" };
                iron.SetPixel(0, 0, new Color(.13f, .12f, .11f)); iron.Apply();
            }
            SurvivalMaterials.ApplySolid(part.GetComponent<Renderer>(), iron);
        }

        internal void Open()
        {
            target = 75f; watching = false; openedAt = Time.time; Opens++;
            SurvivalFeedback.Sound(EFT.UI.EUISoundType.MenuOpenContainer);
            SurvivalFeedback.Door(transform.position, true);
        }

        private void Update()
        {
            if (pivot == null) return;
            if (target > 0)
            {
                bool screen = false;
                try { screen = MonoBehaviourSingleton<EFT.UI.CommonUI>.Instance.InventoryScreen.isActiveAndEnabled; } catch { }
                if (screen) watching = true;
                else if (watching || Time.time - openedAt > 4f) { target = 0; watching = false; SurvivalFeedback.Door(transform.position, false); }
            }
            angle = Mathf.MoveTowards(angle, target, Time.deltaTime * 220f);
            LastAngle = angle;
            pivot.transform.rotation = Quaternion.Euler(-angle, 0, 0);
        }

        private void OnDestroy() { if (pivot != null) UnityEngine.Object.Destroy(pivot); if (trim != null) UnityEngine.Object.Destroy(trim); }
    }
}
