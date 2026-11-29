using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TarkovSurvival.Client
{
    internal static class FlatItemRecords
    {
        private static readonly JsonLoadSettings LoadSettings = new JsonLoadSettings
        {
            DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
        };

        public static IReadOnlyList<ItemRecord> Read(string payload)
        {
            return JArray.Parse(payload, LoadSettings).Select(token =>
            {
                var fields = (JObject)token.DeepClone();
                var address = new JObject();
                foreach (string key in new[] { "slotId", "location" })
                    if (fields.TryGetValue(key, out var value))
                        address.Add(key, value.DeepClone());

                var record = new ItemRecord
                {
                    Id = ReadId(fields, "_id"),
                    TemplateId = ReadId(fields, "_tpl"),
                    ParentId = fields["parentId"] == null || fields["parentId"].Type == JTokenType.Null
                        ? null : ReadId(fields, "parentId"),
                    AddressJson = address.ToString(Formatting.None)
                };
                foreach (string key in new[] { "_id", "_tpl", "parentId", "slotId", "location" })
                    fields.Remove(key);
                record.NativeStateJson = fields.ToString(Formatting.None);
                return record;
            }).ToArray();
        }

        public static string Write(IEnumerable<ItemRecord> records)
        {
            var array = new JArray();
            foreach (var item in records)
            {
                var fields = JObject.Parse(item.NativeStateJson, LoadSettings);
                var address = JObject.Parse(item.AddressJson, LoadSettings);
                if (address.Properties().Any(property => property.Name != "slotId" && property.Name != "location") ||
                    !MongoId(item.Id) || !MongoId(item.TemplateId) || (item.ParentId != null && !MongoId(item.ParentId)))
                    throw new InvalidDataException("The saved Tarkov item has an invalid ID or address.");

                foreach (string key in new[] { "_id", "_tpl", "parentId", "slotId", "location" })
                    if (fields.ContainsKey(key))
                        throw new InvalidDataException("An item component tried to override a reserved wire field.");
                fields.AddFirst(new JProperty("_tpl", item.TemplateId));
                fields.AddFirst(new JProperty("_id", item.Id));
                if (item.ParentId != null)
                    fields["parentId"] = item.ParentId;
                foreach (var property in address.Properties())
                    fields.Add(property.Name, property.Value.DeepClone());
                array.Add(fields);
            }
            return array.ToString(Formatting.None);
        }

        public static (int Count, string Components) ReadStack(ItemRecord item)
        {
            var fields = JObject.Parse(item.NativeStateJson, LoadSettings);
            int count = 1;
            if (fields.TryGetValue("upd", out var updates))
            {
                if (!(updates is JObject components))
                    throw new InvalidDataException("The item has invalid native update data.");
                if (components.TryGetValue("StackObjectsCount", out var value))
                {
                    if (value.Type != JTokenType.Integer || !int.TryParse(value.ToString(Formatting.None), out count) || count < 1)
                        throw new InvalidDataException("The item stack count is invalid.");
                    components.Remove("StackObjectsCount");
                }
                if (!components.HasValues)
                    fields.Remove("upd");
            }
            return (count, fields.ToString(Formatting.None));
        }

        // Fresh native raids clear FIR flags on carried gear. Survival Continue is
        // a continuation: restore only those flags, after proving everything else
        // (IDs, ownership, placement, stacks and components) already matches.
        internal static IReadOnlyDictionary<string, bool> SavedSessionFlags(
            IReadOnlyList<ItemRecord> saved, string observedPayload)
        {
            var expected = WithoutSessionFlags(Write(saved), out var flags);
            var observed = WithoutSessionFlags(observedPayload, out _);
            if (!JToken.DeepEquals(expected, observed))
                throw new InvalidDataException("Restored inventory differs in more than its found-in-raid flags.");
            return flags;
        }

        private static JArray WithoutSessionFlags(string payload, out Dictionary<string, bool> flags)
        {
            var items = JArray.Parse(payload, LoadSettings);
            flags = new Dictionary<string, bool>(StringComparer.Ordinal);
            foreach (var item in items.OfType<JObject>())
            {
                string id = ReadId(item, "_id");
                if (flags.ContainsKey(id)) throw new InvalidDataException("Repeated item ID in session-flag restore.");
                bool inRaid = false;
                if (item["upd"] is JObject updates && updates.TryGetValue("SpawnedInSession", out var value))
                {
                    if (value.Type != JTokenType.Boolean) throw new InvalidDataException("Invalid found-in-raid flag.");
                    inRaid = value.Value<bool>();
                    updates.Remove("SpawnedInSession");
                    if (!updates.HasValues) item.Remove("upd");
                }
                flags.Add(id, inRaid);
                if (item["parentId"]?.Type == JTokenType.Null) item.Remove("parentId");
            }
            if (flags.Count != items.Count) throw new InvalidDataException("Invalid item in session-flag restore.");
            return new JArray(items.OrderBy(item => (string)item["_id"], StringComparer.Ordinal));
        }

        private static string ReadId(JObject fields, string key)
        {
            var value = fields[key];
            if (value?.Type != JTokenType.String || !MongoId((string)value))
                throw new InvalidDataException("The Tarkov item payload has an invalid " + key + ".");
            return (string)value;
        }

        private static bool MongoId(string id)
        {
            return id != null && id.Length == 24 && id.All(Uri.IsHexDigit);
        }
    }
}
