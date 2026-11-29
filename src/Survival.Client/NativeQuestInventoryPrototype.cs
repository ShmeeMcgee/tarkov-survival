using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;

namespace TarkovSurvival.Client
{
    // QA-only lifecycle adapter. Ordinary player profiles remain outside this
    // experimental integration until native world lifecycle verification passes.
    internal static class NativeQuestInventoryPrototype
    {
        internal const string RaidRootTemplate = "5963866286f7747bf429b572";
        private static readonly ConditionalWeakTable<Profile, Binding> Prepared = new ConditionalWeakTable<Profile, Binding>();

        internal static bool AppliesTo(Profile profile)
        {
            if (!SurvivalProfile.QuestCampaignApplies(profile) ||
                (profile.Side != EPlayerSide.Usec && profile.Side != EPlayerSide.Bear)) return false;
            RequireQa(profile);
            return true;
        }

        internal static IReadOnlyList<ItemRecord> CaptureIfQa(Profile profile) => AppliesTo(profile) ? Capture(profile) : null;

        internal static IReadOnlyList<Item> HandInItemsIfQa(Profile profile)
        {
            if (!AppliesTo(profile)) return null;
            // Validate identity separation and refuse menu quest-stash contents
            // before admitting this additional owner to the field hand-in UI.
            Capture(profile);
            var root = profile.Inventory.QuestRaidItems;
            return root.GetAllItems().Where(item => !ReferenceEquals(item, root) && item.QuestItem).ToArray();
        }

        internal static void RestoreBeforePlayerCreate(Profile profile, IReadOnlyList<ItemRecord> records, bool committedDeath = false,
            long revision = 0, bool transitArrival = false)
        {
            if (!AppliesTo(profile) || records == null) return;
            RequireQa(profile);
            if (Prepared.TryGetValue(profile, out var existing))
            {
                if (ReferenceEquals(profile.Inventory.QuestRaidItems, existing.Root) && existing.DeathRoot == (records.Count == 0) &&
                    existing.Revision == revision) return;
                if (!(committedDeath && records.Count == 0) && !transitArrival)
                    throw new InvalidDataException("The prepared quest root changed before player construction.");
            }
            var previous = profile.Inventory;
            bool detachedReplacement = (committedDeath && records.Count == 0) || transitArrival;
            if (detachedReplacement)
            {
                // Replacement/transit may retain old controller ownership. Preserve
                // that inventory and bind only its checked detached clone. A death
                // must already have received Redeploy's fresh intrinsic equipment.
                if (previous.Equipment == null || previous.Equipment.CurrentAddress != null ||
                    (!transitArrival && previous.Equipment.Owner != null))
                    throw new InvalidOperationException("The replacement equipment must be detached before cloning its inventory.");
                var clone = profile.Clone();
                var oldItems = new HashSet<Item>(previous.GetPlayerItems(EPlayerItems.All), ItemReferences.Instance);
                if (ReferenceEquals(clone.Inventory, previous) || clone.Inventory.GetPlayerItems(EPlayerItems.All).Any(oldItems.Contains))
                    throw new InvalidDataException("The replacement inventory shares old native items.");
                var equipment = FlatItemRecords.Read(NativeInventorySnapshot.Capture(previous.Equipment));
                NativeInventorySnapshot.VerifyMatch(equipment, NativeInventorySnapshot.Capture(clone.Inventory.Equipment));
                profile.Inventory = clone.Inventory;
            }
            try
            {
                var root = PrepareDetached(profile, records);
                BindPreparedDetached(profile, root);
                Prepared.Remove(profile);
                Prepared.Add(profile, new Binding { Root = root, DeathRoot = records.Count == 0, Revision = revision });
            }
            catch
            {
                if (detachedReplacement) profile.Inventory = previous;
                throw;
            }
        }

        private sealed class Binding { internal Stash Root; internal bool DeathRoot; internal long Revision; }

