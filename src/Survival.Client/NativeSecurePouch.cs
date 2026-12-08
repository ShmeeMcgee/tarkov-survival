using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // The native 2x2 Waist pouch, its contents and pocket special-slot items survive death when enabled.
    // Other carried gear is lost. Only this exact secure-container template is protected,
    // so another secure container cannot be used to keep more.
    internal static class NativeSecurePouch
    {
        internal const string WaistPouch = "5732ee6a24597719ae0c0281";
        private static ConfigEntry<bool> enabled;
        private static float nextStarterCheck;

        internal static void Configure(ConfigFile config) =>
            enabled = config.Bind("Survival", "KeepWaistPouchOnDeath", true,
                "Keep the Waist pouch (and everything in it) and your special-slot items when you die. Everything else you carry is lost.");

        internal static bool PreservationEnabled(Player player)
        {
            if (enabled?.Value != true || player == null || !player.IsYourPlayer || !SurvivalProfile.Matches(player.ProfileId)) return false;
            var pouch = player.InventoryController?.Inventory?.Equipment?.GetSlot(EquipmentSlot.SecuredContainer)?.ContainedItem;
            return pouch != null && pouch.TemplateId.ToString() == WaistPouch;
        }

        // Starter admission for existing characters created before the pouch existed: an empty secure slot receives a
        // fresh native Waist pouch, published through an important checkpoint so the grant is durable and observed.
        internal static void EnsureStarter(GameWorld world, Player player, NativeCheckpointProbe checkpoint, ManualLogSource log)
        {
            if (enabled?.Value != true || Time.realtimeSinceStartup < nextStarterCheck) return;
            nextStarterCheck = Time.realtimeSinceStartup + 5f;
            if (world == null || player == null || !player.IsYourPlayer || player.HealthController?.IsAlive != true ||
                player.Side == EPlayerSide.Savage || !SurvivalProfile.Matches(player.ProfileId) || checkpoint == null ||
                !checkpoint.CanCaptureImportantChange(world, player)) return;
            var slot = player.InventoryController.Inventory.Equipment.GetSlot(EquipmentSlot.SecuredContainer);
            if (slot == null || slot.ContainedItem != null) return;
            var factory = Singleton<ItemFactory>.Instance;
            var pouch = factory.CreateItem(factory.NextId, WaistPouch, null);
            if (slot.AddWithoutRestrictions(pouch).Failed) { log.LogWarning("The starting Waist pouch could not be fitted."); return; }
            (player.InventoryController.SearchController as IPlayerSearchController)?.SetItemAsKnown(pouch, false);
            if (pouch is SearchableItem searchable && player.InventoryController.SearchController is IPlayerSearchController search && !search.IsSearched(searchable))
                search.SetItemAsSearched(searchable);
            if (checkpoint.TryCaptureImportantChange(world, player))
                log.LogInfo("Gave the Survival character their starting Waist pouch (kept on death with its contents).");
            else
            {
                slot.RemoveItem();
                log.LogWarning("The starting Waist pouch could not be saved yet; it will be offered again.");
            }
        }

        // Like Rust's rock: every new life starts with a hatchet (Camper axe) in the melee slot, so you can chop wood
        // straight away. It is a normal item: lost on death like everything outside the Waist pouch.
        internal const string StarterHatchet = "5c012ffc0db834001d23f03f";
        internal static void AddStarterHatchet(InventoryEquipment equipment)
        {
            var slot = equipment?.GetSlot(EquipmentSlot.Scabbard);
            if (slot == null || slot.ContainedItem != null) return;
            var factory = Singleton<ItemFactory>.Instance;
            var axe = factory.CreateItem(factory.NextId, StarterHatchet, null);
            if (axe == null || slot.AddWithoutRestrictions(axe).Failed)
                throw new InvalidDataException("Could not give the starter hatchet.");
        }

        internal static InventoryEquipment CreateReplacement(InventoryEquipment previous, IReadOnlyList<ItemRecord> retained)
        {
            var pocketTemplate = previous?.GetSlot(EquipmentSlot.Pockets)?.ContainedItem?.TemplateId;
            if (pocketTemplate == null) throw new InvalidDataException("Replacement equipment requires native pockets.");
            var factory = Singleton<ItemFactory>.Instance;
            var empty = (InventoryEquipment)factory.CreateItem(factory.NextId, previous.TemplateId, null);
            var pockets = factory.CreateItem(factory.NextId, pocketTemplate.Value, null);
            if (empty.GetSlot(EquipmentSlot.Pockets).AddWithoutRestrictions(pockets).Failed)
                throw new InvalidDataException("Could not create fresh intrinsic pockets.");
            AddStarterHatchet(empty);
            SoftDeathKit.Give(empty, factory);   // Soft edition only (Dec 7): pistol, chest rig, backpack
            if (retained == null) return empty;
            SecurePouchSnapshot.Validate(retained);
            var records = FlatItemRecords.Read(NativeInventorySnapshot.Capture(empty)).ToList();
            // The pouch goes back into the secured slot; special-slot items (compass, markers...) into the same special
            // slot of the fresh pockets.
            string pocketsId = pockets.Id.ToString();
            foreach (var item in retained)
                records.Add(new ItemRecord
                {
                    Id = item.Id, TemplateId = item.TemplateId,
                    ParentId = item.ParentId ?? (SecurePouchSnapshot.IsSpecialSlot(item.AddressJson) ? pocketsId : empty.Id.ToString()),
                    AddressJson = item.AddressJson, NativeStateJson = item.NativeStateJson
                });
            var restored = NativeInventorySnapshot.RestoreDetached(FlatItemRecords.Write(records), empty.Id) as InventoryEquipment;
            if (restored == null || restored.Owner != null) throw new InvalidDataException("Tarkov rejected detached protected replacement equipment.");
            NativeInventorySnapshot.RestoreRecordedSessionFlags(records, restored);
            string observed = NativeInventorySnapshot.Capture(restored);
            NativeInventorySnapshot.VerifyMatch(records, observed);
            SecurePouchSnapshot.VerifyRestored(retained, FlatItemRecords.Read(observed));
            // Pocket grids start empty; only the kept special-slot items may be inside the fresh pockets.
            var keptIds = new HashSet<string>(retained.Select(item => item.Id), StringComparer.Ordinal);
            if (restored.GetSlot(EquipmentSlot.Pockets).ContainedItem.GetAllItems().Skip(1).Any(item => !keptIds.Contains(item.Id.ToString())))
                throw new InvalidDataException("Replacement pockets must be empty.");
            return restored;
        }
    }
}
