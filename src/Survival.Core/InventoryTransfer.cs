using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TarkovSurvival
{
    public static class InventoryTransfer
    {
        public static void VerifyRearrangement(IReadOnlyList<ItemRecord> before, string itemId, IReadOnlyList<ItemRecord> after)
        {
            var original = before.SingleOrDefault(item => item.Id == itemId && item.ParentId != null);
            var moved = after.SingleOrDefault(item => item.Id == itemId && item.ParentId != null);
            if (original == null || moved == null)
                throw new InvalidDataException("The moved item must stay inside the storage container.");

            var expected = before.ToList();
            Apply(expected, expected, itemId, moved.ParentId, moved.AddressJson);
            Verify(expected, after);
        }

        public static void VerifyWholeMove(IReadOnlyList<ItemRecord> sourceBefore, IReadOnlyList<ItemRecord> targetBefore,
                                           string itemId, IReadOnlyList<ItemRecord> sourceAfter,
                                           IReadOnlyList<ItemRecord> targetAfter)
        {
            var arrived = targetAfter.SingleOrDefault(item => item.Id == itemId);
            if (arrived == null)
                throw new InvalidDataException("The moved item is missing from the destination.");

            var source = sourceBefore.ToList();
            var target = targetBefore.ToList();
            Apply(source, target, itemId, arrived.ParentId, arrived.AddressJson);
            Verify(source, sourceAfter);
            Verify(target, targetAfter);
        }

        public static void VerifyStackMove(IReadOnlyList<ItemRecord> sourceBefore, IReadOnlyList<ItemRecord> targetBefore,
                                             string sourceId, string targetId, IReadOnlyList<ItemRecord> sourceAfter,
                                             IReadOnlyList<ItemRecord> targetAfter,
                                             Func<ItemRecord, (int Count, string Components)> readStack)
        {
            VerifyStackQuantity(sourceBefore, targetBefore, sourceId, targetId, sourceAfter, targetAfter, readStack);
            Verify(sourceBefore.Where(item => item.Id != sourceId).ToArray(),
                sourceAfter.Where(item => item.Id != sourceId).ToArray());
            Verify(targetBefore.Where(item => item.Id != targetId).ToArray(),
                targetAfter.Where(item => item.Id != targetId).ToArray());
        }

        public static void VerifyStackRearrangement(IReadOnlyList<ItemRecord> before, string sourceId, string targetId,
            IReadOnlyList<ItemRecord> after, Func<ItemRecord, (int Count, string Components)> readStack)
        {
            VerifyStackQuantity(before, before, sourceId, targetId, after, after, readStack);
            Verify(before.Where(item => item.Id != sourceId && item.Id != targetId).ToArray(),
                after.Where(item => item.Id != sourceId && item.Id != targetId).ToArray());
        }

        private static void VerifyStackQuantity(IReadOnlyList<ItemRecord> sourceBefore, IReadOnlyList<ItemRecord> targetBefore,
            string sourceId, string targetId, IReadOnlyList<ItemRecord> sourceAfter, IReadOnlyList<ItemRecord> targetAfter,
            Func<ItemRecord, (int Count, string Components)> readStack)
        {
            if (sourceId == targetId || readStack == null)
                throw new ArgumentException("A stack transfer requires distinct item IDs and native stack data.");
            var source = sourceBefore.SingleOrDefault(item => item.Id == sourceId);
            var remaining = sourceAfter.SingleOrDefault(item => item.Id == sourceId);
            var target = targetBefore.SingleOrDefault(item => item.Id == targetId);
            var arrived = targetAfter.SingleOrDefault(item => item.Id == targetId);
            if (source?.ParentId == null || arrived?.ParentId == null ||
                !targetBefore.Any(item => item.Id == arrived.ParentId) ||
                sourceBefore.Concat(sourceAfter).Any(item => item.ParentId == sourceId) ||
                targetBefore.Concat(targetAfter).Any(item => item.ParentId == targetId))
                throw new InvalidDataException("Only a leaf stack with a valid destination can be split or merged.");

            var original = readStack(source);
            int balance = remaining == null ? 0 : VerifyStackItem(source, remaining, original.Components, readStack);
            int targetCount = target == null ? 0 : VerifyStackItem(target, target, original.Components, readStack);
            int updated = VerifyStackItem(target ?? source, arrived, original.Components, readStack, newStack: target == null);
            long moved = (long)original.Count - balance;
            if (original.Count <= 0 || moved <= 0 || updated <= 0 || (long)updated - targetCount != moved ||
                (target == null && remaining == null) || arrived.TemplateId != source.TemplateId)
                throw new InvalidDataException("The native stack operation did not conserve the item quantity.");
        }

        public static string VerifyCompletedSplit(IReadOnlyList<ItemRecord> sourceBefore, IReadOnlyList<ItemRecord> targetBefore,
            IReadOnlyList<ItemRecord> expectedSource, IReadOnlyList<ItemRecord> expectedTarget, string provisionalId,
            IReadOnlyList<ItemRecord> actualSource, IReadOnlyList<ItemRecord> actualTarget)
        {
            Verify(expectedSource, actualSource);
            var originalIds = new HashSet<string>(targetBefore.Select(item => item.Id), StringComparer.Ordinal);
            var newItems = actualTarget.Where(item => !originalIds.Contains(item.Id)).ToArray();
            var predicted = expectedTarget.Single(item => item.Id == provisionalId);
            if (originalIds.Contains(provisionalId) || newItems.Length != 1 ||
                sourceBefore.Any(item => item.Id == newItems[0].Id))
                throw new InvalidDataException("The accepted split did not create exactly one new stack ID.");
            string finalId = newItems[0].Id;
            var finalStack = new ItemRecord
            {
                Id = finalId, ParentId = predicted.ParentId, TemplateId = predicted.TemplateId,
                AddressJson = predicted.AddressJson, NativeStateJson = predicted.NativeStateJson
            };
            Verify(expectedTarget.Select(item => item.Id == provisionalId ? finalStack : item).ToArray(), actualTarget);
            return finalId;
        }

        private static int VerifyStackItem(ItemRecord original, ItemRecord current, string expectedComponents,
                                           Func<ItemRecord, (int Count, string Components)> readStack, bool newStack = false)
        {
            var stack = readStack(current);
            if (stack.Count <= 0 || stack.Components != expectedComponents || current.TemplateId != original.TemplateId ||
                (!newStack && (current.ParentId != original.ParentId || current.AddressJson != original.AddressJson)))
                throw new InvalidDataException("A stack changed its metadata or address during the transfer.");
            return stack.Count;
        }

        internal static void Apply(List<ItemRecord> source, List<ItemRecord> destination, string itemId,
                                   string parentId, string addressJson)
        {
            var root = source.Single(item => item.Id == itemId);
            var byParent = source.ToLookup(item => item.ParentId);
            var moved = new HashSet<string> { itemId };
            var queue = new Queue<string>();
            queue.Enqueue(itemId);
            while (queue.Count > 0)
            {
                foreach (var child in byParent[queue.Dequeue()])
                {
                    if (moved.Add(child.Id))
                        queue.Enqueue(child.Id);
                }
            }

            if (parentId != null && (moved.Contains(parentId) || !destination.Any(item => item.Id == parentId)))
                throw new InvalidOperationException("The move has an invalid destination parent.");

            var arrived = new ItemRecord
            {
                Id = root.Id,
                TemplateId = root.TemplateId,
                NativeStateJson = root.NativeStateJson,
                ParentId = parentId,
                AddressJson = addressJson
            };
            var subtree = source.Where(item => moved.Contains(item.Id))
                .Select(item => item.Id == itemId ? arrived : item).ToArray();
            source.RemoveAll(item => moved.Contains(item.Id));
            destination.AddRange(subtree);
        }

        internal static void Verify(IReadOnlyList<ItemRecord> expected, IReadOnlyList<ItemRecord> observed)
        {
            if (observed == null || observed.Count != expected.Count ||
                observed.Any(item => item == null || string.IsNullOrWhiteSpace(item.Id)))
                throw new InvalidDataException("The native inventory does not contain the expected item count.");

            var byId = new Dictionary<string, ItemRecord>(StringComparer.Ordinal);
            foreach (var item in observed)
                if (byId.ContainsKey(item.Id))
                    throw new InvalidDataException("The native inventory reported duplicate item IDs.");
                else
                    byId.Add(item.Id, item);

            foreach (var item in expected)
                if (!byId.TryGetValue(item.Id, out var actual) || actual.ParentId != item.ParentId ||
                    actual.TemplateId != item.TemplateId || actual.AddressJson != item.AddressJson ||
                    actual.NativeStateJson != item.NativeStateJson)
                    throw new InvalidDataException("The native inventory does not match the expected item state.");
        }
    }
}
