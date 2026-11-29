using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using FlatItem = JsonType.FlatItem;

namespace TarkovSurvival.Client
{
    internal static class NativeInventorySnapshot
    {
        public static string Capture(Item root)
        {
            if (root == null)
                throw new ArgumentNullException(nameof(root));
            var factory = Singleton<ItemFactory>.Instance;
            var items = factory.TreeToFlatItems(new[] { root });
            Validate(items, root.Id);
            return JsonConvert.SerializeObject(items, EftJsonConverters.SerializerSettings);
        }

        public static Item RestoreDetached(string payload, string rootId)
        {
            var items = JsonConvert.DeserializeObject<FlatItem[]>(payload, EftJsonConverters.SerializerSettings);
            Validate(items, rootId);
            var restored = Singleton<ItemFactory>.Instance.FlatItemsToTree(items, true);
            if (restored.DeserializationErrors?.Count > 0 || !restored.Items.TryGetValue(rootId, out var root))
                throw new InvalidDataException("Tarkov rejected the saved item tree.");
            return root;
        }

        // A placed storage root has an instance-specific grid. Construct its
        // saved native state first, expand before inserting children, then let
        // Tarkov restore every child normally. Vanilla templates stay untouched.
        public static Item RestoreVerifiedWithPreparedRoot(IReadOnlyList<ItemRecord> records, string rootId, Action<Item> prepare)
        {
            if (prepare == null) throw new ArgumentNullException(nameof(prepare));
            var items = JsonConvert.DeserializeObject<FlatItem[]>(FlatItemRecords.Write(records), EftJsonConverters.SerializerSettings);
            Validate(items, rootId);
            var factory = Singleton<ItemFactory>.Instance;
            var rootState = items.Single(item => item._id.ToString() == rootId);
            var first = factory.FlatItemsToTree(new[] { rootState }, true);
            if (first.DeserializationErrors?.Count > 0 || !first.Items.TryGetValue(rootId, out var root) || root.Owner != null)
                throw new InvalidDataException("Tarkov rejected the prepared storage root.");
            prepare(root);
            var children = items.Where(item => item._id.ToString() != rootId).ToArray();
            if (children.Length > 0)
            {
                var restored = factory.FlatItemsToTree(children, true, new Dictionary<string, Item> { [rootId] = root });
                if (restored.DeserializationErrors?.Count > 0 || !restored.Items.TryGetValue(rootId, out var current) || !ReferenceEquals(root, current))
                    throw new InvalidDataException("Tarkov rejected contents of the prepared storage root.");
            }
            if (root.Owner != null) throw new InvalidDataException("The prepared storage tree is not detached.");
            RestoreRecordedSessionFlags(records, root);
            VerifyMatch(records, Capture(root));
            return root;
        }

        public static int RestoreRecordedSessionFlags(IReadOnlyList<ItemRecord> records, Item root)
        {
            var flags = FlatItemRecords.SavedSessionFlags(records, Capture(root));
            var actual = root.GetAllItems().ToDictionary(item => item.Id.ToString(), StringComparer.Ordinal);
            if (actual.Count != flags.Count || flags.Keys.Any(id => !actual.ContainsKey(id)))
                throw new InvalidDataException("The restored item graph changed before its session flags could be applied.");
            int changed = 0;
            foreach (var flag in flags)
            {
                var item = actual[flag.Key];
                if (item.SpawnedInSession == flag.Value) continue;
                item.SpawnedInSession = flag.Value;
                changed++;
            }
            return changed;
        }

        public static int CheckRoundTrip(Item original)
        {
            string saved = Capture(original);
            var records = FlatItemRecords.Read(saved);
            VerifyMatch(records, saved);
            var reconstructed = RestoreVerified(records, original.Id);
            if (ReferenceEquals(original, reconstructed))
                throw new InvalidDataException("Tarkov did not create a detached instance.");
            return records.Count;
        }

        public static Item RestoreVerified(IReadOnlyList<ItemRecord> records, string rootId)
        {
            string saved = FlatItemRecords.Write(records);
            var reconstructed = RestoreDetached(saved, rootId);
            if (reconstructed.Owner != null)
                throw new InvalidDataException("Tarkov did not create a detached instance.");
            VerifyMatch(records, Capture(reconstructed));
            return reconstructed;
        }

        public static void VerifyMatch(IReadOnlyList<ItemRecord> records, string actual)
        {
            var expected = Canonical(FlatItemRecords.Write(records));
            var observed = Canonical(actual);
            if (expected.Count != observed.Count)
                throw new InvalidDataException($"The native item count changed from {expected.Count} to {observed.Count}.");
            for (int index = 0; index < expected.Count; index++)
            {
                var savedItem = (JObject)expected[index];
                var actualItem = (JObject)observed[index];
                if (JToken.DeepEquals(savedItem, actualItem))
                    continue;
                var fields = savedItem.Properties().Concat(actualItem.Properties()).Select(field => field.Name)
                    .Distinct(StringComparer.Ordinal).Where(name => !JToken.DeepEquals(savedItem[name], actualItem[name]));
                throw new InvalidDataException($"Native item template {savedItem["_tpl"]} changed fields: {string.Join(", ", fields)}.");
            }
        }

        private static JArray Canonical(string payload)
        {
            var items = JArray.Parse(payload);
            foreach (var item in items.OfType<JObject>())
                if (item["parentId"]?.Type == JTokenType.Null)
                    item.Remove("parentId");
            return new JArray(items.OrderBy(item => (string)item["_id"], StringComparer.Ordinal));
        }

        private static void Validate(FlatItem[] items, string rootId)
        {
            if (items == null || items.Length == 0 || items.Length > 8192)
                throw new InvalidDataException("The inventory snapshot is empty or too large.");
            var parents = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                string id = item?._id.ToString();
                if (string.IsNullOrWhiteSpace(id) || parents.ContainsKey(id))
                    throw new InvalidDataException("The inventory snapshot contains an invalid or repeated item ID.");
                parents.Add(id, item.parentId?.ToString());
            }

            if (!parents.TryGetValue(rootId, out var rootParent) || rootParent != null)
                throw new InvalidDataException("The snapshot must start at the expected detached root.");
            var resolved = new HashSet<string>(StringComparer.Ordinal) { rootId };
            foreach (var id in parents.Keys)
            {
                var path = new HashSet<string>(StringComparer.Ordinal);
                string current = id;
                while (!resolved.Contains(current))
                {
                    if (!path.Add(current) || !parents.TryGetValue(current, out string parent) || parent == null)
                        throw new InvalidDataException("The inventory snapshot has a missing or cyclic parent.");
                    current = parent;
                }
                resolved.UnionWith(path);
            }
        }
    }
}
