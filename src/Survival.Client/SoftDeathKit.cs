using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;
using Comfort.Common;
using Diz.Jobs;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Soft edition only (Shmees, Dec 7 2026): after a death the character comes back with the axe plus a Makarov PM
    // with a loaded magazine, a few spare rounds, a Scav Vest (low-level chest rig) and an empty Scav backpack.
    // Standard and hardcore deaths are unchanged (axe only). The pistol is built from the game's default preset so it
    // arrives complete; the item bundles are loaded in the background once per raid, so the swap at
    // death stays synchronous. If anything is not ready the death falls back to the axe alone and says so in the log.
    internal static class SoftDeathKit
    {
        internal const string Makarov = "5448bd6b4bdc2dfc2f8b4569";
        internal const string PstGzh = "5737201124597760fc4431f1";      // 9x18mm PM Pst gzh
        internal const string ScavVest = "572b7adb24597762ae139821";
        internal const string ScavBackpack = "56e335e4d2720b6c058b456d";
        internal const int SpareRounds = 16;

        internal static BepInEx.Configuration.ConfigEntry<bool> Enabled = null;   // bound by the building plugin only
        internal static ManualLogSource Log;

        internal const string MakarovPreset = "58414967245977598f1ad391";   // the game's default Makarov PM preset
        private static GameWorld preparedFor;
        private static bool preparing, bundlesReady;

        // The game's default Makarov PM preset (globals 58414967245977598f1ad391), part by part: the client does not
        // always hold the preset table in a raid, so the parts are slotted here the way the preset lists them.
        private static readonly string[][] PistolParts =
        {
            new[] { "5448c12b4bdc2d02308b456f", "", "mod_magazine" },         // 8-round magazine
            new[] { "6374a822e629013b9c0645c8", "", "mod_reciever" },         // slide
            new[] { "63c6adcfb4ba094317063742", "mod_reciever", "mod_sight_rear" },
            new[] { "6374a7e7417239a7bf00f042", "", "mod_pistolgrip" },
        };

        private static Item BuildPistol(ItemFactory factory)
        {
            var pistol = factory.CreateItem(factory.NextId, Makarov, null);
            foreach (var part in PistolParts)
            {
                var holder = pistol as CompoundItem;
                if (part[1].Length > 0) holder = holder?.Slots.FirstOrDefault(slot => slot.ID == part[1])?.ContainedItem as CompoundItem;
                var slotFor = holder?.Slots.FirstOrDefault(slot => slot.ID == part[2]);
                if (slotFor == null || slotFor.ContainedItem != null) continue;
                var item = factory.CreateItem(factory.NextId, part[0], null);
                if (item == null || slotFor.AddWithoutRestrictions(item).Failed) Log?.LogWarning("Soft respawn kit: pistol part " + part[2] + " did not fit.");
            }
            return pistol;
        }

        // Called from the building plugin's Update: starts the one background fetch per Soft raid.
        internal static void Tick()
        {
            if (Enabled != null && !Enabled.Value) return;
            if (!SurvivalProfile.IsSoft || !Singleton<GameWorld>.Instantiated) return;
            var world = Singleton<GameWorld>.Instance;
            if (world == null || ReferenceEquals(world, preparedFor) || preparing) return;
            preparing = true; bundlesReady = false; preparedFor = world;
            Prepare();
        }

        private static async void Prepare()
        {
            try
            {
                var factory = Singleton<ItemFactory>.Instance;
                var samples = BuildItems(factory, out _);
                var resources = samples.SelectMany(item => item.GetAllItems()).SelectMany(item => new[] { item.Prefab, item.UsePrefab })
                    .Where(key => key != null && key != ResourceKey.EmptyResourceKey).Distinct().ToArray();
                await Singleton<ObjectsFactory>.Instance.LoadBundlesAndCreatePools(ObjectsFactory.PoolsCategory.Raid,
                    ObjectsFactory.AssemblyType.Local, resources, JobYieldPriority.General, null, ObjectsFactory.DefaultCancellationToken);
                bundlesReady = true;
                Log?.LogInfo("Soft respawn kit ready.");
            }
            catch (Exception error) { Log?.LogWarning("Soft respawn kit could not be prepared: " + error.GetBaseException().Message); }
            finally { preparing = false; }
        }

        // Builds the kit's top-level items: pistol (mag loaded), vest (spare rounds inside), backpack.
        private static List<Item> BuildItems(ItemFactory factory, out Item spare)
        {
            Item pistol = null;
            try { pistol = factory.GetPresetItem(MakarovPreset); } catch (Exception) { }
            if (pistol == null || pistol.TemplateId.ToString() != Makarov) pistol = BuildPistol(factory);
            if (pistol is Weapon weapon && weapon.GetCurrentMagazine() is Magazine mag && mag.Count == 0)
            {
                // Loaded the way the game itself ends up when a loaded pistol spawns in a raid: one round chambered and
                // the rest in the magazine. A full magazine with an empty chamber gets chambered by the game on load,
                // which then no longer matches the death checkpoint and pauses autosaves (found in QA, Dec 7).
                int inMag = mag.MaxCount;
                var chamber = weapon.HasChambers ? weapon.FirstFreeChamberSlot : null;
                if (chamber != null)
                {
                    var round = factory.CreateItem(factory.NextId, PstGzh, null);
                    round.StackObjectsCount = 1;
                    if (!chamber.AddWithoutRestrictions(round).Failed) inMag--;
                }
                var load = factory.CreateItem(factory.NextId, PstGzh, null);
                load.StackObjectsCount = inMag;
                mag.Cartridges.Add(load, false);
            }
            var vest = factory.CreateItem(factory.NextId, ScavVest, null);
            spare = factory.CreateItem(factory.NextId, PstGzh, null);
            spare.StackObjectsCount = SpareRounds;
            if (vest is CompoundItem rig)
                foreach (var grid in rig.Grids)
                {
                    var spot = grid.FindFreeSpace(spare);
                    if (spot != null && grid.AddItemWithoutRestrictions(spare, spot).Succeeded) { spare = null; break; }
                }
            var bag = factory.CreateItem(factory.NextId, ScavBackpack, null);
            return new List<Item> { pistol, vest, bag };
        }

        // Called from AutoRespawnPrototype.AfterDeathEquipmentSwap on the fresh equipment, after the axe.
        internal static void Give(InventoryEquipment equipment, ItemFactory factory)
        {
            if (Enabled != null && !Enabled.Value) return;
            if (!SurvivalProfile.IsSoft || equipment == null || factory == null) return;
            if (!bundlesReady) { Log?.LogWarning("Soft respawn kit not ready yet; this death gets the axe only."); return; }
            try
            {
                var items = BuildItems(factory, out var spare);
                Put(equipment, EquipmentSlot.Holster, items[0]);
                Put(equipment, EquipmentSlot.TacticalVest, items[1]);
                Put(equipment, EquipmentSlot.Backpack, items[2]);
                if (spare != null && items[2] is CompoundItem bag)       // vest had no room: rounds go in the bag
                    foreach (var grid in bag.Grids)
                    {
                        var spot = grid.FindFreeSpace(spare);
                        if (spot != null && grid.AddItemWithoutRestrictions(spare, spot).Succeeded) break;
                    }
                Log?.LogInfo("Soft respawn kit given: Makarov PM (loaded), " + SpareRounds + " spare rounds, Scav Vest, Scav backpack.");
            }
            catch (Exception error) { Log?.LogWarning("Soft respawn kit failed, axe only: " + error.GetBaseException().Message); }
        }

        private static void Put(InventoryEquipment equipment, EquipmentSlot slot, Item item)
        {
            var target = equipment.GetSlot(slot);
            if (target == null || target.ContainedItem != null || item == null) return;
            if (target.AddWithoutRestrictions(item).Failed) Log?.LogWarning("Soft respawn kit: could not fill " + slot + ".");
        }
    }
}
