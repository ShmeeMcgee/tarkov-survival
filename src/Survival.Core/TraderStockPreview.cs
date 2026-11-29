using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace TarkovSurvival
{
    // Advisory only: viewing does not register stock, reserve goods or advance a
    // durable deadline. Every purchase must still revalidate within its commit.
    public sealed class TraderStockPreview
    {
        public bool IsRegistered { get; }
        public IReadOnlyDictionary<string, int> Remaining { get; }
        public long? NextRestockAt { get; }
        public long PurchaseSequence { get; }

        internal TraderStockPreview(TraderStock stock, bool registered)
        {
            IsRegistered = registered;
            Remaining = new ReadOnlyDictionary<string, int>(stock.Remaining.ToDictionary(entry => entry.Key, entry => entry.Value, System.StringComparer.Ordinal));
            NextRestockAt = registered ? stock.NextRestockAt : (long?)null;
            PurchaseSequence = stock.PurchaseSequence;
        }
    }
}
