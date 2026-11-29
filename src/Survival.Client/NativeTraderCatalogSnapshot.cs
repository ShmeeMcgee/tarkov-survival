using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TarkovSurvival.Client
{
    internal sealed class NativeTraderCatalogOffer
    {
        public string Id { get; }
        public string Template { get; }
        public int MaximumStock { get; }
        public long UnitPrice { get; }
        internal NativeTraderCatalogOffer(string id, string template, int maximumStock, long unitPrice)
        { Id = id; Template = template; MaximumStock = maximumStock; UnitPrice = unitPrice; }
    }

    internal sealed class NativeTraderCatalogSnapshot
    {
        internal const string Therapist = "54cb57776803fa99248b456e";
        internal const string Rubles = "5449016a4bdc2d6f028b456f";
        public string TraderId { get; }
        public string CurrencyTemplate { get; }
        public long RestockSeconds { get; }
        public string PolicyId { get; }
        public IReadOnlyList<NativeTraderCatalogOffer> Offers { get; }
        public IReadOnlyDictionary<string, int> StockLimits { get; }
        private NativeTraderCatalogSnapshot(string trader, string currency, long interval, string policy, NativeTraderCatalogOffer[] offers)
        {
            TraderId = trader; CurrencyTemplate = currency; RestockSeconds = interval; PolicyId = policy;
            Offers = Array.AsReadOnly(offers);
            StockLimits = new ReadOnlyDictionary<string, int>(offers.ToDictionary(offer => offer.Id, offer => offer.MaximumStock, StringComparer.Ordinal));
        }
        public TraderOffer Quote(string id)
        {
            var offer = Offers.SingleOrDefault(candidate => candidate.Id == id);
            if (offer == null) throw new InvalidDataException("The selected field offer is unavailable.");
            return new TraderOffer(TraderId, offer.Id, offer.Template, CurrencyTemplate, offer.UnitPrice);
        }
        public bool SamePolicy(NativeTraderCatalogSnapshot other) => other != null && PolicyId == other.PolicyId;

        public static NativeTraderCatalogSnapshot Parse(string response)
        {
            if (string.IsNullOrWhiteSpace(response) || response.Length > 65536)
                throw new InvalidDataException("The field catalog response is missing or oversized.");
            var root = JObject.Parse(response, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            Only(root, "Available", "Reason", "Catalog");
            if (root["Available"]?.Type != JTokenType.Boolean || root["Available"].Value<bool>() != true)
                throw new InvalidDataException("The field catalog is unavailable for this session.");
            if (!(root["Catalog"] is JObject catalog)) throw new InvalidDataException("Missing field catalog.");
            Only(catalog, "TraderId", "CurrencyTemplate", "RestockSeconds", "Offers", "PolicyId");
            string trader = Text(catalog, "TraderId"), currency = Text(catalog, "CurrencyTemplate"), policy = Text(catalog, "PolicyId");
            long interval = Integer(catalog, "RestockSeconds");
            if (NativeTraderRoster.Find(trader) == null || currency != Rubles || interval < 60 || interval > 86400 ||
                !Regex.IsMatch(policy, @"\A[a-f0-9]{64}\z", RegexOptions.CultureInvariant) ||
                !(catalog["Offers"] is JArray wire) || wire.Count < 1 || wire.Count > 16)
                throw new InvalidDataException("Unsupported field catalog policy.");
            var offers = new List<NativeTraderCatalogOffer>(); var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var token in wire)
            {
                if (!(token is JObject item)) throw new InvalidDataException("Invalid field offer.");
                Only(item, "Id", "Template", "MaximumStock", "UnitPrice");
                string id = Text(item, "Id"), template = Text(item, "Template");
                long maximum = Integer(item, "MaximumStock"), price = Integer(item, "UnitPrice");
                if (id.Length > 64 || !Regex.IsMatch(id, @"\A[a-z0-9][a-z0-9_-]*\z", RegexOptions.CultureInvariant) || !ids.Add(id) ||
                    !Regex.IsMatch(template, @"\A[a-f0-9]{24}\z", RegexOptions.CultureInvariant) || template == currency ||
                    maximum < 1 || maximum > 20 || price <= 0)
                    throw new InvalidDataException("Invalid field offer identity, price or stock.");
                offers.Add(new NativeTraderCatalogOffer(id, template, (int)maximum, price));
            }
            var canonicalOffers = new JArray(offers.OrderBy(offer => offer.Id, StringComparer.Ordinal).Select(offer => new JObject
                { ["Id"] = offer.Id, ["Template"] = offer.Template, ["MaximumStock"] = offer.MaximumStock, ["UnitPrice"] = offer.UnitPrice }));
            var canonical = new JObject { ["Schema"] = 1, ["TraderId"] = trader, ["CurrencyTemplate"] = currency,
                ["RestockSeconds"] = interval, ["Offers"] = canonicalOffers };
            string digest;
            using (var hash = SHA256.Create()) digest = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(canonical.ToString(Formatting.None)))).Replace("-", "").ToLowerInvariant();
            if (digest != policy) throw new InvalidDataException("The field quote does not match its policy fingerprint.");
            return new NativeTraderCatalogSnapshot(trader, currency, interval, policy, offers.ToArray());
        }
        private static void Only(JObject value, params string[] names)
        { if (value.Properties().Any(property => !names.Contains(property.Name, StringComparer.Ordinal))) throw new InvalidDataException("Unknown catalog field."); }
        private static string Text(JObject value, string key)
        {
            if (value[key]?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)value[key])) throw new InvalidDataException("Invalid catalog text field.");
            return (string)value[key];
        }
        private static long Integer(JObject value, string key)
        {
            if (value[key]?.Type != JTokenType.Integer || !long.TryParse(value[key].ToString(Formatting.None), NumberStyles.Integer, CultureInfo.InvariantCulture, out long number))
                throw new InvalidDataException("Invalid catalog integer field.");
            return number;
        }
    }
}
