using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace TarkovSurvival
{
    [DataContract]
    public sealed class Campaign
    {
        [DataMember(IsRequired = true)] public int Schema { get; private set; } = 1;
        [DataMember(IsRequired = true)] public long Revision { get; internal set; }
        [DataMember(IsRequired = true)] public WorldPosition Position { get; private set; }
        [DataMember(IsRequired = true)] public WorldPosition InitialSpawn { get; private set; }
        [DataMember] public string HealthJson { get; private set; }
        [DataMember(EmitDefaultValue = false)] public long? GameClockTicks { get; private set; }
        [DataMember(EmitDefaultValue = false)] public long? CheckpointUnixTime { get; private set; }
        [DataMember] public int Wood { get; private set; }
        [DataMember] public string BaseMarkerId { get; private set; }
        [DataMember] public Arrival PendingArrival { get; private set; }
        [DataMember(IsRequired = true)] public List<ItemRecord> PlayerItems { get; private set; } = new List<ItemRecord>();
        [DataMember(EmitDefaultValue = false)] public List<ItemRecord> PreservedPouchItems { get; private set; }
        [DataMember(EmitDefaultValue = false)] public List<ItemRecord> QuestItems { get; private set; }
        [DataMember(IsRequired = true)] public Dictionary<string, MapState> Maps { get; private set; } = new Dictionary<string, MapState>();
        [DataMember(EmitDefaultValue = false)] public Dictionary<string, TraderStock> Traders { get; private set; }
        [DataMember(EmitDefaultValue = false)] public string QuestProgressJson { get; private set; }
        [DataMember(EmitDefaultValue = false)] public string StatisticsReceipt { get; private set; }
        public const int MaximumQuestProgressLength = 4 * 1024 * 1024;
        public string ResumeMap => PendingArrival?.Map ?? Position?.Map;

        public void ObserveReplenishment(string channel, long interval, int populationLimit, long now)
        {
            RequireActiveMap(Position?.Map);
            ValidateReplenishmentChannel(channel);
            var map = GetMap(Position.Map);
            if (map.Replenishment == null)
                map.Replenishment = new Dictionary<string, ReplenishmentClock>(StringComparer.Ordinal);
            if (map.Replenishment.TryGetValue(channel, out var clock)) clock.Observe(interval, populationLimit, now);
            else
            {
                if (map.Replenishment.Count >= 64) throw new InvalidOperationException("Too many replenishment channels.");
                map.Replenishment.Add(channel, ReplenishmentClock.Create(interval, populationLimit, now));
            }
        }

        public ReplenishmentGrant ReserveReplenishment(string channel, long now, int requested, int observedPopulation)
        {
            RequireActiveMap(Position?.Map);
            ValidateReplenishmentChannel(channel);
            if (GetMap(Position.Map).Replenishment == null ||
                !GetMap(Position.Map).Replenishment.TryGetValue(channel, out var clock))
                throw new InvalidOperationException("Register the map's replenishment clock before reserving a batch.");
            return clock.Reserve(Position.Map, channel, now, requested, observedPopulation);
        }

        private static void ValidateReplenishmentChannel(string channel)
        {
            if (string.IsNullOrEmpty(channel) || channel.Length > 64 ||
                channel.Any(c => !(c >= 'a' && c <= 'z') && !(c >= '0' && c <= '9') && c != '-' && c != '_'))
                throw new InvalidDataException("Use a stable lower-case replenishment channel ID.");
        }

        public TraderStockPreview PreviewTraderStock(string traderId, IReadOnlyDictionary<string, int> limits, long interval, long now)
        {
            RequireActiveMap(Position?.Map);
            if (string.IsNullOrWhiteSpace(traderId)) throw new ArgumentException("A stable trader ID is required.");
            TraderStock stock = null;
            Traders?.TryGetValue(traderId, out stock);
            return TraderStock.Preview(stock, limits, interval, now);
        }

        public void RefreshTraderStock(string traderId, IReadOnlyDictionary<string, int> limits, long interval, long now)
        {
            RequireActiveMap(Position?.Map);
            if (string.IsNullOrWhiteSpace(traderId))
                throw new ArgumentException("A stable trader ID is required.");
            if (Traders == null)
                Traders = new Dictionary<string, TraderStock>(StringComparer.Ordinal);
            if (Traders.TryGetValue(traderId, out TraderStock stock))
                stock.Refresh(limits, interval, now);
            else
                Traders.Add(traderId, TraderStock.Create(limits, interval, now));
        }

        // Native payment and delivery belong in the same commit as this debit.
        // This method alone does not constitute an approved trade.
        public void ConsumeTraderStock(string traderId, string offer, int quantity, long now)
        {
            RequireActiveMap(Position?.Map);
            if (string.IsNullOrWhiteSpace(traderId) || Traders == null ||
                !Traders.TryGetValue(traderId, out TraderStock stock))
                throw new InvalidOperationException("The trader has not been registered.");
            stock.Take(offer, quantity, now);
        }

        public bool NeedsHomeReturnFrom(string map) =>
            !string.IsNullOrEmpty(map) && PendingArrival?.Kind == "respawn" &&
            string.Equals(Position?.Map, map, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(ResumeMap, map, StringComparison.OrdinalIgnoreCase);

        public void Start(WorldPosition initialSpawn, string healthJson)
        {
            if (InitialSpawn != null)
                throw new InvalidOperationException("This campaign has already started.");
            InitialSpawn = initialSpawn;
            Position = initialSpawn;
            HealthJson = healthJson;
            GetMap(initialSpawn.Map);
        }

        public void Checkpoint(WorldPosition position, string healthJson, IEnumerable<ItemRecord> items,
                               long? gameClockTicks = null, long? checkpointUnixTime = null, string questProgressJson = null)
        {
            RequireActiveMap(position.Map);
            if (gameClockTicks <= 0 || gameClockTicks > DateTime.MaxValue.Ticks || checkpointUnixTime <= 0)
                throw new ArgumentOutOfRangeException(nameof(gameClockTicks), "Checkpoint times must be valid.");
            ValidateQuestProgress(questProgressJson);
            Position = position;
            HealthJson = healthJson;
            PlayerItems = items.ToList();
            GameClockTicks = gameClockTicks ?? GameClockTicks;
            CheckpointUnixTime = checkpointUnixTime ?? CheckpointUnixTime;
            QuestProgressJson = questProgressJson ?? QuestProgressJson;
        }

        // Separate native quest objects have their own owner/root, outside the
        // equipment grid. Call inside the same transaction as the player/journal.
        public void CheckpointQuestInventory(IReadOnlyList<ItemRecord> observed)
        {
            RequireActiveMap(Position?.Map);
            if (observed == null || observed.Count > 8192)
                throw new InvalidDataException("A bounded native quest inventory is required.");
            var snapshot = observed.ToList();
            ValidateItems(snapshot, new HashSet<string>(StringComparer.Ordinal));
            Require(snapshot.Count == 0 || snapshot.Count(item => item.ParentId == null) == 1,
                "A quest inventory requires exactly one root.");
            QuestItems = snapshot;
        }

        internal void VerifyQuestInventory(IReadOnlyList<ItemRecord> observed)
        {
            if (observed == null) throw new ArgumentNullException(nameof(observed));
            InventoryTransfer.Verify(QuestItems ?? new List<ItemRecord>(), observed);
        }

        // Statistics finalize after the death/transit inventory transaction. Updating
        // their saved metadata must not cancel that pending arrival or recapture gear.
        public void UpdateQuestProgress(string questProgressJson, string statisticsReceipt = null)
        {
            if (InitialSpawn == null || questProgressJson == null)
                throw new InvalidOperationException("An existing campaign and native journal are required.");
            ValidateQuestProgress(questProgressJson);
            if (statisticsReceipt != null && (statisticsReceipt.Length != 32 || !statisticsReceipt.All(Uri.IsHexDigit)))
                throw new InvalidDataException("The finalized statistics receipt is invalid.");
            QuestProgressJson = questProgressJson;
            StatisticsReceipt = statisticsReceipt ?? StatisticsReceipt;
        }

        private static void ValidateQuestProgress(string json)
        {
            if (json != null && (string.IsNullOrWhiteSpace(json) || json.Length > MaximumQuestProgressLength))
                throw new InvalidDataException("The native quest checkpoint is empty or too large.");
        }

        public void StrikeTree(string treeId, long now, Rules rules)
        {
            RequireActiveMap(Position?.Map);
            var map = Maps[Position.Map];
            if (string.IsNullOrWhiteSpace(treeId) || now <= 0)
                throw new ArgumentException("A stable tree ID and positive UNIX timestamp are required.");
            if (map.TreesReadyAt.TryGetValue(treeId, out long readyAt) && now < readyAt)
                throw new InvalidOperationException("This tree has not regrown.");

            if (map.TreeStrikes == null)
                map.TreeStrikes = new Dictionary<string, int>();
            map.TreeStrikes.TryGetValue(treeId, out int previous);
            if (previous + 1 < BaseMarkerStore.MeleeStrikesPerHarvest)
            {
                map.TreeStrikes[treeId] = previous + 1;
                return;
            }
            int total = checked(Wood + rules.MeleeYield);
            map.TreesReadyAt[treeId] = checked(now + rules.TreeRegrowthSeconds);
            map.TreeStrikes.Remove(treeId);
            Wood = total;
        }

        public void PlaceApproved(string kind, WorldPosition position, Rules rules)
        {
            RequireActiveMap(position.Map);
            if (!Rules.AllowsBuilding(position.Map)) throw new InvalidOperationException(Rules.BuildingMapMessage);
            if (!rules.WoodCosts.TryGetValue(kind, out int cost) || Wood < cost)
                throw new InvalidOperationException("The recipe is unavailable or requires more wood.");

            var building = new Building
            {
                Id = Guid.NewGuid().ToString("N"),
                Kind = kind,
                Position = position
            };
            Maps[position.Map].Buildings.Add(building);
            Wood -= cost;
            if (kind == "bedroll")
                BaseMarkerId = building.Id;
        }

        // An empty storage box taken down: only its own root record may be left in it.
        public void RemoveEmptyStorage(string id, string map)
        {
            RequireActiveMap(map);
            var buildings = Maps[map].Buildings;
            var box = buildings.SingleOrDefault(piece => piece.Id == id && piece.Kind == "storage");
            if (box == null) return;   // never registered in the campaign: nothing to remove here
            if (box.Items.Any(item => item?.ParentId != null))
                throw new InvalidOperationException("The storage box still holds items.");
            buildings.Remove(box);
        }

        public void RegisterNativeStorage(string id, WorldPosition position, IReadOnlyList<ItemRecord> observed)
        {
            if (position?.IsValid != true || string.IsNullOrWhiteSpace(id) || observed == null ||
                !observed.Any(item => item?.Id == id && item.ParentId == null))
                throw new ArgumentException("A native storage placement needs a valid position and its matching inventory root.");
            RequireActiveMap(position.Map);
            var buildings = Maps[position.Map].Buildings;
            var existing = buildings.SingleOrDefault(piece => piece.Id == id);
            if (existing != null)
            {
                if (existing.Kind != "storage" || existing.Position.X != position.X ||
                    existing.Position.Y != position.Y || existing.Position.Z != position.Z ||
                    existing.Position.Yaw != position.Yaw)
                    throw new InvalidDataException("The saved storage placement conflicts with its campaign record.");
                InventoryTransfer.Verify(existing.Items, observed);
                return;
            }
            if (observed.Count != 1)
                throw new InvalidDataException("An unregistered toolbox already contains items.");
            var storage = new Building { Id = id, Kind = "storage", Position = position };
            storage.Items.Add(observed[0]);
            buildings.Add(storage);
        }

        // The game must validate the address, footprint and restrictions before proposing a move.
        public void MoveApproved(string sourceId, string destinationId, string itemId,
                                 string parentId, string addressJson)
        {
            RequireActiveMap(Position?.Map);
            InventoryTransfer.Apply(Inventory(sourceId), Inventory(destinationId), itemId, parentId, addressJson);
        }

        public void BeginTransit(string destinationMap, string destinationPointId)
        {
            RequireActiveMap(Position?.Map);
            if (string.IsNullOrWhiteSpace(destinationMap) ||
                string.Equals(destinationMap, Position.Map, StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(destinationPointId))
                throw new InvalidOperationException("Transit needs a destination map and registered arrival point.");
            PendingArrival = new Arrival { Kind = "transit", Map = destinationMap, PointId = destinationPointId };
        }

        public bool IsPendingTransitDestination(string map) =>
            PendingArrival?.Kind == "transit" &&
            string.Equals(PendingArrival.Map, map, StringComparison.OrdinalIgnoreCase);

        public void CommitDeath(long now, Rules rules, WorldPosition observedBaseClaim = null, bool destroyCarriedItems = false, string securePouchId = null)
        {
            RequireActiveMap(Position?.Map);
            if (now <= 0)
                throw new ArgumentOutOfRangeException(nameof(now));
            if (!destroyCarriedItems && QuestItems?.Count > 0)
                throw new InvalidOperationException("Separate quest inventory requires the permanent carried-item loss policy.");
            if (securePouchId != null && !destroyCarriedItems)
                throw new InvalidOperationException("Pouch protection requires permanent loss outside the pouch.");
            var protectedItems = securePouchId == null ? null : SecurePouchSnapshot.Capture(PlayerItems, securePouchId);
            var protectedIds = new HashSet<string>(protectedItems?.Select(item => item.Id) ?? Enumerable.Empty<string>(), StringComparer.Ordinal);

            var marker = Maps.Values.SelectMany(map => map.Buildings).SingleOrDefault(building => building.Id == BaseMarkerId);
            if (marker != null && !Rules.AllowsBuilding(marker.Position.Map)) marker = null;
            if (observedBaseClaim != null)
            {
                if (!observedBaseClaim.IsValid)
                    throw new ArgumentException("The observed base claim has an invalid position.", nameof(observedBaseClaim));
                if (!Rules.AllowsBuilding(observedBaseClaim.Map))
                    throw new InvalidOperationException(Rules.BuildingMapMessage);
                if (marker == null)
                    marker = new Building { Id = Guid.NewGuid().ToString("N"), Kind = "bedroll" };
                else
                    Maps[marker.Position.Map].Buildings.Remove(marker);
                marker.Position = observedBaseClaim;
                GetMap(observedBaseClaim.Map).Buildings.Add(marker);
                BaseMarkerId = marker.Id;
            }
            Maps[Position.Map].Corpses.Add(new Corpse
            {
                Id = Guid.NewGuid().ToString("N"),
                Position = Position,
                ExpiresAt = checked(now + rules.CorpseLifetimeSeconds),
                Wood = destroyCarriedItems ? 0 : Wood,
                Items = destroyCarriedItems ? new List<ItemRecord>() : PlayerItems,
                DestroyedItemIds = destroyCarriedItems ? PlayerItems.Concat(QuestItems ?? new List<ItemRecord>()).Where(item => !protectedIds.Contains(item.Id)).Select(item => item.Id).ToList() : null
            });
            PreservedPouchItems = protectedItems;
            PlayerItems = new List<ItemRecord>();
            if (QuestItems != null) QuestItems = new List<ItemRecord>();
            HealthJson = null;
            Wood = 0;
            PendingArrival = new Arrival
            {
                Kind = "respawn",
                Map = marker?.Position.Map ?? InitialSpawn.Map,
                PointId = marker?.Id,
                PreferredPosition = marker?.Position ?? InitialSpawn
            };
        }

        public void CompleteArrival(WorldPosition safePosition, string restoredHealthJson = null)
        {
            if (PendingArrival?.Kind == "respawn-choice")
                throw new InvalidOperationException("Select a respawn before completing arrival.");
            if (PendingArrival == null || !string.Equals(PendingArrival.Map, safePosition.Map,
                PendingArrival.Kind == "transit" ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new InvalidOperationException("The position does not match the pending arrival map.");
            if (PendingArrival.Kind == "respawn")
            {
                if (string.IsNullOrWhiteSpace(restoredHealthJson))
                    throw new InvalidOperationException("Respawn needs a fresh health snapshot.");
                HealthJson = restoredHealthJson;
            }
            GetMap(safePosition.Map);
            Position = safePosition;
            PendingArrival = null;
        }

        public const string RandomWoodsRespawn = "random-woods";

        internal void ReleasePreservedPouch(IReadOnlyList<ItemRecord> equipment)
        {
            if (PreservedPouchItems == null) return;
            if (PendingArrival?.Kind != "respawn") throw new InvalidOperationException("Pouch restoration requires a selected respawn.");
            SecurePouchSnapshot.VerifyRestored(PreservedPouchItems, equipment);
            PreservedPouchItems = null;
        }

        public void AwaitRespawnChoice(IReadOnlyList<Building> bedrolls)
        {
            if (PendingArrival?.Kind != "respawn" || PendingArrival.BedrollChoices != null || PendingArrival.RandomSpawn || !ValidRespawnChoices(bedrolls))
                throw new InvalidOperationException("A committed death and valid owned bedrolls are required.");
            PendingArrival = new Arrival
            {
                Kind = "respawn-choice", Map = "Woods",
                BedrollChoices = bedrolls.Select(bed => new Building
                {
                    Id = bed.Id, Kind = "bedroll", Name = bed.Name, Position = CopyPosition(bed.Position)
                }).ToList()
            };
        }

        public void ChooseRespawn(string id)
        {
            if (PendingArrival?.Kind != "respawn-choice" || !ValidRespawnChoices(PendingArrival.BedrollChoices))
                throw new InvalidOperationException("There is no committed death awaiting a choice.");
            var choices = PendingArrival.BedrollChoices;
            var selected = choices.SingleOrDefault(bed => bed.Id == id);
            if (id != RandomWoodsRespawn && selected == null)
                throw new InvalidOperationException("The selected bedroll does not belong to this death.");
            PendingArrival = new Arrival
            {
                Kind = "respawn", Map = selected?.Position.Map ?? "Woods", PointId = id,
                PreferredPosition = selected == null ? null : CopyPosition(selected.Position),
                RandomSpawn = selected == null, BedrollChoices = choices
            };
        }

        private static WorldPosition CopyPosition(WorldPosition source) => new WorldPosition
        { Map = source.Map, X = source.X, Y = source.Y, Z = source.Z, Yaw = source.Yaw };

        private static bool ValidRespawnChoices(IReadOnlyList<Building> choices) => choices != null &&
            choices.Count <= BaseMarkerStore.MaximumBedrolls && choices.All(bed => bed != null && bed.Kind == "bedroll" &&
                !string.IsNullOrWhiteSpace(bed.Id) && bed.Id != RandomWoodsRespawn && bed.Position?.IsValid == true &&
                Rules.AllowsBuilding(bed.Position.Map) && bed.Items?.Count == 0 && (bed.Name == null || BaseMarkerStore.ValidBedrollName(bed.Name))) &&
            choices.Select(bed => bed.Id).Distinct(StringComparer.Ordinal).Count() == choices.Count;

        public int CleanupExpiredCorpses(long now)
        {
            if (now <= 0)
                throw new ArgumentOutOfRangeException(nameof(now));
            int removed = 0;
            foreach (var map in Maps.Values)
                removed += map.Corpses.RemoveAll(corpse => corpse.ExpiresAt <= now);
            return removed;
        }

        public void RecordCorpseAppearance(string map, string corpseId, string equipmentRootId, string appearanceJson, long now)
        {
            RequireActiveMap(map);
            if (string.IsNullOrWhiteSpace(appearanceJson) || appearanceJson.Length > 65536 || now <= 0)
                throw new ArgumentException("Corpse appearance requires bounded native data and a positive timestamp.");

            var corpse = Maps[map].Corpses.SingleOrDefault(candidate => candidate.Id == corpseId);
            if (corpse == null || corpse.ExpiresAt <= now ||
                !corpse.Items.Any(item => item.Id == equipmentRootId && item.ParentId == null))
                throw new InvalidOperationException("The observed body does not match a current corpse record.");
            corpse.NativeAppearanceJson = appearanceJson;
        }

        public void RecoverApprovedWood(string corpseId)
        {
            RequireActiveMap(Position?.Map);
            var corpse = Maps[Position.Map].Corpses.Single(candidate => candidate.Id == corpseId);
            Wood = checked(Wood + corpse.Wood);
            corpse.Wood = 0;
        }

        private List<ItemRecord> Inventory(string id)
        {
            if (id == "player")
                return PlayerItems;

            var map = Maps[Position.Map];
            var building = map.Buildings.SingleOrDefault(candidate => candidate.Id == id && candidate.Kind == "storage");
            if (building != null)
                return building.Items;
            return map.Corpses.Single(corpse => corpse.Id == id).Items;
        }

        private MapState GetMap(string id)
        {
            if (!Maps.TryGetValue(id, out MapState map))
            {
                map = new MapState();
                Maps.Add(id, map);
            }
            return map;
        }

        internal void VerifyInventory(string owner, IReadOnlyList<ItemRecord> observed)
        {
            InventoryTransfer.Verify(Inventory(owner), observed);
        }

        internal void VerifyNewPurchaseIdentities(IReadOnlyList<ItemRecord> products)
        {
            var incoming = new HashSet<string>(products.Select(item => item.Id), StringComparer.Ordinal);
            if (PlayerItems.Any(item => incoming.Contains(item.Id)) || QuestItems?.Any(item => incoming.Contains(item.Id)) == true || Maps.Values.Any(map =>
                map.Buildings.Any(building => building.Items.Any(item => incoming.Contains(item.Id))) ||
                map.Corpses.Any(corpse => corpse.Items.Any(item => incoming.Contains(item.Id)) ||
                    corpse.DestroyedItemIds?.Any(incoming.Contains) == true)))
                throw new InvalidDataException("A purchased item identity already belongs to the saved campaign.");
        }

        internal void VerifyStorageInventory(string storageId, IReadOnlyList<ItemRecord> observed)
        {
            InventoryTransfer.Verify(StorageOnActiveMap(storageId).Items, observed);
        }

        internal void ReplaceStorageInventory(string storageId, IReadOnlyList<ItemRecord> observed)
        {
            StorageOnActiveMap(storageId).Items = observed.ToList();
        }

        private Building StorageOnActiveMap(string storageId)
        {
            RequireActiveMap(Position?.Map);
            var storage = Maps[Position.Map].Buildings.SingleOrDefault(building =>
                building.Id == storageId && building.Kind == "storage");
            if (storage == null)
                throw new InvalidOperationException("The storage box is unavailable on the active map.");
            return storage;
        }

        internal void VerifyCorpseRecovery(string corpseId, string itemId, IReadOnlyList<ItemRecord> observed, long now)
        {
            if (now <= 0)
                throw new ArgumentOutOfRangeException(nameof(now));
            RequireActiveMap(Position?.Map);
            var corpse = Maps[Position.Map].Corpses.SingleOrDefault(candidate => candidate.Id == corpseId);
            if (corpse == null || corpse.ExpiresAt <= now)
                throw new InvalidOperationException("The corpse is unavailable on the active map.");
            if (!corpse.Items.Any(item => item.Id == itemId && item.ParentId != null))
                throw new InvalidOperationException("Only an item inside the corpse inventory can be recovered.");
            InventoryTransfer.Verify(corpse.Items, observed);
        }

        internal void RequireActiveMap(string map)
        {
            if (Position == null || PendingArrival != null || Position.Map != map)
                throw new InvalidOperationException("The operation requires a living player on the active map.");
        }

        internal void Validate()
        {
            Require(Schema == 1 && Revision > 0, "Unsupported save schema or revision.");
            Require(InitialSpawn?.IsValid == true && Position?.IsValid == true, "Missing world position.");
            Require((!GameClockTicks.HasValue || (GameClockTicks > 0 && GameClockTicks <= DateTime.MaxValue.Ticks)) &&
                (!CheckpointUnixTime.HasValue || CheckpointUnixTime > 0), "Invalid checkpoint time.");
            Require(Maps != null && Maps.ContainsKey(InitialSpawn.Map) && Maps.ContainsKey(Position.Map), "Missing map state.");
            Require(Wood >= 0, "Invalid wood balance.");
            Require(QuestProgressJson == null || (!string.IsNullOrWhiteSpace(QuestProgressJson) &&
                QuestProgressJson.Length <= MaximumQuestProgressLength), "Invalid native quest checkpoint.");
            Require(StatisticsReceipt == null || (StatisticsReceipt.Length == 32 && StatisticsReceipt.All(Uri.IsHexDigit)),
                "Invalid finalized statistics receipt.");
            if (Traders != null)
                foreach (var entry in Traders)
                {
                    Require(!string.IsNullOrWhiteSpace(entry.Key) && entry.Value != null, "Invalid trader ID.");
                    entry.Value.Validate();
                }
            var itemIds = new HashSet<string>(StringComparer.Ordinal);
            var entityIds = new HashSet<string>(StringComparer.Ordinal);
            ValidateItems(PlayerItems, itemIds);
            if (PreservedPouchItems != null)
            {
                Require(PendingArrival?.Kind == "respawn" || PendingArrival?.Kind == "respawn-choice", "Living inventory cannot also own a retained pouch.");
                SecurePouchSnapshot.Validate(PreservedPouchItems);
                ValidateItems(PreservedPouchItems, itemIds);
            }
            if (QuestItems != null)
            {
                Require(QuestItems.Count <= 8192, "Quest inventory is too large.");
                ValidateItems(QuestItems, itemIds);
                Require(QuestItems.Count == 0 || QuestItems.Count(item => item.ParentId == null) == 1,
                    "A quest inventory requires exactly one root.");
            }
            Building marker = null;

            foreach (var entry in Maps)
            {
                var map = entry.Value;
                Require(!string.IsNullOrWhiteSpace(entry.Key) && map != null && map.Buildings != null &&
                        map.Corpses != null && map.TreesReadyAt != null, "Invalid map state.");
                if (map.Replenishment != null)
                {
                    Require(map.Replenishment.Count <= 64, "Too many saved replenishment channels.");
                    foreach (var clock in map.Replenishment)
                    {
                        ValidateReplenishmentChannel(clock.Key);
                        Require(clock.Value != null, "Missing replenishment clock.");
                        clock.Value.Validate();
                    }
                }
                foreach (var building in map.Buildings)
                {
                    Require(building != null && !string.IsNullOrWhiteSpace(building.Id) && entityIds.Add(building.Id) &&
                            building.Position?.IsValid == true && building.Position.Map == entry.Key &&
                            !string.IsNullOrWhiteSpace(building.Kind), "Invalid building.");
                    ValidateItems(building.Items, itemIds);
                    Require(building.Kind == "storage" || building.Items.Count == 0, "Items have no storage container.");
                    if (building.Id == BaseMarkerId && building.Kind == "bedroll")
                        marker = building;
                }
                foreach (var corpse in map.Corpses)
                {
                    Require(corpse != null && !string.IsNullOrWhiteSpace(corpse.Id) && entityIds.Add(corpse.Id) &&
                            corpse.Position?.IsValid == true && corpse.Position.Map == entry.Key && corpse.ExpiresAt > 0 &&
                            corpse.Wood >= 0 && (corpse.NativeAppearanceJson == null ||
                            (!string.IsNullOrWhiteSpace(corpse.NativeAppearanceJson) && corpse.NativeAppearanceJson.Length <= 65536)),
                            "Invalid corpse.");
                    ValidateItems(corpse.Items, itemIds);
                    if (corpse.DestroyedItemIds != null)
                    {
                        Require(corpse.Items.Count == 0 && corpse.Wood == 0 &&
                            corpse.DestroyedItemIds.All(id => !string.IsNullOrWhiteSpace(id)),
                            "Destroyed death inventory must remain empty.");
                        foreach (var id in corpse.DestroyedItemIds)
                            Require(itemIds.Add(id), "A destroyed death item has returned to an inventory.");
                    }
                }
                Require(map.TreesReadyAt.All(tree => !string.IsNullOrWhiteSpace(tree.Key) && tree.Value > 0), "Invalid tree timer.");
                Require(map.TreeStrikes == null || map.TreeStrikes.All(tree => !string.IsNullOrWhiteSpace(tree.Key) &&
                    tree.Value > 0 && tree.Value < BaseMarkerStore.MeleeStrikesPerHarvest), "Invalid tree strike progress.");
            }

            Require(BaseMarkerId == null || marker != null, "The home marker is missing.");
            if (PendingArrival?.Kind == "respawn-choice")
            {
                Require(PendingArrival.Map == "Woods" && PendingArrival.PointId == null &&
                    PendingArrival.PreferredPosition == null && !PendingArrival.RandomSpawn &&
                    ValidRespawnChoices(PendingArrival.BedrollChoices) && PlayerItems.Count == 0 &&
                    (QuestItems == null || QuestItems.Count == 0) && Wood == 0 && HealthJson == null, "Invalid pending respawn choice.");
            }
            else if (PendingArrival?.Kind == "respawn" && PendingArrival.BedrollChoices != null)
            {
                Require(ValidRespawnChoices(PendingArrival.BedrollChoices), "Invalid committed respawn choices.");
                var selected = PendingArrival.BedrollChoices.SingleOrDefault(bed => bed.Id == PendingArrival.PointId);
                Require(PlayerItems.Count == 0 && (QuestItems == null || QuestItems.Count == 0) && Wood == 0 && HealthJson == null &&
                    (PendingArrival.RandomSpawn
                        ? PendingArrival.PointId == RandomWoodsRespawn && PendingArrival.Map == "Woods" && PendingArrival.PreferredPosition == null
                        : selected != null && PendingArrival.Map == selected.Position.Map &&
                          PendingArrival.PreferredPosition?.IsValid == true &&
                          PendingArrival.PreferredPosition.Map == selected.Position.Map &&
                          PendingArrival.PreferredPosition.X == selected.Position.X && PendingArrival.PreferredPosition.Y == selected.Position.Y &&
                          PendingArrival.PreferredPosition.Z == selected.Position.Z && PendingArrival.PreferredPosition.Yaw == selected.Position.Yaw),
                    "Invalid selected respawn.");
            }
            else if (PendingArrival?.Kind == "respawn")
            {
                var respawnMarker = marker != null && Rules.AllowsBuilding(marker.Position.Map) ? marker : null;
                Require(!PendingArrival.RandomSpawn && PendingArrival.PreferredPosition?.IsValid == true &&
                        PendingArrival.Map == (respawnMarker?.Position.Map ?? InitialSpawn.Map) &&
                        PendingArrival.PreferredPosition.Map == PendingArrival.Map &&
                        PendingArrival.PointId == respawnMarker?.Id && PlayerItems.Count == 0 && (QuestItems == null || QuestItems.Count == 0) &&
                        HealthJson == null, "Invalid respawn state.");
            }
            else
            {
                Require(!string.IsNullOrWhiteSpace(HealthJson), "Living player health is missing.");
                Require(PendingArrival == null || (PendingArrival.Kind == "transit" && !PendingArrival.RandomSpawn && PendingArrival.BedrollChoices == null &&
                        !string.IsNullOrWhiteSpace(PendingArrival.Map) && PendingArrival.Map != Position.Map &&
                        !string.IsNullOrWhiteSpace(PendingArrival.PointId)), "Invalid transit state.");
            }
        }

        internal static void ValidateItems(List<ItemRecord> items, HashSet<string> allIds)
        {
            Require(items != null, "Missing item inventory.");
            var byId = new Dictionary<string, ItemRecord>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                Require(item != null && !string.IsNullOrWhiteSpace(item.Id) && allIds.Add(item.Id) &&
                        !string.IsNullOrWhiteSpace(item.TemplateId) && !string.IsNullOrWhiteSpace(item.NativeStateJson) &&
                        !string.IsNullOrWhiteSpace(item.AddressJson), "Invalid or duplicated item.");
                byId.Add(item.Id, item);
            }

            var resolved = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                var trail = new HashSet<string>(StringComparer.Ordinal);
                var node = item;
                while (!resolved.Contains(node.Id))
                {
                    Require(trail.Add(node.Id), "An item is its own ancestor.");
                    if (node.ParentId == null)
                        break;
                    Require(byId.TryGetValue(node.ParentId, out node), "An item has no parent in its inventory.");
                }
                resolved.UnionWith(trail);
            }
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
                throw new InvalidDataException(message);
        }
    }

    [DataContract]
    public sealed class WorldPosition
    {
        [DataMember(IsRequired = true)] public string Map { get; set; }
        [DataMember(IsRequired = true)] public float X { get; set; }
        [DataMember(IsRequired = true)] public float Y { get; set; }
        [DataMember(IsRequired = true)] public float Z { get; set; }
        [DataMember(IsRequired = true)] public float Yaw { get; set; }
        internal bool IsValid => !string.IsNullOrWhiteSpace(Map) &&
                                Finite(X) && Finite(Y) && Finite(Z) && Finite(Yaw);
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }

    [DataContract]
    public sealed class ItemRecord
    {
        [DataMember(IsRequired = true)] public string Id { get; set; }
        [DataMember(IsRequired = true)] public string TemplateId { get; set; }
        [DataMember] public string ParentId { get; set; }
        [DataMember(IsRequired = true)] public string AddressJson { get; set; }
        [DataMember(IsRequired = true)] public string NativeStateJson { get; set; }
    }

    [DataContract]
    public sealed class MapState
    {
        [DataMember(EmitDefaultValue = false)] public Dictionary<string, ReplenishmentClock> Replenishment { get; set; }
        [DataMember(IsRequired = true)] public List<Building> Buildings { get; set; } = new List<Building>();
        [DataMember(IsRequired = true)] public List<Corpse> Corpses { get; set; } = new List<Corpse>();
        [DataMember(IsRequired = true)] public Dictionary<string, long> TreesReadyAt { get; set; } = new Dictionary<string, long>();
        [DataMember(EmitDefaultValue = false)] public Dictionary<string, int> TreeStrikes { get; set; }
    }

    [DataContract]
    public sealed class Building
    {
        [DataMember(IsRequired = true)] public string Id { get; set; }
        [DataMember(EmitDefaultValue = false)] public string Name { get; set; }
        [DataMember(IsRequired = true)] public string Kind { get; set; }
        [DataMember(IsRequired = true)] public WorldPosition Position { get; set; }
        [DataMember(IsRequired = true)] public List<ItemRecord> Items { get; set; } = new List<ItemRecord>();
    }

    [DataContract]
    public sealed class Corpse
    {
        [DataMember(IsRequired = true)] public string Id { get; set; }
        [DataMember(IsRequired = true)] public WorldPosition Position { get; set; }
        [DataMember(IsRequired = true)] public long ExpiresAt { get; set; }
        [DataMember] public int Wood { get; set; }
        [DataMember(IsRequired = true)] public List<ItemRecord> Items { get; set; }
        [DataMember(EmitDefaultValue = false)] public string NativeAppearanceJson { get; set; }
        [DataMember(EmitDefaultValue = false)] public List<string> DestroyedItemIds { get; set; }
    }

    [DataContract]
    public sealed class Arrival
    {
        [DataMember(IsRequired = true)] public string Kind { get; set; }
        [DataMember(IsRequired = true)] public string Map { get; set; }
        [DataMember] public string PointId { get; set; }
        [DataMember] public WorldPosition PreferredPosition { get; set; }
        [DataMember(EmitDefaultValue = false)] public List<Building> BedrollChoices { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool RandomSpawn { get; set; }
    }
}
