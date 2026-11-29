using System;
using EFT;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TarkovSurvival.Client
{
    internal static class SurvivalExitWire
    {
        internal static void Attach(Harmony harmony)
        {
            harmony.Patch(AccessTools.PropertySetter(typeof(SendRequest), nameof(SendRequest.Params)),
                prefix: new HarmonyMethod(typeof(SurvivalExitWire), nameof(BeforeParams)));
        }

        private static void BeforeParams(SendRequest __instance, ref object __0)
        {
            if (__instance.Url == null || !Uri.TryCreate(__instance.Url, UriKind.Absolute, out var uri) ||
                !uri.IsLoopback || uri.AbsolutePath != "/client/match/local/end" || !SurvivalProfile.IsActive) return;
            string original = JsonConvert.SerializeObject(__0, EftJsonConverters.SerializerSettings);
            string normalized = Normalize(original, SurvivalProfile.Matches);
            if (original != normalized) __0 = JObject.Parse(normalized);
        }

        internal static string Normalize(string body, Func<string, bool> matches)
        {
            var root = JObject.Parse(body);
            var result = Object(root, "results");
            var profile = Object(result, "profile");
            if (profile == null || !matches((string)profile.GetValue("_id", StringComparison.OrdinalIgnoreCase))) return body;
            var history = Object(Object(Object(profile, "Stats"), "Eft"), "DamageHistory");
            if (history == null) return body;
            int changed = NormalizeDamage(Object(history, "LethalDamage"));
            var parts = Object(history, "BodyParts");
            if (parts != null)
                foreach (var part in parts.Properties())
                    if (part.Value is JArray records)
                        foreach (var record in records)
                            changed += NormalizeDamage(record as JObject);
            return changed == 0 ? body : root.ToString(Formatting.None);
        }

        private static JObject Object(JObject parent, string name) => parent?.GetValue(name, StringComparison.OrdinalIgnoreCase) as JObject;

        private static int NormalizeDamage(JObject damage)
        {
            var type = damage?.GetValue("Type", StringComparison.OrdinalIgnoreCase);
            if (type?.Type != JTokenType.Integer) return 0;
            // EFT40743 emits an enum number; SPT4.1.6's DamageStats.Type is
            // a string. Preserve every other field and the actual enum meaning.
            string name = Enum.Format(typeof(EDamageType), type.Value<int>(), "G");
            ((JProperty)type.Parent).Value = name;
            return 1;
        }
    }
}
