using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EFT.InventoryLogic;
using Newtonsoft.Json.Linq;

namespace TarkovSurvival.Client
{
    internal static class NativeStorageInventory
    {
        // Keep existing root template/IDs and item addresses. Only placed storage
        // instances receive the larger grid; ordinary Tarkov toolboxes do not.
        internal const string Template = "5909d50c86f774659e6aaebe";
        // Boxes saved before Nov 24 2026 were 10 wide x 30 tall; the box is now 12 x 25 (user decision).
        internal const int LegacyColumns = 10, LegacyRows = 30;
        internal static readonly List<string> Migrations = new List<string>();   // QA / log: one line per migrated box
        // Boxes re-laid out on this load, waiting for the loader to save the new layout: box id -> (saved, migrated).
        internal static readonly Dictionary<string, (IReadOnlyList<ItemRecord> Saved, IReadOnlyList<ItemRecord> Migrated)> Pending =
            new Dictionary<string, (IReadOnlyList<ItemRecord>, IReadOnlyList<ItemRecord>)>(StringComparer.Ordinal);

        internal static void PrepareEmptyRoot(Item item) => Prepare(item, BaseMarkerStore.StorageColumns, BaseMarkerStore.StorageRows);
        internal static void PrepareLegacyRoot(Item item) => Prepare(item, LegacyColumns, LegacyRows);

        private static void Prepare(Item item, int columns, int rows)
        {
            if (item == null || item.TemplateId.ToString() != Template || !(item is CompoundItem root) ||
                root.Owner != null || root.CurrentAddress != null || root.Grids?.Length != 1 || root.Grids[0] == null ||
                root.Grids[0].Items.Any())
                throw new InvalidDataException("Storage expansion requires an empty detached native toolbox root.");
            // Preserve the native SearchableGrid subtype and its references.
            // Toolbox Grids is a covariant SearchableGrid[] at runtime.
            var grid = root.Grids[0];
            grid.ClampSize(columns, rows, true);
            if (grid.GridWidth != columns || grid.GridHeight != rows)
                throw new InvalidDataException("The native storage grid did not expand to the requested capacity.");
        }

        // Restores a saved box. Saves from the 10x30 box that don't fit 12x25 as they are are re-laid out: every item
        // keeps its spot if it fits, otherwise goes to the next free spot (either orientation); nothing else changes
        // (IDs, nesting, weapon builds, stacks are verified natively). If anything cannot fit, the box stays 10x30.
        internal static Item Restore(IReadOnlyList<ItemRecord> saved, string rootId, Action<string> log)
        {
            try { return NativeInventorySnapshot.RestoreVerifiedWithPreparedRoot(saved, rootId, PrepareEmptyRoot); }
            catch (InvalidDataException) when (saved.Any(record => record.ParentId == rootId)) { }
            var migrated = MigrateLayout(saved, rootId, out string report);
            if (migrated == null)
            {
                log?.Invoke("Storage box " + rootId + " kept at 10x30: " + report);
                Migrations.Add(rootId + " kept 10x30: " + report);
                return NativeInventorySnapshot.RestoreVerifiedWithPreparedRoot(saved, rootId, PrepareLegacyRoot);
            }
            var root = NativeInventorySnapshot.RestoreVerifiedWithPreparedRoot(migrated, rootId, PrepareEmptyRoot);
            Pending[rootId] = (saved, migrated);
            log?.Invoke("Storage box " + rootId + " moved to 12x25: " + report);
            Migrations.Add(rootId + " 12x25: " + report);
            return root;
        }