        internal static void VerifyArrival(Profile profile, IReadOnlyList<ItemRecord> records)
        {
            if (!AppliesTo(profile) || records == null) return;
            RequireQa(profile);
            var root = profile.Inventory.QuestRaidItems;
            ValidateNative(profile.Inventory, root);
            if (records.Count == 0)
            {
                if (root.GetAllItems().Count() != 1)
                    throw new InvalidDataException("The replacement quest root is not empty.");
                return;
            }
            NativeInventorySnapshot.RestoreRecordedSessionFlags(records, root);
            NativeInventorySnapshot.VerifyMatch(records, NativeInventorySnapshot.Capture(root));
        }

        internal static IReadOnlyList<ItemRecord> Capture(Profile profile)
        {
            RequireQa(profile);
            var root = profile.Inventory.QuestRaidItems;
            ValidateNative(profile.Inventory, root);
            return FlatItemRecords.Read(NativeInventorySnapshot.Capture(root));
        }

        // null = legacy save without a quest snapshot; empty = committed death,
        // requiring a fresh intrinsic root with no destroyed item identities.
        internal static Stash PrepareDetached(Profile profile, IReadOnlyList<ItemRecord> records)
        {
            RequireQa(profile);
            if (records == null) return null;
            if (records.Count > 8192) throw new InvalidDataException("The native quest snapshot is oversized.");
            var inventory = profile.Inventory;
            var current = inventory.QuestRaidItems;
            if (inventory.Equipment == null || current?.Owner != null || current?.CurrentAddress != null ||
                inventory.Equipment.Owner != null || inventory.Equipment.CurrentAddress != null)
                throw new InvalidOperationException("Prepare quest roots on a detached profile before controller construction. " +
                    "equipmentOwner=" + inventory.Equipment?.Owner?.GetType().FullName +
                    "; equipmentAddress=" + inventory.Equipment?.CurrentAddress?.GetType().FullName +
                    "; questOwner=" + current?.Owner?.GetType().FullName +
                    "; questAddress=" + current?.CurrentAddress?.GetType().FullName);
            RejectMenuQuestItems(inventory);
            if (current != null && current.TemplateId.ToString() != RaidRootTemplate)
                throw new InvalidDataException("The installed raid quest root has an unexpected native template.");
            if (!Singleton<ItemFactory>.Instantiated) throw new InvalidOperationException("The native item factory is unavailable.");
            Stash restored;
            if (records.Count == 0)
            {
                var factory = Singleton<ItemFactory>.Instance;
                restored = factory.CreateItem(factory.NextId, RaidRootTemplate, null) as Stash;
                if (restored == null || restored.GetAllItems().Any(item => !ReferenceEquals(item, restored)))
                    throw new InvalidDataException("The fresh intrinsic quest root is not empty.");
            }
            else
            {
                var roots = records.Where(item => item != null && item.ParentId == null).ToArray();
                if (roots.Length != 1 || roots[0].TemplateId != RaidRootTemplate ||
                    (current != null && current.TemplateId.ToString() != RaidRootTemplate))
                    throw new InvalidDataException("The saved quest inventory requires its original native root template.");
                restored = NativeInventorySnapshot.RestoreDetached(FlatItemRecords.Write(records), roots[0].Id) as Stash;
                if (restored == null || restored.Owner != null || restored.CurrentAddress != null)
                    throw new InvalidDataException("Tarkov did not reconstruct a detached quest root.");
                NativeInventorySnapshot.RestoreRecordedSessionFlags(records, restored);
                NativeInventorySnapshot.VerifyMatch(records, NativeInventorySnapshot.Capture(restored));
            }
            if (restored.Owner != null || restored.CurrentAddress != null)
                throw new InvalidDataException("The prepared quest root must remain detached.");
            ValidateNative(inventory, restored);
            return restored;
        }

