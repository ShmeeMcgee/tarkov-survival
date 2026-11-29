using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TarkovSurvival
{
    public static class TransitEntryCost
    {
        // Verify the executed native removal: exactly one required carried item,
        // with every other identity, address and component unchanged.
        public static void Verify(string template, string itemId, IReadOnlyList<ItemRecord> before,
            IReadOnlyList<ItemRecord> after, Func<ItemRecord, (int Count, string Components)> readStack)
        {
            if (string.IsNullOrWhiteSpace(template) || string.IsNullOrWhiteSpace(itemId) || before == null || after == null || readStack == null)
                throw new ArgumentException("A transit entry requires a native item and both inventory snapshots.");
            var matches = before.Where(item => item?.Id == itemId).ToArray();
            if (matches.Length != 1 || matches[0].TemplateId != template || matches[0].ParentId == null || before.Any(item => item?.ParentId == itemId))
                throw new InvalidDataException("The entry item must be a unique carried leaf of the required template.");
            var original = matches[0]; var stack = readStack(original);
            if (stack.Count < 1) throw new InvalidDataException("The entry item has an invalid quantity.");
            if (stack.Count == 1)
            {
                InventoryTransfer.Verify(before.Where(item => item.Id != itemId).ToArray(), after);
                return;
            }
            var remaining = after.Where(item => item?.Id == itemId).ToArray();
            if (remaining.Length != 1 || remaining[0].TemplateId != original.TemplateId || remaining[0].ParentId != original.ParentId ||
                remaining[0].AddressJson != original.AddressJson)
                throw new InvalidDataException("The remaining entry stack changed its identity or address.");
            var result = readStack(remaining[0]);
            if (result.Count != stack.Count - 1 || result.Components != stack.Components)
                throw new InvalidDataException("A transit must consume exactly one entry item without altering other state.");
            InventoryTransfer.Verify(before.Where(item => item.Id != itemId).ToArray(), after.Where(item => item.Id != itemId).ToArray());
        }
    }
}
