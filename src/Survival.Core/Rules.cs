using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace TarkovSurvival
{
    [DataContract]
    public sealed class Rules
    {
        public const string BuildingMapMessage = "Building is allowed only on Woods, Lighthouse and Shoreline.";
        public static bool AllowsBuilding(string map) =>
            string.Equals(map, "Woods", System.StringComparison.OrdinalIgnoreCase) ||
            string.Equals(map, "Lighthouse", System.StringComparison.OrdinalIgnoreCase) ||
            string.Equals(map, "Shoreline", System.StringComparison.OrdinalIgnoreCase);
        [DataMember(IsRequired = true)] public int MeleeYield { get; private set; }
        [DataMember(IsRequired = true)] public long TreeRegrowthSeconds { get; private set; }
        [DataMember(IsRequired = true)] public long CorpseLifetimeSeconds { get; private set; }
        [DataMember(IsRequired = true)] public Dictionary<string, int> WoodCosts { get; private set; }

        private static readonly Dictionary<string, int> DefaultCosts = new Dictionary<string, int>(StringComparer.Ordinal)
        { ["window"] = 8, ["shutter"] = 3, ["stairs"] = 10, ["triangle"] = 6 };

        public static Rules Load(string path)
        {
            var serializer = new DataContractJsonSerializer(typeof(Rules), new DataContractJsonSerializerSettings
            {
                UseSimpleDictionaryFormat = true
            });
            using (var input = File.OpenRead(path))
            {
                var rules = (Rules)serializer.ReadObject(input);
                if (rules == null || rules.MeleeYield <= 0 ||
                    rules.TreeRegrowthSeconds <= 0 || rules.CorpseLifetimeSeconds <= 0 ||
                    rules.WoodCosts == null || rules.WoodCosts.Count == 0 ||
                    rules.WoodCosts.Any(recipe => string.IsNullOrWhiteSpace(recipe.Key) || recipe.Value <= 0))
                {
                    throw new InvalidDataException("Invalid harvest, cleanup or wood recipe settings.");
                }
                // Recipes added after a player's survival.json was written get their built-in cost.
                foreach (var recipe in DefaultCosts)
                    if (!rules.WoodCosts.ContainsKey(recipe.Key)) rules.WoodCosts[recipe.Key] = recipe.Value;
                foreach (var recipe in Deployable.DefaultCosts)
                    if (!rules.WoodCosts.ContainsKey(recipe.Key)) rules.WoodCosts[recipe.Key] = recipe.Value;
                return rules;
            }
        }
    }
}