        // Inventory fixes this root at construction. Rebind only a detached QA
        // clone before its controller registers item identities; never a live tree.
        internal static void BindPreparedDetached(Profile profile, Stash prepared)
        {
            RequireQa(profile);
            if (prepared == null) return;
            var inventory = profile.Inventory;
            var previous = inventory.QuestRaidItems;
            if (inventory.Equipment?.Owner != null || inventory.Equipment?.CurrentAddress != null ||
                previous?.Owner != null || previous?.CurrentAddress != null ||
                prepared.Owner != null || prepared.CurrentAddress != null)
                throw new InvalidOperationException("Bind quest roots only before controller construction on a detached profile.");
            if (prepared.TemplateId.ToString() != RaidRootTemplate ||
                (previous != null && previous.TemplateId.ToString() != RaidRootTemplate))
                throw new InvalidDataException("The prepared quest root has the wrong native template.");
            ValidateNative(inventory, prepared);
            var field = typeof(Inventory).GetField(nameof(Inventory.QuestRaidItems), BindingFlags.Instance | BindingFlags.Public);
            if (field == null || !field.IsInitOnly || field.FieldType != typeof(Stash))
                throw new MissingFieldException("The installed native quest-root contract changed.");
            var priorTree = new HashSet<Item>(previous?.GetAllItems() ?? Enumerable.Empty<Item>(), ItemReferences.Instance);
            var otherItems = new HashSet<Item>(inventory.GetPlayerItems(EPlayerItems.All).Where(item => !priorTree.Contains(item)), ItemReferences.Instance);
            try
            {
                field.SetValue(inventory, prepared);
                if (!ReferenceEquals(inventory.QuestRaidItems, prepared))
                    throw new InvalidDataException("The detached native quest root did not bind.");
                ValidateNative(inventory, prepared);
                var newTree = new HashSet<Item>(prepared.GetAllItems(), ItemReferences.Instance);
                if (!otherItems.SetEquals(inventory.GetPlayerItems(EPlayerItems.All).Where(item => !newTree.Contains(item))))
                    throw new InvalidDataException("Quest binding changed another native inventory tree.");
            }
            catch
            {
                field.SetValue(inventory, previous);
                if (!ReferenceEquals(inventory.QuestRaidItems, previous))
                    throw new InvalidOperationException("The detached quest root could not be restored after failed binding.");
                throw;
            }
        }

        private static void ValidateNative(Inventory inventory, Stash root)
        {
            RejectMenuQuestItems(inventory);
            if (root == null) throw new InvalidDataException("The native raid quest root is unavailable.");
            if (root.TemplateId.ToString() != RaidRootTemplate)
                throw new InvalidDataException("The native raid quest root has an unexpected template.");
            var items = root.GetAllItems().ToArray();
            if (items.Length < 1 || items.Length > 8192 || items.Any(item => !ReferenceEquals(item, root) && !item.QuestItem))
                throw new InvalidDataException("The separate quest inventory contains nonquest or excessive items.");
            var ids = new HashSet<string>(items.Select(item => item.Id.ToString()), StringComparer.Ordinal);
            var currentTree = new HashSet<Item>(inventory.QuestRaidItems?.GetAllItems() ?? Enumerable.Empty<Item>(), ItemReferences.Instance);
            if (ids.Count != items.Length || inventory.GetPlayerItems(EPlayerItems.All).Any(item =>
                !currentTree.Contains(item) && ids.Contains(item.Id.ToString())))
                throw new InvalidDataException("A quest identity overlaps another native inventory owner.");
        }

        private static void RejectMenuQuestItems(Inventory inventory)
        {
            var stash = inventory.QuestStashItems;
            if (stash != null && stash.GetAllItems().Any(item => !ReferenceEquals(item, stash)))
                throw new InvalidOperationException("Menu quest-stash contents need explicit migration before Survival quest restoration.");
        }

        private static void RequireQa(Profile profile)
        {
            if (SynchronizationContext.Current?.GetType().FullName != "UnityEngine.UnitySynchronizationContext")
                throw new InvalidOperationException("Native quest inventory requires the Unity main thread.");
            if (profile?.Inventory == null || !SurvivalProfile.Matches(profile.Id) ||
                !SurvivalProfile.QuestCampaignApplies(profile))
                throw new InvalidOperationException("The quest campaign does not apply to this profile.");
        }

        private sealed class ItemReferences : IEqualityComparer<Item>
        {
            internal static readonly ItemReferences Instance = new ItemReferences();
            public bool Equals(Item first, Item second) => ReferenceEquals(first, second);
            public int GetHashCode(Item item) => RuntimeHelpers.GetHashCode(item);
        }
    }
}
