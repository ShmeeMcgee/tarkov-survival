using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace TarkovSurvival
{
    // Survival-only quest objectives (travel, construction, owned base network) exported as native
    // CounterCreator shells with no native event trigger. This computes the counter value each one should
    // have from saved base data and the current map; the client applies it through native counters.
    public static class QuestObjectiveBridge
    {
        public const int MaximumObjectives = 4096;
        public static readonly string[] Kinds = { "foundation", "floor", "wall", "doorway", "door", "roof", "ramp", "storage", "bedroll", "workbench" };

        public static IReadOnlyList<BridgeObjective> Load(string path)
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0 || bytes.Length > 16 * 1024 * 1024) throw new InvalidDataException("Invalid quest bridge file size.");
            List<BridgeEntry> entries;
            using (var stream = new MemoryStream(bytes))
                entries = (List<BridgeEntry>)new DataContractJsonSerializer(typeof(List<BridgeEntry>)).ReadObject(stream);
            if (entries == null || entries.Count == 0 || entries.Count > MaximumObjectives) throw new InvalidDataException("Invalid quest bridge count.");
            var result = new List<BridgeObjective>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                var o = entry?.Objective;
                if (o == null || !IsId(entry.QuestId) || !IsId(entry.ConditionId) || !seen.Add(entry.ConditionId.ToLowerInvariant()))
                    throw new InvalidDataException("Invalid or duplicate quest bridge identity.");
                var objective = new BridgeObjective(entry.QuestId.ToLowerInvariant(), entry.ConditionId.ToLowerInvariant(), o.Type, o.Map,
                    o.Kind?.ToLowerInvariant(), o.Count, o.Maps ?? new List<string>(), (o.RequiredKinds ?? new List<string>()).Select(k => k.ToLowerInvariant()).ToList());
                Validate(objective);
                result.Add(objective);
            }
            return result;
        }

        private static void Validate(BridgeObjective o)
        {
            switch (o.Type)
            {
                case "visit_map":
                    if (string.IsNullOrWhiteSpace(o.Map) || o.Count != 1) throw new InvalidDataException("Invalid travel objective.");
                    break;
                case "build_place":
                    if (!Rules.AllowsBuilding(o.Map) || !Kinds.Contains(o.Kind) || o.Count < 1 || o.Count > 64) throw new InvalidDataException("Invalid construction objective.");
                    break;
                case "own_base":
                    if (o.Maps.Count == 0 || o.Maps.Any(m => !Rules.AllowsBuilding(m)) || o.RequiredKinds.Count == 0 || o.RequiredKinds.Any(k => !Kinds.Contains(k)))
                        throw new InvalidDataException("Invalid base-network objective.");
                    break;
                default: throw new InvalidDataException("Unsupported quest bridge type: " + o.Type);
            }
        }

        public static int Target(BridgeObjective o) => o.Type == "own_base" ? 1 : o.Count;

        // Pure evaluation. counts(map) returns saved piece counts per kind for that map. Travel is sticky:
        // once credited it never decreases. Construction/base objectives follow what currently exists, so
        // existing owned construction counts and a later loss is reflected before hand-in.
        public static int Desired(BridgeObjective o, Func<string, IReadOnlyDictionary<string, int>> counts, string currentMap, int current)
        {
            switch (o.Type)
            {
                case "visit_map":
                    return current >= 1 || string.Equals(currentMap, o.Map, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                case "build_place":
                    return Math.Min(o.Count, Count(counts(Canonical(o.Map)), o.Kind));
                case "own_base":
                    return o.Maps.All(map => o.RequiredKinds.All(kind => Count(counts(Canonical(map)), kind) >= 1)) ? 1 : 0;
                default: return current;
            }
        }

        public static IReadOnlyDictionary<string, int> PieceCounts(BaseMarkerStore store, string map)
        {
            var edges = store.LoadEdgePieces(map);
            return new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["foundation"] = store.LoadFoundations(map).Count,
                ["floor"] = store.LoadFloors(map).Count,
                ["wall"] = edges.Count(piece => piece.IsWall),
                ["doorway"] = edges.Count(piece => !piece.IsWall),
                ["door"] = edges.Count(piece => !piece.IsWall && !string.IsNullOrEmpty(piece.DoorId)),
                ["roof"] = store.LoadRoofSupports(map).Count,
                ["ramp"] = store.LoadRoofRamps(map).Count,
                ["storage"] = store.LoadStorage(map).Count,
                ["bedroll"] = store.LoadBedrolls().Count(bed => string.Equals(bed.Position.Map, map, StringComparison.OrdinalIgnoreCase)),
                ["workbench"] = store.LoadWorkbenches(map).Count,
            };
        }

        // Saved map identifiers use the native location ids (Woods, Shoreline, Lighthouse).
        public static string Canonical(string map) =>
            new[] { "Woods", "Shoreline", "Lighthouse" }.FirstOrDefault(m => string.Equals(m, map, StringComparison.OrdinalIgnoreCase)) ?? map;

        private static int Count(IReadOnlyDictionary<string, int> counts, string kind) => counts != null && counts.TryGetValue(kind, out int n) ? n : 0;
        private static bool IsId(string id) => id != null && id.Length == 24 && id.All(Uri.IsHexDigit);

        [DataContract]
        private sealed class BridgeEntry
        {
            [DataMember(Name = "questId")] public string QuestId { get; set; }
            [DataMember(Name = "conditionId")] public string ConditionId { get; set; }
            [DataMember(Name = "objective")] public BridgeObjectiveDto Objective { get; set; }
        }

        [DataContract]
        private sealed class BridgeObjectiveDto
        {
            [DataMember(Name = "type")] public string Type { get; set; }
            [DataMember(Name = "map")] public string Map { get; set; }
            [DataMember(Name = "kind")] public string Kind { get; set; }
            [DataMember(Name = "count")] public int Count { get; set; }
            [DataMember(Name = "maps")] public List<string> Maps { get; set; }
            [DataMember(Name = "requiredKinds")] public List<string> RequiredKinds { get; set; }
        }
    }

    public sealed class BridgeObjective
    {
        public BridgeObjective(string questId, string conditionId, string type, string map, string kind, int count,
            IReadOnlyList<string> maps, IReadOnlyList<string> requiredKinds)
        {
            QuestId = questId; ConditionId = conditionId; Type = type; Map = map; Kind = kind; Count = count; Maps = maps; RequiredKinds = requiredKinds;
        }
        public string QuestId { get; }
        public string ConditionId { get; }
        public string Type { get; }
        public string Map { get; }
        public string Kind { get; }
        public int Count { get; }
        public IReadOnlyList<string> Maps { get; }
        public IReadOnlyList<string> RequiredKinds { get; }
    }
}
