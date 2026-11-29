using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TarkovSurvival
{
    public sealed class SaveStore
    {
        private readonly string path;
        private string BackupPath => path + ".bak";
        private string LatestPath => path + ".latest";

        public SaveStore(string path)
        {
            this.path = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(this.path));
        }

        public Campaign Load()
        {
            using (LockFile())
                return ReadLatest();
        }

        public Campaign InspectBackup()
        {
            using (LockFile())
                return Read(File.Exists(LatestPath) ? LatestPath : BackupPath);
        }

        public Campaign Commit(long expectedRevision, Action<Campaign> apply)
        {
            if (apply == null)
                throw new ArgumentNullException(nameof(apply));

            using (LockFile())
            {
                var current = ReadLatest() ?? new Campaign();

                if (current.Revision != expectedRevision)
                    throw new InvalidOperationException("The save changed. Reload before retrying.");

                apply(current);
                current.Revision = checked(expectedRevision + 1);
                current.Validate();
                Publish(current);
                return current;
            }
        }

        // No native effect is permitted until this method returns successfully.
        // A saved reservation is consumed even if the later native spawn is interrupted.
        public ReplenishmentGrant ReserveReplenishment(long revision, string channel, long now,
                                                       int requested, int observedPopulation)
        {
            ReplenishmentGrant grant = null;
            Commit(revision, campaign => grant = campaign.ReserveReplenishment(channel, now, requested, observedPopulation));
            return grant;
        }

        public Campaign CommitObservedTraderPurchase(long revision, TraderOffer offer, int quantity, long expectedPurchaseSequence,
            IReadOnlyList<ItemRecord> playerBefore, IReadOnlyList<ItemRecord> playerAfter,
            IReadOnlyList<ItemRecord> approvedProducts, IReadOnlyList<string> paymentIds,
            Func<ItemRecord, (int Count, string Components)> readStack, WorldPosition position, string healthJson,
            long? gameClockTicks, long now, string questProgressJson = null)
        {
            return Commit(revision, campaign =>
            {
                campaign.RequireActiveMap(position?.Map);
                TraderPurchase.Verify(offer, quantity, playerBefore, playerAfter, approvedProducts, paymentIds, readStack);
                if (expectedPurchaseSequence < 0 || campaign.Traders == null ||
                    !campaign.Traders.TryGetValue(offer.TraderId, out var stock) || stock.PurchaseSequence != expectedPurchaseSequence)
                    throw new InvalidOperationException("The trader purchase sequence changed. Observe a new transaction before retrying.");
                campaign.VerifyNewPurchaseIdentities(approvedProducts);
                // Include loot/use and current progression since the last periodic
                // checkpoint, then validate identities against every saved owner.
                campaign.Checkpoint(position, healthJson, playerBefore, gameClockTicks, now, questProgressJson);
                campaign.Validate();
                campaign.ConsumeTraderStock(offer.TraderId, offer.OfferId, quantity, now);
                campaign.Checkpoint(position, healthJson, playerAfter, gameClockTicks, now, questProgressJson);
            });
        }

        // A native whole-item move is acknowledged only if both controller snapshots
        // agree with the same campaign transaction. Stack splits and merges use a different path.
        public Campaign CommitObservedMove(long revision, string source, string destination, string itemId,
                                           string parentId, string addressJson, IReadOnlyList<ItemRecord> actualSource,
                                           IReadOnlyList<ItemRecord> actualDestination)
        {
            return Commit(revision, campaign =>
            {
                campaign.MoveApproved(source, destination, itemId, parentId, addressJson);
                campaign.VerifyInventory(source, actualSource);
                campaign.VerifyInventory(destination, actualDestination);
            });
        }

        public Campaign CommitDeath(long revision, WorldPosition deathPosition, IEnumerable<ItemRecord> carriedItems,
                                    long now, Rules rules, WorldPosition observedBaseClaim = null,
                                    WorldPosition initialSpawn = null, long? gameClockTicks = null,
                                    bool destroyCarriedItems = false, string questProgressJson = null,
                                    IReadOnlyList<ItemRecord> questItems = null, IReadOnlyList<Building> respawnChoices = null, string securePouchId = null)
        {
            if (respawnChoices != null && !destroyCarriedItems)
                throw new InvalidOperationException("Respawn choices require permanent carried-item loss.");
            // Persist the last live inventory and clear its ownership in the same revision.
            return Commit(revision, campaign =>
            {
                if (campaign.InitialSpawn == null && initialSpawn != null)
                    campaign.Start(initialSpawn, null);
                // Supersede only a matching transit destination inside the death
                // transaction, without publishing an unverified living arrival.
                if (campaign.IsPendingTransitDestination(deathPosition.Map))
                    campaign.CompleteArrival(deathPosition);
                campaign.Checkpoint(deathPosition, campaign.HealthJson, carriedItems, gameClockTicks, now, questProgressJson);
                if (questItems != null) campaign.CheckpointQuestInventory(questItems);
                campaign.CommitDeath(now, rules, observedBaseClaim, destroyCarriedItems, securePouchId);
                if (respawnChoices != null) campaign.AwaitRespawnChoice(respawnChoices);
            });
        }

        public Campaign ChooseRespawn(long revision, string bedrollId) => Commit(revision, campaign => campaign.ChooseRespawn(bedrollId));

        // Native death chooser: the death is already committed as a plain "respawn" to the active bedroll (a safe
        // default if the game stops before a choice). Freeze the owned bedrolls and record the player's choice in
        // ONE revision, so no intermediate "respawn-choice" state is ever persisted. Only once per death.
        public Campaign SelectRespawnAfterDeath(long revision, IReadOnlyList<Building> bedrolls, string choiceId) =>
            Commit(revision, campaign => { campaign.AwaitRespawnChoice(bedrolls); campaign.ChooseRespawn(choiceId); campaign.Validate(); });

        public Campaign CommitRespawn(long revision, WorldPosition safePosition, string healthJson,
                                       IReadOnlyList<ItemRecord> equipment, long? gameClockTicks, long now, string questProgressJson = null,
                                       IReadOnlyList<ItemRecord> questItems = null)
        {
            return Commit(revision, campaign =>
            {
                if (campaign.PendingArrival?.Kind != "respawn")
                    throw new InvalidOperationException("There is no committed death awaiting respawn.");
                campaign.ReleasePreservedPouch(equipment);
                campaign.CompleteArrival(safePosition, healthJson);
                campaign.Checkpoint(safePosition, healthJson, equipment, gameClockTicks, now, questProgressJson);
                if (questItems != null) campaign.CheckpointQuestInventory(questItems);
                campaign.Validate();
                campaign.CleanupExpiredCorpses(now);
            });
        }

        public Campaign CommitTransitDeparture(long revision, WorldPosition position, string healthJson,
                                                IReadOnlyList<ItemRecord> equipment, long? gameClockTicks, long now,
                                                string destinationMap, string transitPoint, WorldPosition initialSpawn = null,
                                                string questProgressJson = null, IReadOnlyList<ItemRecord> questItems = null)
        {
            return Commit(revision, campaign =>
            {
                if (campaign.InitialSpawn == null && initialSpawn != null)
                    campaign.Start(initialSpawn, healthJson);
                campaign.Checkpoint(position, healthJson, equipment, gameClockTicks, now, questProgressJson);
                if (questItems != null) campaign.CheckpointQuestInventory(questItems);
                campaign.BeginTransit(destinationMap, transitPoint);
            });
        }

        public Campaign CommitPaidTransitDeparture(long revision, WorldPosition position, string healthJson,
            IReadOnlyList<ItemRecord> before, IReadOnlyList<ItemRecord> after, string requiredTemplate, string consumedId,
            Func<ItemRecord, (int Count, string Components)> readStack, long? gameClockTicks, long now,
            string destination, string pointId, string questProgressJson = null,
            IReadOnlyList<ItemRecord> questItems = null)
        {
            if (revision <= 0) throw new InvalidOperationException("Capture a living checkpoint before consuming a transit entry item.");
            return Commit(revision, campaign =>
            {
                campaign.RequireActiveMap(position?.Map);
                TransitEntryCost.Verify(requiredTemplate, consumedId, before, after, readStack);
                campaign.Checkpoint(position, healthJson, before, gameClockTicks, now, questProgressJson);
                if (questItems != null) campaign.CheckpointQuestInventory(questItems);
                campaign.Validate();
                campaign.Checkpoint(position, healthJson, after, gameClockTicks, now, questProgressJson);
                campaign.BeginTransit(destination, pointId);
            });
        }

        public Campaign CommitTransitArrival(long revision, WorldPosition safePosition, string healthJson,
                                              IReadOnlyList<ItemRecord> equipment, long? gameClockTicks, long now, string questProgressJson = null,
                                              IReadOnlyList<ItemRecord> questItems = null)
        {
            return Commit(revision, campaign =>
            {
                if (campaign.PendingArrival?.Kind != "transit")
                    throw new InvalidOperationException("There is no committed transit awaiting arrival.");
                campaign.VerifyInventory("player", equipment);
                if (questItems != null) campaign.VerifyQuestInventory(questItems);
                campaign.CompleteArrival(safePosition);
                campaign.Checkpoint(safePosition, healthJson, equipment, gameClockTicks, now, questProgressJson);
            });
        }

        public Campaign CommitObservedStorageMove(long revision, string storageId, bool deposit, string itemId,
                                                   IReadOnlyList<ItemRecord> playerBefore, IReadOnlyList<ItemRecord> storageBefore,
                                                   IReadOnlyList<ItemRecord> playerAfter, IReadOnlyList<ItemRecord> storageAfter,
                                                   WorldPosition position = null, string healthJson = null,
                                                   long? gameClockTicks = null, long? checkpointUnixTime = null,
                                                   string questProgressJson = null)
        {
            return Commit(revision, campaign =>
            {
                campaign.VerifyStorageInventory(storageId, storageBefore);
                // The player may have looted or used items since the last checkpoint.
                // The persistent box must still match its last committed revision.
                campaign.Checkpoint(position ?? campaign.Position, healthJson ?? campaign.HealthJson,
                    playerBefore, gameClockTicks, checkpointUnixTime, questProgressJson);
                campaign.Validate();
                if (deposit)
                    ApplyObservedMove(campaign, "player", storageId, itemId, playerAfter, storageAfter);
                else
                    ApplyObservedMove(campaign, storageId, "player", itemId, storageAfter, playerAfter);
            });
        }

        public Campaign CommitObservedCorpseRecovery(long revision, string corpseId, string itemId,
                                                     IReadOnlyList<ItemRecord> playerBefore, IReadOnlyList<ItemRecord> corpseBefore,
                                                     IReadOnlyList<ItemRecord> playerAfter, IReadOnlyList<ItemRecord> corpseAfter,
                                                     WorldPosition position, string healthJson, long? gameClockTicks, long now,
                                                     string questProgressJson = null)
        {
            return Commit(revision, campaign =>
            {
                campaign.Checkpoint(position, healthJson, playerBefore, gameClockTicks, now, questProgressJson);
                campaign.VerifyCorpseRecovery(corpseId, itemId, corpseBefore, now);
                campaign.Validate();
                ApplyObservedMove(campaign, corpseId, "player", itemId, corpseAfter, playerAfter);
            });
        }

        public Campaign CommitObservedStorageStackMove(long revision, string storageId, bool deposit,
            string sourceStackId, string targetStackId, IReadOnlyList<ItemRecord> playerBefore,
            IReadOnlyList<ItemRecord> storageBefore, IReadOnlyList<ItemRecord> playerAfter, IReadOnlyList<ItemRecord> storageAfter,
            Func<ItemRecord, (int Count, string Components)> readStack, WorldPosition position, string healthJson,
            long? gameClockTicks, long now, string questProgressJson = null)
        {
            return Commit(revision, campaign =>
            {
                campaign.VerifyStorageInventory(storageId, storageBefore);
                campaign.Checkpoint(position, healthJson, playerBefore, gameClockTicks, now, questProgressJson);
                campaign.Validate();
                if (deposit)
                    InventoryTransfer.VerifyStackMove(playerBefore, storageBefore, sourceStackId, targetStackId,
                        playerAfter, storageAfter, readStack);
                else
                    InventoryTransfer.VerifyStackMove(storageBefore, playerBefore, sourceStackId, targetStackId,
                        storageAfter, playerAfter, readStack);
                campaign.Checkpoint(position, healthJson, playerAfter, gameClockTicks, now, questProgressJson);
                campaign.ReplaceStorageInventory(storageId, storageAfter);
            });
        }

        private static void ApplyObservedMove(Campaign campaign, string sourceId, string targetId, string itemId,
                                              IReadOnlyList<ItemRecord> sourceAfter, IReadOnlyList<ItemRecord> targetAfter)
        {
            var target = targetAfter.SingleOrDefault(item => item.Id == itemId);
            if (target == null)
                throw new InvalidDataException("The moved item did not arrive in the destination.");
            campaign.MoveApproved(sourceId, targetId, itemId, target.ParentId, target.AddressJson);
            campaign.VerifyInventory(sourceId, sourceAfter);
            campaign.VerifyInventory(targetId, targetAfter);
        }

        // The 12x25 storage migration (Nov 24 2026): replaces a box's saved items with the re-laid-out records when the only
        // differences are the positions of items directly in the box (same IDs, templates, parents, native state, count).
        public Campaign CommitStorageLayoutMigration(long revision, string storageId,
                                                     IReadOnlyList<ItemRecord> before, IReadOnlyList<ItemRecord> after)
        {
            return Commit(revision, campaign =>
            {
                campaign.VerifyStorageInventory(storageId, before);
                if (before.Count != after.Count) throw new InvalidDataException("A storage migration changed the item count.");
                var byId = after.ToDictionary(item => item.Id, StringComparer.Ordinal);
                foreach (var item in before)
                    if (!byId.TryGetValue(item.Id, out var moved) || moved.TemplateId != item.TemplateId || moved.ParentId != item.ParentId ||
                        moved.NativeStateJson != item.NativeStateJson || (moved.AddressJson != item.AddressJson && item.ParentId != storageId))
                        throw new InvalidDataException("A storage migration changed more than item positions.");
                campaign.ReplaceStorageInventory(storageId, after);
            });
        }

        public Campaign CommitObservedStorageRearrangement(long revision, string storageId, string itemId,
                                                           IReadOnlyList<ItemRecord> before, IReadOnlyList<ItemRecord> after)
        {
            return Commit(revision, campaign =>
            {
                campaign.VerifyStorageInventory(storageId, before);
                InventoryTransfer.VerifyRearrangement(before, itemId, after);
                var moved = after.Single(item => item.Id == itemId);
                campaign.MoveApproved(storageId, storageId, itemId, moved.ParentId, moved.AddressJson);
            });
        }

        public Campaign CommitObservedStorageStackRearrangement(long revision, string storageId, string sourceId, string targetId,
            IReadOnlyList<ItemRecord> before, IReadOnlyList<ItemRecord> after,
            Func<ItemRecord, (int Count, string Components)> readStack)
        {
            return Commit(revision, campaign =>
            {
                campaign.VerifyStorageInventory(storageId, before);
                InventoryTransfer.VerifyStackRearrangement(before, sourceId, targetId, after, readStack);
                campaign.ReplaceStorageInventory(storageId, after);
            });
        }

        // Legacy saves used a previous-revision backup. For new saves only the
        // committed revision can be restored, so ownership and deaths cannot roll back.
        public Campaign RestoreBackup(long confirmedRevision)
        {
            using (LockFile())
            {
                bool hasLatest = File.Exists(LatestPath);
                var backup = Read(hasLatest ? LatestPath : BackupPath);
                if (backup.Revision != confirmedRevision)
                    throw new InvalidOperationException("The backup changed. Inspect it again before restoring.");

                string preservedPrimary = path + ".before-recovery-" + Guid.NewGuid().ToString("N");
                if (!hasLatest)
                    backup.Revision = checked(confirmedRevision + 2);
                SnapshotFile<Campaign>.Write(path, backup, preservedPrimary);
                return backup;
            }
        }

        private Campaign ReadLatest()
        {
            if (File.Exists(LatestPath))
                return Read(LatestPath);
            if (File.Exists(path))
                return Read(path);
            if (File.Exists(BackupPath))
                throw new InvalidDataException("The primary save is missing. Inspect the legacy backup before restoring it.");
            return null;
        }

        private void Publish(Campaign current)
        {
            // The atomic latest file is the commit point. The primary copy can
            // lag after an interrupted write and must never roll back this state.
            SnapshotFile<Campaign>.Write(LatestPath, current, null);
            try
            {
                SnapshotFile<Campaign>.Write(path, current, BackupPath);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private FileStream LockFile()
        {
            return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }

        private static Campaign Read(string file)
        {
            var campaign = SnapshotFile<Campaign>.Read(file);
            campaign.Validate();
            return campaign;
        }
    }
}
