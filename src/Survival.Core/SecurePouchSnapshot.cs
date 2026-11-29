using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TarkovSurvival
{
    public static class SecurePouchSnapshot
    {
        public const string DefaultTemplate = "5732ee6a24597719ae0c0281";
        private const string SlotAddress = "{\"slotId\":\"SecuredContainer\"}";
        private const string PocketsAddress = "{\"slotId\":\"Pockets\"}";
        // Items in the pockets' three special slots (compass, markers, ...) also survive death (user request, Nov 25).
        // Each is kept as its own root with its slot address; on respawn it goes back into the same special slot of the
        // fresh pockets.
        public static readonly string[] SpecialSlotAddresses =
            { "{\"slotId\":\"SpecialSlot1\"}", "{\"slotId\":\"SpecialSlot2\"}", "{\"slotId\":\"SpecialSlot3\"}" };
        public static bool IsSpecialSlot(string addressJson) => Array.IndexOf(SpecialSlotAddresses, addressJson) >= 0;

        public static List<ItemRecord> Capture(IReadOnlyList<ItemRecord> equipment, string pouchId)
        {
            if (equipment == null || string.IsNullOrWhiteSpace(pouchId)) throw new ArgumentException("A complete equipment graph and pouch identity are required.");
            Campaign.ValidateItems(equipment.ToList(), new HashSet<string>(StringComparer.Ordinal));
            var roots = equipment.Where(item => item.ParentId == null).ToArray();
            var pouch = equipment.SingleOrDefault(item => item.Id == pouchId);
            if (roots.Length != 1 || pouch == null || pouch.ParentId != roots[0].Id || pouch.AddressJson != SlotAddress)
                throw new InvalidDataException("Only the actual secured equipment slot can survive death.");
            var source = equipment.Select(Clone).ToList();
            var retained = new List<ItemRecord>();
            InventoryTransfer.Apply(source, retained, pouchId, null, SlotAddress);
            var pockets = equipment.SingleOrDefault(item => item.ParentId == roots[0].Id && item.AddressJson == PocketsAddress);
            if (pockets != null)
                foreach (var special in equipment.Where(item => item.ParentId == pockets.Id && IsSpecialSlot(item.AddressJson))
                             .OrderBy(item => Array.IndexOf(SpecialSlotAddresses, item.AddressJson)).ToArray())
                    InventoryTransfer.Apply(source, retained, special.Id, null, special.AddressJson);
            Validate(retained);
            return retained;
        }

        public static void Validate(IReadOnlyList<ItemRecord> retained)
        {
            if (retained == null || retained.Count == 0) throw new InvalidDataException("Missing retained pouch graph.");
            Campaign.ValidateItems(retained.ToList(), new HashSet<string>(StringComparer.Ordinal));
            var roots = retained.Where(item => item.ParentId == null).ToArray();
            if (roots.Count(item => item.AddressJson == SlotAddress) != 1 ||
                roots.Any(item => item.AddressJson != SlotAddress && !IsSpecialSlot(item.AddressJson)) ||
                roots.Where(item => IsSpecialSlot(item.AddressJson)).GroupBy(item => item.AddressJson).Any(group => group.Count() > 1))
                throw new InvalidDataException("The retained pouch has an invalid root.");
        }

        public static void VerifyRestored(IReadOnlyList<ItemRecord> retained, IReadOnlyList<ItemRecord> equipment)
        {
            Validate(retained);
            var root = retained.Single(item => item.ParentId == null && item.AddressJson == SlotAddress);
            InventoryTransfer.Verify(retained, Capture(equipment, root.Id));
        }

        private static ItemRecord Clone(ItemRecord item) => new ItemRecord
        {
            Id = item.Id, TemplateId = item.TemplateId, ParentId = item.ParentId,
            AddressJson = item.AddressJson, NativeStateJson = item.NativeStateJson
        };
    }
}