        internal static IReadOnlyList<ItemRecord> MigrateLayout(IReadOnlyList<ItemRecord> saved, string rootId, out string report)
        {
            var legacy = (CompoundItem)NativeInventorySnapshot.RestoreVerifiedWithPreparedRoot(saved, rootId, PrepareLegacyRoot);
            var items = legacy.GetAllItems().ToDictionary(item => item.Id.ToString(), StringComparer.Ordinal);
            int columns = BaseMarkerStore.StorageColumns, rows = BaseMarkerStore.StorageRows;
            var used = new bool[columns, rows];
            var top = saved.Select((record, index) => (record, index, address: JObject.Parse(record.AddressJson)))
                .Where(entry => entry.record.ParentId == rootId && (string)entry.address["slotId"] == "main" && entry.address["location"] != null)
                .Select(entry =>
                {
                    var location = entry.address["location"];
                    var size = items[entry.record.Id].CalculateCellSize();
                    bool vertical = string.Equals((string)location["r"], "Vertical", StringComparison.OrdinalIgnoreCase) || (location["r"]?.Type == JTokenType.Integer && (int)location["r"] == 1);
                    return (entry.record, entry.index, x: (int)location["x"], y: (int)location["y"], width: size.X, height: size.Y, vertical);
                }).OrderBy(entry => entry.y).ThenBy(entry => entry.x).ToList();
            bool Free(int x, int y, int w, int h)
            {
                if (x < 0 || y < 0 || x + w > columns || y + h > rows) return false;
                for (int i = x; i < x + w; i++) for (int j = y; j < y + h; j++) if (used[i, j]) return false;
                return true;
            }
            void Take(int x, int y, int w, int h) { for (int i = x; i < x + w; i++) for (int j = y; j < y + h; j++) used[i, j] = true; }
            var placed = new Dictionary<int, (int x, int y, bool vertical)>();
            // 1. Everything that still fits exactly where it was stays there.
            foreach (var entry in top)
            {
                int w = entry.vertical ? entry.height : entry.width, h = entry.vertical ? entry.width : entry.height;
                if (Free(entry.x, entry.y, w, h)) { Take(entry.x, entry.y, w, h); placed[entry.index] = (entry.x, entry.y, entry.vertical); }
            }
            // 2. The rest go to the next free spot, row by row, trying the saved orientation first.
            int moved = 0;
            foreach (var entry in top.Where(entry => !placed.ContainsKey(entry.index)))
            {
                bool done = false;
                foreach (bool vertical in new[] { entry.vertical, !entry.vertical })
                {
                    int w = vertical ? entry.height : entry.width, h = vertical ? entry.width : entry.height;
                    for (int y = 0; y < rows && !done; y++)
                        for (int x = 0; x < columns && !done; x++)
                            if (Free(x, y, w, h)) { Take(x, y, w, h); placed[entry.index] = (x, y, vertical); done = true; moved++; }
                    if (done) break;
                }
                if (!done) { report = "no room for " + entry.record.TemplateId + " (" + entry.width + "x" + entry.height + ")"; return null; }
            }
            var result = saved.ToList();
            foreach (var entry in top)
            {
                var spot = placed[entry.index];
                if (spot.x == entry.x && spot.y == entry.y && spot.vertical == entry.vertical) continue;
                var address = JObject.Parse(entry.record.AddressJson);
                address["location"]["x"] = spot.x; address["location"]["y"] = spot.y;
                address["location"]["r"] = spot.vertical ? "Vertical" : "Horizontal";
                result[entry.index] = new ItemRecord { Id = entry.record.Id, TemplateId = entry.record.TemplateId, ParentId = entry.record.ParentId,
                    AddressJson = address.ToString(Newtonsoft.Json.Formatting.None), NativeStateJson = entry.record.NativeStateJson };
            }
            // Item-for-item check: same IDs, templates, parents and native state; only top-level positions may differ.
            for (int index = 0; index < saved.Count; index++)
            {
                var before = saved[index]; var after = result[index];
                if (before.Id != after.Id || before.TemplateId != after.TemplateId || before.ParentId != after.ParentId || before.NativeStateJson != after.NativeStateJson ||
                    (before.AddressJson != after.AddressJson && before.ParentId != rootId))
                { report = "item check failed at " + before.Id; return null; }
            }
            report = top.Count + " top-level items, " + moved + " moved to a new spot, " + saved.Count + " items in all";
            return result;
        }
    }
}
