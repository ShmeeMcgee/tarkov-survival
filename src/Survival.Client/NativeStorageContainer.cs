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
            if (Vector3.Distance(player.Position, center) < .9f ||
                Physics.CheckBox(center, extent, Quaternion.identity, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore))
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
                box.name = "Tarkov Survival Toolbox Prototype";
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

                LootItem.CreateLootContainer(native, item, "Wood storage prototype", world, id);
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

    // Storage box lid (Claude, Nov 24): a plank lid on the box top, hinged at the back, that swings open while the box's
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

        private void OnDestroy() { if (pivot != null) UnityEngine.Object.Destroy(pivot); }
    }
}
