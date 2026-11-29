using System;
using System.IO;
using System.Runtime.Serialization;

namespace TarkovSurvival
{
    // Persist a reservation before native spawning. Never replay saved reservations:
    // an interrupted/failed native batch conservatively consumes its cooldown.
    [DataContract]
    public sealed class ReplenishmentClock
    {
        [DataMember(IsRequired = true)] public long IntervalSeconds { get; private set; }
        [DataMember(IsRequired = true)] public int PopulationLimit { get; private set; }
        [DataMember(IsRequired = true)] public long RegisteredAt { get; private set; }
        [DataMember(IsRequired = true)] public long LastObservedAt { get; private set; }
        [DataMember(IsRequired = true)] public long ReadyAt { get; private set; }
        [DataMember(IsRequired = true)] public long Generation { get; private set; }
        [DataMember(IsRequired = true)] public long LastReservedAt { get; private set; }
        [DataMember(IsRequired = true)] public int LastReservedCount { get; private set; }

        internal static ReplenishmentClock Create(long interval, int limit, long now)
        {
            if (interval <= 0 || limit <= 0 || limit > 256 || now <= 0)
                throw new ArgumentOutOfRangeException(nameof(interval), "Positive time and a population limit of 1–256 are required.");
            return new ReplenishmentClock { IntervalSeconds = interval, PopulationLimit = limit,
                RegisteredAt = now, LastObservedAt = now, ReadyAt = checked(now + interval) };
        }

        internal void Observe(long interval, int limit, long now)
        {
            Validate();
            if (interval != IntervalSeconds || limit != PopulationLimit)
                throw new InvalidOperationException("Replenishment policy changed; migrate the saved clock explicitly.");
            if (now <= 0) throw new ArgumentOutOfRangeException(nameof(now));
            LastObservedAt = Math.Max(now, LastObservedAt);
        }

        internal ReplenishmentGrant Reserve(string map, string channel, long now, int requested, int observedPopulation)
        {
            Validate();
            if (now <= 0 || requested <= 0 || requested > 256 || observedPopulation < 0)
                throw new ArgumentOutOfRangeException(nameof(requested));
            long effectiveNow = Math.Max(now, LastObservedAt);
            LastObservedAt = effectiveNow;
            if (effectiveNow < ReadyAt || observedPopulation >= PopulationLimit) return null;
            int count = Math.Min(requested, PopulationLimit - observedPopulation);
            long next = checked(effectiveNow + IntervalSeconds), generation = checked(Generation + 1);
            ReadyAt = next; Generation = generation; LastReservedAt = effectiveNow; LastReservedCount = count;
            return new ReplenishmentGrant(map, channel, generation, count, next);
        }

        internal void Validate()
        {
            if (IntervalSeconds <= 0 || PopulationLimit <= 0 || PopulationLimit > 256 || RegisteredAt <= 0 ||
                LastObservedAt < RegisteredAt || Generation < 0 || ReadyAt <= 0 ||
                (Generation == 0 && (LastReservedAt != 0 || LastReservedCount != 0 ||
                    ReadyAt <= RegisteredAt || ReadyAt - RegisteredAt != IntervalSeconds)) ||
                (Generation > 0 && (LastReservedAt < RegisteredAt || LastReservedAt > LastObservedAt ||
                    LastReservedCount <= 0 || LastReservedCount > PopulationLimit || ReadyAt <= LastReservedAt ||
                    ReadyAt - LastReservedAt != IntervalSeconds)))
                throw new InvalidDataException("Invalid saved replenishment clock.");
        }
    }

    public sealed class ReplenishmentGrant
    {
        public string Map { get; }
        public string Channel { get; }
        public long Generation { get; }
        public int Count { get; }
        public long NextEligibleAt { get; }
        internal ReplenishmentGrant(string map, string channel, long generation, int count, long next)
        { Map = map; Channel = channel; Generation = generation; Count = count; NextEligibleAt = next; }
    }
}
