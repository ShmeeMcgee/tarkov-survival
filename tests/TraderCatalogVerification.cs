using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TarkovSurvival.Client;

internal static class TraderCatalogVerification
{
    private static int Main(string[] args)
    {
        try
        {
            string response = File.ReadAllText(args[0]);
            var catalog = NativeTraderCatalogSnapshot.Parse(response);
            var wire = JObject.Parse(response);
            Check(catalog.Offers.Count == 2 && catalog.RestockSeconds == 3600 && catalog.PolicyId == (string)wire["Catalog"]["PolicyId"], "Installed response did not decode.");
            var bandage = catalog.Quote("aseptic-bandage");
            Check(bandage.UnitPrice == (long)wire["Catalog"]["Offers"].Single(item => (string)item["Id"] == "aseptic-bandage")["UnitPrice"] &&
                bandage.CurrencyTemplate == NativeTraderCatalogSnapshot.Rubles && bandage.ProductTemplate == "544fb25a4bdc2dfb738b4567", "Typed quote changed native pricing or identity.");
            Check(!catalog.SamePolicy(null), "A missing refresh cannot validate an old quote.");
            var reordered = (JObject)wire.DeepClone();
            reordered["Catalog"]["Offers"] = new JArray(((JArray)reordered["Catalog"]["Offers"]).Reverse().Select(item => item.DeepClone()));
            Check(catalog.SamePolicy(NativeTraderCatalogSnapshot.Parse(reordered.ToString(Formatting.Indented))), "Formatting/display order changed an equivalent policy.");
            var culture = CultureInfo.CurrentCulture;
            try { CultureInfo.CurrentCulture = new CultureInfo("tr-TR"); Check(catalog.SamePolicy(NativeTraderCatalogSnapshot.Parse(response)), "Local culture changed quote validation."); }
            finally { CultureInfo.CurrentCulture = culture; }
            Reject<NotSupportedException>(() => ((IDictionary<string, int>)catalog.StockLimits).Add("untrusted", 10));
            Reject<NotSupportedException>(() => ((IList<NativeTraderCatalogOffer>)catalog.Offers).Clear());
            Reject<InvalidDataException>(() => catalog.Quote("missing"));
            Reject<InvalidDataException>(() => NativeTraderCatalogSnapshot.Parse("{\"Available\":false}"));
            Reject<InvalidDataException>(() => NativeTraderCatalogSnapshot.Parse(new string('x', 65537)));
            Reject<JsonReaderException>(() => NativeTraderCatalogSnapshot.Parse(response.Replace("\"Available\":true", "\"Available\":true,\"Available\":true")));
            void Bad(Action<JObject> change)
            {
                var altered = (JObject)wire.DeepClone(); change(altered);
                Reject<InvalidDataException>(() => NativeTraderCatalogSnapshot.Parse(altered.ToString(Formatting.None)));
            }
            Bad(value => value["Available"] = "true");
            Bad(value => value["Unexpected"] = true);
            Bad(value => value["Catalog"]["PolicyId"] = new string('0', 64));
            Bad(value => ((JObject)value["Catalog"]).Remove("PolicyId"));
            Bad(value => value["Catalog"]["TraderId"] = "54cb50c76803fa8b248b4571");
            Bad(value => value["Catalog"]["CurrencyTemplate"] = "5696686a4bdc2da3298b456a");
            Bad(value => value["Catalog"]["RestockSeconds"] = 59);
            Bad(value => value["Catalog"]["Offers"] = new JArray());
            Bad(value => value["Catalog"]["Offers"] = new JArray(Enumerable.Range(0, 17).Select(index => wire["Catalog"]["Offers"][0].DeepClone())));
            Bad(value => value["Catalog"]["Offers"][1]["Id"] = value["Catalog"]["Offers"][0]["Id"].DeepClone());
            Bad(value => value["Catalog"]["Offers"][0]["Template"] = NativeTraderCatalogSnapshot.Rubles);
            Bad(value => value["Catalog"]["Offers"][0]["MaximumStock"] = 21);
            Bad(value => value["Catalog"]["Offers"][0]["MaximumStock"] = "2");
            Bad(value => value["Catalog"]["Offers"][0]["UnitPrice"] = 0);
            Bad(value => value["Catalog"]["Offers"][0]["UnitPrice"] = 3675.0);
            Bad(value => value["Catalog"]["Offers"][0]["UnitPrice"] = JToken.Parse("9223372036854775808"));
            Bad(value => value["Catalog"]["Offers"][0]["UnitPrice"] = (long)value["Catalog"]["Offers"][0]["UnitPrice"] + 1);
            // Re-sign malformed identities so the schema guard, rather than a
            // stale fingerprint alone, must reject the invalid quote.
            foreach (string field in new[] { "Id", "Template" })
            {
                var malformed = (JObject)wire.DeepClone();
                malformed["Catalog"]["Offers"][0][field] = (string)malformed["Catalog"]["Offers"][0][field] + "\n";
                var policy = (JObject)malformed["Catalog"];
                var canonical = new JObject { ["Schema"] = 1, ["TraderId"] = policy["TraderId"].DeepClone(),
                    ["CurrencyTemplate"] = policy["CurrencyTemplate"].DeepClone(), ["RestockSeconds"] = policy["RestockSeconds"].DeepClone(),
                    ["Offers"] = new JArray(((JArray)policy["Offers"]).OrderBy(item => (string)item["Id"], StringComparer.Ordinal).Select(item => item.DeepClone())) };
                using (var hash = SHA256.Create()) policy["PolicyId"] = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(canonical.ToString(Formatting.None)))).Replace("-", "").ToLowerInvariant();
                Reject<InvalidDataException>(() => NativeTraderCatalogSnapshot.Parse(malformed.ToString(Formatting.None)));
            }
            Console.WriteLine("PASS: actual backend catalog decoded into immutable client quotes; canonical policy verification and malformed/tampered/stale responses rejected.");
            Console.WriteLine("Parser/codec verification only; no game, profiles, native HTTP request or purchase was executed.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static void Reject<T>(Action operation) where T : Exception
    { try { operation(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
}
