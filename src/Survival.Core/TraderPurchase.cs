using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TarkovSurvival
{
    // The native adapter must select an offer from its trusted catalog, prepare
    // the exact product graph, validate space/location and roll back native
    // effects if publication fails. This boundary validates the saved exchange.
    public sealed class TraderOffer
    {
        public string TraderId { get; }
        public string OfferId { get; }
        public string ProductTemplate { get; }
        public string CurrencyTemplate { get; }
        public long UnitPrice { get; }
        public TraderOffer(string traderId, string offerId, string productTemplate, string currencyTemplate, long unitPrice)
        {
            if (new[] { traderId, offerId, productTemplate, currencyTemplate }.Any(string.IsNullOrWhiteSpace) ||
                unitPrice <= 0 || productTemplate == currencyTemplate)
                throw new ArgumentException("A priced, noncurrency product and stable trader/offer IDs are required.");
            TraderId = traderId; OfferId = offerId; ProductTemplate = productTemplate;
            CurrencyTemplate = currencyTemplate; UnitPrice = unitPrice;
        }
    }

    public static class TraderPurchase
    {
        public static void Verify(TraderOffer offer, int quantity, IReadOnlyList<ItemRecord> before,
            IReadOnlyList<ItemRecord> after, IReadOnlyList<ItemRecord> approvedProducts, IReadOnlyList<string> paymentIds,
            Func<ItemRecord, (int Count, string Components)> readStack)
        {
            if (offer == null || quantity <= 0 || quantity > 256 || before == null || after == null ||
                approvedProducts == null || paymentIds == null || paymentIds.Count == 0 || readStack == null)
                throw new ArgumentException("An exchange requires an offer, bounded quantity, snapshots and payment selection.");
            long due = checked(offer.UnitPrice * quantity);
            var previous = Index(before); var observed = Index(after); var goods = Index(approvedProducts);
            var payments = new HashSet<string>(paymentIds, StringComparer.Ordinal);
            if (payments.Count != paymentIds.Count || payments.Any(string.IsNullOrWhiteSpace))
                throw new InvalidDataException("Payment selection contains missing or duplicate identities.");
            if (goods.Count == 0 || goods.Keys.Any(previous.ContainsKey) || goods.Keys.Any(payments.Contains))
                throw new InvalidDataException("Purchased items require new, distinct identities.");

            var roots = goods.Values.Where(item => item.ParentId != null && !goods.ContainsKey(item.ParentId)).ToArray();
            if (roots.Length != quantity || roots.Any(item => item.TemplateId != offer.ProductTemplate ||
                !previous.ContainsKey(item.ParentId) || payments.Contains(item.ParentId) || readStack(item).Count != 1))
                throw new InvalidDataException("The approved product roots do not match the requested stock units.");
            var reached = new HashSet<string>(roots.Select(item => item.Id), StringComparer.Ordinal);
            int count;
            do
            {
                count = reached.Count;
                foreach (var item in goods.Values)
                    if (item.ParentId != null && reached.Contains(item.ParentId)) reached.Add(item.Id);
            } while (reached.Count != count);
            if (reached.Count != goods.Count)
                throw new InvalidDataException("An approved product has an orphan or cyclic item graph.");
            InventoryTransfer.Verify(approvedProducts, after.Where(item => goods.ContainsKey(item.Id)).ToArray());

            long paid = 0;
            foreach (string id in payments)
            {
                if (!previous.TryGetValue(id, out var source) || source.ParentId == null || source.TemplateId != offer.CurrencyTemplate ||
                    before.Any(item => item.ParentId == id) || after.Any(item => item.ParentId == id))
                    throw new InvalidDataException("Only carried leaf currency stacks can pay for an offer.");
                var original = readStack(source);
                if (original.Count <= 0 || string.IsNullOrWhiteSpace(original.Components))
                    throw new InvalidDataException("Currency stack data is invalid.");
                int remaining = 0;
                if (observed.TryGetValue(id, out var balance))
                {
                    var updated = readStack(balance);
                    if (balance.TemplateId != source.TemplateId || balance.ParentId != source.ParentId ||
                        balance.AddressJson != source.AddressJson || updated.Components != original.Components || updated.Count <= 0)
                        throw new InvalidDataException("Payment changed currency identity, placement or nonquantity state.");
                    remaining = updated.Count;
                }
                long spent = (long)original.Count - remaining;
                if (spent <= 0) throw new InvalidDataException("Every selected payment stack must contribute currency.");
                paid = checked(paid + spent);
            }
            if (paid != due) throw new InvalidDataException("Payment does not equal the approved purchase price.");
            InventoryTransfer.Verify(before.Where(item => !payments.Contains(item.Id)).ToArray(),
                after.Where(item => !payments.Contains(item.Id) && !goods.ContainsKey(item.Id)).ToArray());
        }

        private static Dictionary<string, ItemRecord> Index(IReadOnlyList<ItemRecord> items)
        {
            var result = new Dictionary<string, ItemRecord>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.TemplateId) ||
                    string.IsNullOrWhiteSpace(item.NativeStateJson) || string.IsNullOrWhiteSpace(item.AddressJson) || result.ContainsKey(item.Id))
                    throw new InvalidDataException("An exchange snapshot has invalid or duplicated item records.");
                result.Add(item.Id, item);
            }
            return result;
        }
    }
}
