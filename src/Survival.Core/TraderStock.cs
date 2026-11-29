using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace TarkovSurvival
{
    // Stock accounting only. The native adapter must validate location, payment and
    // inventory space, then commit stock and both item snapshots in one SaveStore commit.
    [DataContract]
    public sealed class TraderStock
    {
        [DataMember(IsRequired = true)] public Dictionary<string, int> Limits { get; private set; }
        [DataMember(IsRequired = true)] public Dictionary<string, int> Remaining { get; private set; }
        [DataMember(IsRequired = true)] public long IntervalSeconds { get; private set; }
        [DataMember(IsRequired = true)] public long NextRestockAt { get; private set; }
        [DataMember(IsRequired = true)] public long LastObservedAt { get; private set; }
        [DataMember(EmitDefaultValue = false)] public long PurchaseSequence { get; private set; }

        internal static TraderStock Create(IReadOnlyDictionary<string, int> limits, long interval, long now)
        {
            if (limits == null || limits.Count == 0 ||
                limits.Any(entry => string.IsNullOrWhiteSpace(entry.Key) || entry.Value <= 0) ||
                interval <= 0 || now <= 0)
                throw new ArgumentException("Trader stock requires positive limits, interval and timestamp.");
            return new TraderStock
            {
                Limits = limits.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal),
                Remaining = limits.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal),
                IntervalSeconds = interval,
                LastObservedAt = now,
                NextRestockAt = checked(now + interval)
            };
        }

        internal void Refresh(IReadOnlyDictionary<string, int> limits, long interval, long now)
        {
            Validate();
            if (limits == null || limits.Count == 0 || interval <= 0 ||
                limits.Any(entry => string.IsNullOrWhiteSpace(entry.Key) || entry.Value <= 0))
                throw new ArgumentException("Trader stock requires positive limits and interval.");
            if (now <= 0)
                throw new ArgumentOutOfRangeException(nameof(now));
            if (interval != IntervalSeconds || limits.Count != Limits.Count ||
                limits.Any(entry => !Limits.TryGetValue(entry.Key, out int value) || value != entry.Value))
                Migrate(limits, interval);
            // Reloads and clock rollback cannot reset a depleted offer or its deadline.
            long effectiveNow = Math.Max(now, LastObservedAt);
            if (effectiveNow >= NextRestockAt)
            {
                long periods = checked((effectiveNow - NextRestockAt) / IntervalSeconds + 1);
                long next = checked(NextRestockAt + checked(periods * IntervalSeconds));
                Remaining = Limits.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
                NextRestockAt = next;
            }
            LastObservedAt = effectiveNow;
        }

        // A trader's catalog changed (offers added/removed, limits or restock interval changed). Purchases already made
        // in the current period still count: an offer that existed keeps "new limit - already bought" (never below 0 or
        // above the new limit), new offers start full, removed offers are dropped, and a changed interval keeps the
        // current deadline (at most one new interval away). Nothing can be refilled early by changing the catalog.
        private void Migrate(IReadOnlyDictionary<string, int> limits, long interval)
        {
            var remaining = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var entry in limits)
            {
                int left = entry.Value;
                if (Limits.TryGetValue(entry.Key, out int oldLimit) && Remaining.TryGetValue(entry.Key, out int oldLeft))
                    left = Math.Max(0, Math.Min(entry.Value, entry.Value - (oldLimit - oldLeft)));
                remaining[entry.Key] = left;
            }
            Limits = limits.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
            Remaining = remaining;
            if (interval != IntervalSeconds)
            {
                IntervalSeconds = interval;
                NextRestockAt = Math.Min(NextRestockAt, checked(LastObservedAt + interval));
            }
        }

        internal static TraderStockPreview Preview(TraderStock source, IReadOnlyDictionary<string, int> limits, long interval, long now)
        {
            if (source == null) return new TraderStockPreview(Create(limits, interval, now), false);
            source.Validate();
            var copy = new TraderStock
            {
                Limits = source.Limits.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal),
                Remaining = source.Remaining.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal),
                IntervalSeconds = source.IntervalSeconds, NextRestockAt = source.NextRestockAt,
                LastObservedAt = source.LastObservedAt, PurchaseSequence = source.PurchaseSequence
            };
            copy.Refresh(limits, interval, now);
            return new TraderStockPreview(copy, true);
        }

        internal void Take(string offer, int quantity, long now)
        {
            if (string.IsNullOrWhiteSpace(offer) || quantity <= 0)
                throw new ArgumentException("A purchase requires an offer and a positive quantity.");
            Refresh(Limits, IntervalSeconds, now);
            if (!Remaining.TryGetValue(offer, out int available) || quantity > available)
                throw new InvalidOperationException("The requested trader stock is unavailable.");
            long nextSequence = checked(PurchaseSequence + 1);
            Remaining[offer] = available - quantity;
            PurchaseSequence = nextSequence;
        }

        internal void Validate()
        {
            if (Limits == null || Remaining == null || Limits.Count == 0 || Limits.Count != Remaining.Count ||
                IntervalSeconds <= 0 || LastObservedAt <= 0 || PurchaseSequence < 0 || NextRestockAt <= LastObservedAt ||
                NextRestockAt - LastObservedAt > IntervalSeconds ||
                Limits.Any(entry => string.IsNullOrWhiteSpace(entry.Key) || entry.Value <= 0 ||
                    !Remaining.TryGetValue(entry.Key, out int left) || left < 0 || left > entry.Value))
                throw new InvalidDataException("Invalid saved trader stock or restock deadline.");
        }
    }
}
