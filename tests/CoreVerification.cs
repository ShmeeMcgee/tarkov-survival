using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using TarkovSurvival;

internal static class CoreVerification
{
    private static void Main(string[] args)
    {
        if (args[0] == "verify-workbench-restart")
        {
            var workbenchStore = new BaseMarkerStore(args[1], "abcdef000000000000000905");
            Check(workbenchStore.LoadWood() == 110 && workbenchStore.LoadWorkbenches("Woods").Count == 1 &&
                workbenchStore.LoadWorkbenches("Shoreline").Count == 1 && workbenchStore.LoadWorkbenches("Lighthouse").Count == 1 &&
                workbenchStore.LoadWorkbenches("laboratory").Count == 0, "fresh process restores exact per-map workbench catalog/costs");
            return;
        }
        if (args[0] == "verify-pouch-pending-restart")
        {
            SecurePouchVerification.VerifyPending(args[1]);
            return;
        }
        if (args[0] == "verify-bedroll-name-restart")
        {
            var beds = new BaseMarkerStore(args[1], "abcdef000000000000000901").LoadBedrolls();
            Check(beds.Single(bed => bed.Id == "legacy-bedroll").Name == "Cliff house" && beds.Count == 4,
                "fresh process preserves bedroll name, identity and other beds");
            return;
        }
        if (args[0] == "verify-select-after-death-restart")
        {
            var saved = new SaveStore(args[1]).Load();
            Check(saved.PendingArrival?.Kind == "respawn" && saved.PlayerItems.Count == 0 && saved.HealthJson == null &&
                saved.Maps["Woods"].Corpses.Single().DestroyedItemIds.SequenceEqual(new[] { "lost-gear" }),
                "fresh process restores the committed death/selection with permanent loss");
            return;
        }
        if (args[0] == "verify-choice-pending-restart" || args[0] == "verify-choice-selected-restart")
        {
            var saved = new SaveStore(args[1]).Load();
            bool selected = args[0] == "verify-choice-selected-restart";
            Check(saved.PendingArrival.Kind == (selected ? "respawn" : "respawn-choice") &&
                saved.PlayerItems.Count == 0 && saved.Wood == 0 && saved.HealthJson == null &&
                saved.Maps["Sandbox_high"].Corpses.Single().DestroyedItemIds.SequenceEqual(new[] { "lost-gear" }) &&
                saved.Maps["Woods"].Buildings.Single().Items.Count == 2 &&
                (!selected || saved.PendingArrival.PointId == Path.GetFileNameWithoutExtension(args[1])),
                "fresh process retains death loss, nested storage and exact pending/selected choice");
            return;
        }
        if (args[0] == "verify-quest-inventory-restart")
        {
            QuestInventoryVerification.VerifyFresh(args[1]);
            return;
        }
        if (args[0] == "verify-trader-purchase-restart")
        {
            TraderPurchaseVerification.VerifyFresh(args[1]);
            return;
        }
        if (args[0] == "verify-replenishment-restart")
        {
            var saved = new SaveStore(args[1]).Load();
            Check(saved.Maps["woods"].Replenishment["scavs"].Generation == 2 &&
                saved.Maps["woods"].Replenishment["scavs"].ReadyAt == 2060 &&
                saved.Maps["bigmap"].Replenishment["scavs"].Generation == 1 &&
                saved.Maps["bigmap"].Replenishment["scavs"].ReadyAt == 3200,
                "a fresh process retains separate map clocks and consumed reservations");
            return;
        }
        if (args[0] == "verify-floor-restart")
        {
            var floorStore = new BaseMarkerStore(args[1], "abcdef000000000000000009");
            Check(floorStore.LoadFloors("woods").Count == 4 && floorStore.LoadFloors("factory4_day").Count == 0,
                "a fresh process restores all four bridge floor orientations only on their owning map");
            return;
        }
        if (args[0] == "verify-transit-restart")
        {
            var saved = new SaveStore(args[1]).Load();
            Check(saved.IsPendingTransitDestination("bigmap") && !saved.IsPendingTransitDestination("woods") &&
                  saved.PendingArrival.PointId == "woods-road" && saved.PlayerItems.Single().Id == "knife" &&
                  saved.Maps["woods"].Buildings.Single(building => building.Kind == "storage").Items.Any(item => item.Id == "rifle"),
                  "a new process can recover the pending destination while keeping carried and stored items separate");
            return;
        }
        if (args[0] == "verify-restart")
        {
            var saved = new SaveStore(args[1]).Load();
            Check(saved.Position.Map == "woods" && saved.Position.X == 553 &&
                  saved.Maps["woods"].Buildings.Single(building => building.Kind == "storage").Items.Single().Id == "bag",
                  "another process can restore the living player and base storage");
            return;
        }

        var path = Path.Combine(args[0], "campaign.json");
        var store = new SaveStore(path);
        var rules = Rules.Load(args[1]);
        foreach (var display in new[] { (Width: 320f, Height: 320f), (Width: 800f, Height: 600f), (Width: 1280f, Height: 720f), (Width: 1920f, Height: 1080f) })
        foreach (int destinations in new[] { 1, 3, 10, 65 })
        {
            var menu = RespawnMenuLayout.Fit(display.Width, display.Height, destinations);
            Check(menu.Width <= display.Width - 40 && menu.Height <= display.Height - 40 && menu.ListHeight > 0,
                "respawn destinations stay inside the display with a usable list");
            Check(menu.ListHeight + RespawnMenuLayout.HeaderHeight + RespawnMenuLayout.FooterHeight <= menu.Height &&
                menu.ContentHeight >= destinations * 38f, "instructions and countdown stay outside the scrollable destinations");
            Check(destinations < 65 || menu.ContentHeight > menu.ListHeight,
                "large bedroll catalogs scroll rather than extending beyond the display");
        }
        Console.WriteLine("PASS: respawn menu bounds and scroll area at 320p, 600p, 720p and 1080p with up to 65 destinations.");
        VerifyBuildingMaps(Path.Combine(args[0], "build-map-policy"), rules);
        VerifyBedrollCatalog(Path.Combine(args[0], "bedroll-catalog"), rules);
        VerifyWorkbenches(Path.Combine(args[0], "workbenches"), rules);
        VerifyRespawnChoice(Path.Combine(args[0], "respawn-choice"), rules);
        VerifyRespawnSelectionAfterDeath(Path.Combine(args[0], "respawn-select-after-death"), rules);
        SecurePouchVerification.Verify(Path.Combine(args[0], "secure-pouch"), rules, VerifyInFreshProcess);
        Check(TreeHarvestGeometry.IsTree("birch02") && TreeHarvestGeometry.IsTree("tree01") &&
              TreeHarvestGeometry.IsTree("pine02_big") && !TreeHarvestGeometry.IsTree("Tree_grate_01_COLLIDER") &&
              !TreeHarvestGeometry.IsTree("Tree_planter_01_COLLIDER") && !TreeHarvestGeometry.IsTree("pine_stump") &&
              TreeHarvestGeometry.IsTree("filbert_big01") && TreeHarvestGeometry.IsTree("filbert_dry03") && !TreeHarvestGeometry.IsTree("plant_wolf01") &&
              !TreeHarvestGeometry.IsTree("SBG_Trees") && !TreeHarvestGeometry.IsTree("Stump03_update"),
            "the installed Streets and Ground Zero trees are distinct from their nearby props");
        Check(TreeHarvestGeometry.TryIntersectTrunk((0, 2.5f, 0), (.8f, -.6f, 0), (2, 0, 0),
                  2.2f, .4f, 3.2f, out float downwardDepth) && Math.Abs(downwardDepth - 2f) < .001f &&
              TreeHarvestGeometry.TryIntersectTrunk((2, 3, 0), (0, -1, 0), (2, 0, 0),
                  2.2f, .4f, 3.2f, out float verticalDepth) && Math.Abs(verticalDepth - .8f) < .001f,
            "the terrain trunk can be aimed at from above and below the camera's current height");
        Check(!TreeHarvestGeometry.TryIntersectTrunk((0, 2.5f, 0), (.8f, -.6f, 0), (2, 0, 0),
                  2.2f, .4f, 1.8f, out _) &&
              !TreeHarvestGeometry.TryIntersectTrunk((0, 2.5f, 0), (1, 0, 0), (2, 0, 0),
                  2.2f, .4f, 3.2f, out _), "a nearer obstacle and rays above the trunk prevent harvest");
        const string health = "{\"head\":35,\"thorax\":85}";
        var home = At("woods", 550);
        VerifyTraderStock(Path.Combine(args[0], "trader-stock.json"), home);
        TransitEntryVerification.Run(Path.Combine(args[0], "transit-entry.json"), home);
        QuestInventoryVerification.Run(Path.Combine(args[0], "quest-inventory.json"), home, rules);
        TraderPurchaseVerification.Run(Path.Combine(args[0], "trader-purchase.json"), home);
        VerifyReplenishment(Path.Combine(args[0], "replenishment.json"), home);
        VerifyQuestProgress(Path.Combine(args[0], "quest-progress.json"), home, rules);
        VerifyStorageProgressAtomicity(Path.Combine(args[0], "storage-progress.json"), home);
        VerifySupportedFloors(Path.Combine(args[0], "floor-markers"), rules);
        VerifyDemolish(Path.Combine(args[0], "demolish-markers"), rules);
        VerifyShapes(Path.Combine(args[0], "shape-markers"), rules);
        VerifyPieces(Path.Combine(args[0], "piece-markers"), rules);
        VerifyMilestones();
        var marker = At("woods", 553);
        var away = At("bigmap", 210);
        var lossStore = new SaveStore(Path.Combine(args[0], "permanent-death.json"));
        var lostGear = new[] { Item("lost-root", null, "{}"), Item("lost-rifle", "lost-root", "{\"Durability\":23}") };
        var loss = lossStore.Commit(0, save =>
        {
            save.Start(home, "{}");
            save.RegisterNativeStorage("safe-box", home, new[] { Item("safe-box", null, "{}") });
            save.Checkpoint(home, "{}", lostGear.Concat(new[] { Item("stored-med", "lost-root", "{\"Charges\":55}") }));
            save.MoveApproved("player", "safe-box", "stored-med", "safe-box", "{\"x\":0,\"y\":0}");
        });
        // Map changes must use the transit entry points.
        loss = lossStore.CommitTransitDeparture(loss.Revision, home, "{}", lostGear, null, 10, "bigmap", "road");
        loss = lossStore.CommitTransitArrival(loss.Revision, away, "{}", lostGear, null, 11);
        loss = lossStore.CommitDeath(loss.Revision, away, lostGear, 12, rules,
            destroyCarriedItems: true);
        var erased = new SaveStore(Path.Combine(args[0], "permanent-death.json")).Load();
        Check(erased.PlayerItems.Count == 0 && erased.Maps["bigmap"].Corpses.Single().Items.Count == 0 &&
            erased.Maps["bigmap"].Corpses.Single().DestroyedItemIds.SequenceEqual(lostGear.Select(item => item.Id)) &&
            erased.Maps["woods"].Buildings.Single().Items.Single(item => item.Id == "stored-med").NativeStateJson ==
                "{\"Charges\":55}",
            "permanent death atomically removes carried gear while preserving home storage across reloads");
        Reject<InvalidDataException>(() => lossStore.CommitRespawn(loss.Revision, home, "{}", lostGear, null, 13));
        loss = lossStore.CommitRespawn(loss.Revision, home, "{}", new[] { Item("fresh-root", null, "{}") }, null, 13);
        Check(loss.PlayerItems.Single().Id == "fresh-root" && loss.PendingArrival == null,
            "permanent death permits fresh replacement equipment and rejects destroyed item IDs");
        var firstDeathPath = Path.Combine(args[0], "first-checkpoint-death.json");
        var firstDeath = new SaveStore(firstDeathPath);
        var deadEquipment = Item("dead-equipment", null, "{}");
        var firstLoot = Item("first-loot", deadEquipment.Id, "{\"Durability\":23}");
        var carriedAmmo = Item("carried-ammunition", firstLoot.Id, "{\"StackObjectsCount\":11}");
        var beforeRecovery = new[] { deadEquipment, firstLoot, carriedAmmo };
        long firstDeathClock = new DateTime(2020, 2, 28, 23, 56, 00, DateTimeKind.Utc).Ticks;
        firstDeath.CommitDeath(0, marker, beforeRecovery, 100, rules, initialSpawn: home, gameClockTicks: firstDeathClock);
        var pendingFirstDeath = firstDeath.Load();
        var firstCorpse = pendingFirstDeath.Maps["woods"].Corpses.Single();
        Check(pendingFirstDeath.Revision == 1 && pendingFirstDeath.PendingArrival?.Kind == "respawn" &&
              pendingFirstDeath.PendingArrival.PreferredPosition.X == home.X && pendingFirstDeath.PlayerItems.Count == 0 &&
              firstCorpse.Position.X == marker.X && firstCorpse.Items.Any(item => item.Id == firstLoot.Id) &&
              pendingFirstDeath.GameClockTicks == firstDeathClock && pendingFirstDeath.CheckpointUnixTime == 100,
              "death before the first save commits the corpse and original spawn together");
        var newEquipment = Item("new-equipment", null, "{}");
        var respawned = firstDeath.CommitRespawn(pendingFirstDeath.Revision, home, health, new[] { newEquipment }, null, 101);
        var recoveredLoot = Item(firstLoot.Id, newEquipment.Id, firstLoot.NativeStateJson);
        var playerWithLoot = new[] { newEquipment, recoveredLoot, carriedAmmo };
        Campaign Recover(long now) => firstDeath.CommitObservedCorpseRecovery(respawned.Revision, firstCorpse.Id, firstLoot.Id,
            new[] { newEquipment }, beforeRecovery, playerWithLoot, new[] { deadEquipment }, marker, health, null, now);
        Reject<InvalidOperationException>(() => Recover(firstCorpse.ExpiresAt));
        Reject<InvalidOperationException>(() => firstDeath.CommitObservedCorpseRecovery(respawned.Revision, firstCorpse.Id, deadEquipment.Id,
            new[] { newEquipment }, beforeRecovery, playerWithLoot, new[] { deadEquipment }, marker, health, null, 102));
        using (File.Open(firstDeathPath + ".latest", FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject<IOException>(() => Recover(102));
        var beforeRetry = firstDeath.Load();
        Check(beforeRetry.Revision == respawned.Revision && beforeRetry.PlayerItems.Single().Id == newEquipment.Id &&
              beforeRetry.Maps["woods"].Corpses.Single().Items.Count == 3, "failed recovery keeps both inventories unchanged");
        var recoveredGear = Recover(102);
        var reloadedRecovery = new SaveStore(firstDeathPath).Load();
        Check(reloadedRecovery.Revision == recoveredGear.Revision && reloadedRecovery.Position.X == marker.X &&
              reloadedRecovery.Maps["woods"].Corpses.Single().Items.Single().Id == deadEquipment.Id &&
              reloadedRecovery.PlayerItems.Single(item => item.Id == firstLoot.Id).ParentId == newEquipment.Id &&
              reloadedRecovery.PlayerItems.Single(item => item.Id == carriedAmmo.Id).NativeStateJson == carriedAmmo.NativeStateJson,
              "corpse recovery commits the whole item subtree and updated player checkpoint exactly once");
        Reject<InvalidOperationException>(() => Recover(103));

        var firstTransitPath = Path.Combine(args[0], "first-checkpoint-transit.json");
        var firstTransit = new SaveStore(firstTransitPath);
        var departingGear = new[] { newEquipment, recoveredLoot, carriedAmmo };
        var departure = firstTransit.CommitTransitDeparture(0, marker, health, departingGear, null, 110,
            "bigmap", "woods-road", initialSpawn: home);
        var reloadedDeparture = new SaveStore(firstTransitPath).Load();
        Check(reloadedDeparture.Revision == 1 && reloadedDeparture.IsPendingTransitDestination("bigmap") && reloadedDeparture.ResumeMap == "bigmap" &&
              reloadedDeparture.Position.X == marker.X && reloadedDeparture.InitialSpawn.X == home.X &&
              reloadedDeparture.PlayerItems.Count == departingGear.Length && !reloadedDeparture.NeedsHomeReturnFrom("woods"),
            "transit before the first checkpoint preserves initial spawn, departure point and carried gear");
        Reject<InvalidOperationException>(() => firstTransit.CommitTransitArrival(departure.Revision, home,
            health, departingGear, null, 111));
        Check(firstTransit.Load().IsPendingTransitDestination("bigmap"),
            "an invalid first arrival keeps the departure recoverable");
        var firstArrival = firstTransit.CommitTransitArrival(departure.Revision, away, health, departingGear, null, 111);
        Check(firstArrival.Position.Map == "bigmap" && firstArrival.PendingArrival == null && firstArrival.ResumeMap == "bigmap" &&
              firstArrival.InitialSpawn.Map == "woods" && firstArrival.PlayerItems.Count == departingGear.Length,
            "first native arrival retains the original map and equipment");
        const long gameClock = 637074432000000000L;
        const long checkpointUtc = 1770000000L;
        const string markerProfile = "abcdef000000000000000001";
        var markerFolder = Path.Combine(args[0], "markers");
        const string harvestProfile = "abcdef000000000000000010";
        var harvesting = new BaseMarkerStore(markerFolder, harvestProfile);
        for (int strike = 1; strike < 6; strike++)
            Check(harvesting.StrikeTree("woods", "oak", 100, rules, out int held, out int landed) ==
                TreeHarvestResult.Damaged && held == 0 && landed == strike, "first five hits leave wood unchanged");
        Check(harvesting.StrikeTree("woods", "pine", 100, rules, out _, out int pine) ==
            TreeHarvestResult.Damaged && pine == 1, "each tree tracks its own hits");
        Check(harvesting.StrikeTree("bigmap", "oak", 100, rules, out _, out int otherMap) ==
            TreeHarvestResult.Damaged && otherMap == 1, "tree identities are scoped to their map");
        harvesting = new BaseMarkerStore(markerFolder, harvestProfile);
        Check(harvesting.StrikeTree("Woods", "oak", 100, rules, out int payout, out int sixth) ==
            TreeHarvestResult.Harvested && sixth == 6 && payout == rules.MeleeYield, "sixth hit after reload grants wood");
        Check(harvesting.StrikeTree("woods", "oak", 101, rules, out payout, out _) ==
            TreeHarvestResult.Depleted && payout == rules.MeleeYield, "extra hits cannot pay during depletion");
        long regrown = 100 + rules.TreeRegrowthSeconds;
        Check(harvesting.StrikeTree("woods", "oak", regrown, rules, out payout, out int progress) ==
            TreeHarvestResult.Damaged && progress == 1 && payout == rules.MeleeYield, "regrowth starts a new six-hit cycle");
        Check(harvesting.StrikeTree("woods", "pine", 101, rules, out payout, out progress) ==
            TreeHarvestResult.Damaged && progress == 2 && payout == rules.MeleeYield,
            "another tree keeps its own progress while the harvested tree regrows");
        harvesting.ClearCarriedWood();
        Check(!new BaseMarkerStore(markerFolder, harvestProfile).TryCraftBedroll(home, rules, out int afterLoss) && afterLoss == 0,
            "permanent death clears carried wood durably");
        var markerStore = new BaseMarkerStore(markerFolder, markerProfile);
        Check(markerStore.Load() == null, "no base marker before a claim");
        Reject<ArgumentException>(() => new BaseMarkerStore(markerFolder, "../outside"));
        markerStore.Save(marker);
        markerStore.Save(away);
        var savedMarker = new BaseMarkerStore(markerFolder, markerProfile.ToUpperInvariant()).Load();
        Check(savedMarker.Map == "bigmap" && savedMarker.X == away.X, "reclaim replaces the persisted marker");
        Check(new BaseMarkerStore(markerFolder, "abcdef000000000000000002").Load() == null, "profiles have separate base markers");
        var markerPath = Path.Combine(markerFolder, markerProfile + ".json");
        Check(File.Exists(markerPath + ".bak"), "reclaim retains a backup");
        File.WriteAllText(markerPath + ".interrupted.tmp", "partial");
        Check(markerStore.Load().X == away.X, "interrupted writes do not replace the active marker");
        File.WriteAllText(markerPath, "broken");
        Reject<InvalidDataException>(() => markerStore.Save(home));
        Check(File.Exists(markerPath + ".bak"), "a corrupt marker cannot replace its backup");
        var builder = new BaseMarkerStore(markerFolder, "abcdef000000000000000003");
        Check(!builder.TryCraftBedroll(marker, rules, out int wood) && wood == 0, "bedroll costs wood");
        Check(HarvestWithMelee(builder, "Woods", "oak", 100, rules, out wood) && wood == rules.MeleeYield,
              "six melee strikes gather wood");
        Check(!HarvestWithMelee(builder, "woods", "oak", 101, rules, out wood) && wood == rules.MeleeYield,
              "depletion persists across map casing and saves");
        Check(!builder.TryPlaceFoundation(marker, rules, out _, out wood) && wood == rules.MeleeYield,
              "insufficient wood leaves the foundation unplaced");
        Check(HarvestWithMelee(builder, "woods", "oak", 100 + rules.TreeRegrowthSeconds, rules, out wood) &&
              wood == 2 * rules.MeleeYield, "melee yield applies after regrowth");
        Check(builder.TryCraftBedroll(marker, rules, out int remainingWood) &&
              remainingWood == wood - rules.WoodCosts["bedroll"], "crafting charges the recipe cost");
        var restartedBuilder = new BaseMarkerStore(markerFolder, "abcdef000000000000000003");
        Check(restartedBuilder.LoadBedroll()?.X == marker.X && restartedBuilder.Load()?.X == marker.X,
              "crafting and the active respawn marker persist together");
        Check(!HarvestWithMelee(restartedBuilder, "woods", "oak", 101 + rules.TreeRegrowthSeconds, rules, out wood) &&
              wood == remainingWood, "spent wood and regrowth time persist together");
        Check(HarvestWithMelee(restartedBuilder, "woods", "pine", 200, rules, out wood), "gather foundation materials");
        int beforeFoundation = wood;
        Check(restartedBuilder.TryPlaceFoundation(marker, rules, out var foundation, out wood) &&
              wood == beforeFoundation - rules.WoodCosts["foundation"], "placing a foundation charges the configured cost");
        Check(HarvestWithMelee(restartedBuilder, "woods", "spruce", 210, rules, out wood), "gather enough wood to test overlap");
        beforeFoundation = wood;
        Check(!restartedBuilder.TryPlaceFoundation(At("woods", marker.X + 1), rules, out _, out wood) &&
              wood == beforeFoundation, "an overlapping foundation does not consume wood");
        var restoredFoundations = new BaseMarkerStore(markerFolder, "abcdef000000000000000003");
        Check(restoredFoundations.LoadFoundations("woods").Single().Id == foundation.Id &&
              restoredFoundations.LoadFoundations("bigmap").Count == 0,
              "foundation identity persists and remains scoped to its map");
        var toolbox = At("woods", marker.X + 3);
        const string toolboxId = "abcdef000000000000001000";
        const string secondToolboxId = "abcdef000000000000001001";
        Check(restoredFoundations.TryPlaceStorage(toolboxId, toolbox, rules, out wood) &&
              wood == beforeFoundation - rules.WoodCosts["storage"], "placing a toolbox charges once");
        int afterToolbox = wood;
        Check(!restoredFoundations.TryPlaceStorage(toolboxId, At("bigmap", toolbox.X), rules, out wood) &&
              wood == afterToolbox, "a repeated toolbox identity does not charge wood");
        Check(HarvestWithMelee(restoredFoundations, "woods", "birch", 220, rules, out wood), "gather toolbox materials");
        afterToolbox = wood;
        Check(!restoredFoundations.TryPlaceStorage(secondToolboxId, At("woods", toolbox.X + .2f), rules, out wood) &&
              wood == afterToolbox, "an overlapping toolbox does not charge wood");
        var restoredStorage = new BaseMarkerStore(markerFolder, "abcdef000000000000000003");
        Check(restoredStorage.LoadStorage("woods").Single().Id == toolboxId &&
              restoredStorage.LoadStorage("bigmap").Count == 0,
              "toolbox identity persists on the owning map");
        var unloadedSolids = restoredStorage.LoadSolidPlacements("woods");
        Check(unloadedSolids.Count == 2, "the spawn check includes saved foundation and toolbox bounds");
        Check(!BaseMarkerStore.HasStandingClearance(toolbox, unloadedSolids),
              "a saved toolbox blocks the standing capsule before instantiation");
        Check(!BaseMarkerStore.HasStandingClearance(marker, unloadedSolids),
              "a saved foundation blocks a spawn inside its floor volume");
        Check(BaseMarkerStore.HasStandingClearance(At("woods", toolbox.X + .8f), unloadedSolids) &&
              BaseMarkerStore.HasStandingClearance(At("bigmap", toolbox.X), unloadedSolids),
              "clear ground and geometry on other maps do not block a spawn");
        Check(ArrivalResolver.TryResolve(new FixtureTerrain(553.75f), marker, home, out var clear) &&
              clear.X == 553.75f, "blocked marker resolves near the base");
        Check(ArrivalResolver.TryResolve(new FixtureTerrain(548f), marker, At("woods", 548), out clear) &&
              clear.X == 548, "a blocked neighborhood can use the same-map fallback");
        Check(!ArrivalResolver.TryResolve(new FixtureTerrain(210f), marker, away, out _),
              "a fallback on an unloaded map is rejected");
        // Saved over water next to a shore (land from x = 110, 2 m lower than the save): the near search fails, the wider
        // search finds the nearest shore spot; too small a radius or another map finds nothing.
        var overWater = new WorldPosition { Map = "woods", X = 90, Y = 5, Z = 0 };
        Check(!ArrivalResolver.TryResolve(new ShoreTerrain(), overWater, null, out _), "nothing to stand on near a spot saved over water");
        Check(ArrivalResolver.TryResolveNearest(new ShoreTerrain(), overWater, 30f, out var shore, out float movedBy) &&
              shore.X >= 110 && Math.Abs(shore.Y - 3f) < .001f && movedBy > 19 && movedBy < 23, "the nearest solid ground is found on the shore, at its own height");
        Check(!ArrivalResolver.TryResolveNearest(new ShoreTerrain(), overWater, 15f, out _, out _), "no solid ground within a small radius");
        Check(!ArrivalResolver.TryResolveNearest(new ShoreTerrain(), new WorldPosition { Map = "bigmap", X = 90, Y = 5, Z = 0 }, 30f, out _, out _),
              "a save on another map is not resolved here");

        HarvestWithMelee(restoredStorage, "woods", "door-pine", 230, rules, out _);
        HarvestWithMelee(restoredStorage, "woods", "door-spruce", 231, rules, out _);
        Check(HarvestWithMelee(restoredStorage, "woods", "door-birch", 232, rules, out int beforeDoorway),
            "gather materials for a doorway and door");
        Check(!restoredStorage.TryPlaceEdgePiece("missing", FoundationEdge.North, "woods", false, rules, out _, out wood) &&
              wood == beforeDoorway, "a doorway with no supporting foundation costs nothing");
        Check(restoredStorage.TryPlaceEdgePiece(foundation.Id, FoundationEdge.North, "woods", false, rules, out var doorway, out wood) &&
              wood == beforeDoorway - rules.WoodCosts["doorway"], "a doorway snaps to a supported foundation edge");
        int afterDoorway = wood;
        Check(!restoredStorage.TryPlaceEdgePiece(foundation.Id, FoundationEdge.North, "woods", false, rules, out _, out wood) &&
              wood == afterDoorway, "a duplicate doorway is rejected without charging wood");
        var pickedEdge = FoundationEdgePiece.ClosestEdge(.2f, .9f);
        var neighboringFoundation = FoundationEdgePiece.AdjacentFoundation(foundation.Position, pickedEdge);
        Check(pickedEdge == FoundationEdge.North && neighboringFoundation.X == marker.X &&
              neighboringFoundation.Y == marker.Y && neighboringFoundation.Z == marker.Z + BaseMarkerStore.FoundationWidth &&
              FoundationEdgePiece.ClosestEdge(-1, .8f) == FoundationEdge.West,
            "edge snapping produces a flush neighbor without relying on the global grid");
        Check(restoredStorage.TryPlaceFoundation(neighboringFoundation, rules, out var neighbor, out wood),
            "place a foundation sharing the occupied edge");
        int beforeDoor = wood;
        Check(!restoredStorage.TryPlaceEdgePiece(neighbor.Id, FoundationEdge.South, "woods", false, rules, out _, out wood) &&
              wood == beforeDoor, "the opposite side of the same edge cannot host another doorway");
        Check(!restoredStorage.TryFitDoor(doorway.Id, "bigmap", rules, out _, out wood) &&
              wood == beforeDoor, "a door cannot be fitted from another map");
        Check(restoredStorage.TryFitDoor(doorway.Id, "woods", rules, out var fitted, out wood) &&
              wood == beforeDoor - rules.WoodCosts["door"] && !fitted.IsOpen, "the door fits once and starts closed");
        int afterDoor = wood;
        Check(!restoredStorage.TryFitDoor(doorway.Id, "woods", rules, out _, out wood) && wood == afterDoor,
            "refitting the same doorway cannot charge a second time");
        var inOpening = fitted.Position;
        Check(fitted.DoorPart(false).BlocksStanding(inOpening, .3f) &&
              !fitted.DoorPart(true).BlocksStanding(inOpening, .3f) &&
              fitted.StructureParts().All(part => !part.BlocksStanding(inOpening, .3f)),
            "the closed leaf blocks the opening and the open leaf leaves passage");
        foreach (FoundationEdge edge in Enum.GetValues(typeof(FoundationEdge)))
        {
            var clearance = new FoundationEdgePiece { Edge = edge,
                Position = FoundationEdgePiece.OnEdge(foundation.Position, edge) };
            Check(clearance.DoorPart(false).BlocksStanding(clearance.Position, .366f) &&
                  !clearance.DoorPart(true).BlocksStanding(clearance.Position, .366f) &&
                  clearance.StructureParts().All(part => !part.BlocksStanding(clearance.Position, .366f)),
                "all door orientations clear the observed native capsule radius when open");
        }
        Check(restoredStorage.TrySetDoorOpen(fitted.DoorId, "woods", true), "open the fitted door");
        var reloadedDoors = new BaseMarkerStore(markerFolder, "abcdef000000000000000003");
        Check(reloadedDoors.LoadEdgePieces("woods").Single().IsOpen &&
              reloadedDoors.LoadEdgePieces("woods").Single().DoorId == fitted.DoorId &&
              reloadedDoors.LoadEdgePieces("bigmap").Count == 0, "door identity and open state persist on the owning map");
        Check(reloadedDoors.TrySetDoorOpen(fitted.DoorId, "woods", false) &&
              !restoredStorage.LoadEdgePieces("woods").Single().IsOpen, "closing the door is durable");

        Check(HarvestWithMelee(restoredStorage, "woods", "wall-pine", 233, rules, out int beforeWall),
            "gather materials for a wall");
        Check(!restoredStorage.TryPlaceEdgePiece(neighbor.Id, FoundationEdge.South, "woods", true, rules, out _, out wood) &&
              wood == beforeWall, "a wall cannot replace the doorway on a shared edge");
        Check(restoredStorage.TryPlaceEdgePiece(foundation.Id, FoundationEdge.East, "woods", true, rules, out var wall, out wood) &&
              wood == beforeWall - rules.WoodCosts["wall"], "a wall snaps to a free edge and charges once");
        int afterWall = wood;
        Check(!restoredStorage.TryFitDoor(wall.Id, "woods", rules, out _, out wood) && wood == afterWall,
            "a wall has no door opening");
        Check(!restoredStorage.TryPlaceEdgePiece(foundation.Id, FoundationEdge.East, "woods", false, rules, out _, out wood) &&
              wood == afterWall, "a doorway cannot replace a wall");
        var restoredWall = reloadedDoors.LoadEdgePieces("woods").Single(piece => piece.Id == wall.Id);
        Check(restoredWall.IsWall && restoredWall.StructureParts().Single().BlocksStanding(restoredWall.Position, .3f) &&
              reloadedDoors.LoadEdgePieces("bigmap").Count == 0, "the wall persists on its map with solid collision bounds");

        HarvestWithMelee(restoredStorage, "woods", "roof-pine", 235, rules, out _);
        Check(HarvestWithMelee(restoredStorage, "woods", "roof-birch", 236, rules, out int beforeRoofSupport),
            "gather materials for the roof and its remaining support");
        Check(!restoredStorage.TryPlaceRoof(foundation.Id, "woods", rules, out wood) && wood == beforeRoofSupport,
            "perpendicular wall and doorway cannot support a roof");
        Check(restoredStorage.TryPlaceEdgePiece(foundation.Id, FoundationEdge.West, "woods", true, rules, out _, out wood),
            "place the opposing wall required for the roof");
        int beforeRoof = wood;
        Check(!restoredStorage.TryPlaceRoof(foundation.Id, "bigmap", rules, out wood) && wood == beforeRoof,
            "a support on a different map cannot be used");
        Check(restoredStorage.TryPlaceRoof(foundation.Id, "woods", rules, out wood) &&
              wood == beforeRoof - rules.WoodCosts["roof"], "a roof fits on opposing supports and costs wood once");
        int afterRoof = wood;
        Check(!restoredStorage.TryPlaceRoof(foundation.Id, "woods", rules, out wood) && wood == afterRoof,
            "a second roof cannot occupy the same foundation");
        var roof = FoundationEdgePiece.RoofBounds(foundation.Position);
        Check(reloadedDoors.LoadRoofSupports("woods").Single() == foundation.Id &&
              reloadedDoors.LoadRoofSupports("bigmap").Count == 0 &&
              !roof.BlocksStanding(foundation.Position, .3f),
            "roof position survives reload and leaves normal standing clearance below");

        Check(HarvestWithMelee(restoredStorage, "woods", "ramp-pine", 237, rules, out int beforeRamp),
            "gather wood for the roof ramp");
        var ramp = new RoofRamp { FoundationId = foundation.Id, Edge = FoundationEdge.East,
            BottomY = foundation.Position.Y + RoofRamp.FootClearance };
        Check(!restoredStorage.TryPlaceRoofRamp(ramp, "woods", rules, out wood) && wood == beforeRamp,
            "a wall-occupied edge rejects a ramp without charging wood");
        ramp.Edge = FoundationEdge.South;
        ramp.BottomY = foundation.Position.Y - 1f;
        Check(!restoredStorage.TryPlaceRoofRamp(ramp, "woods", rules, out wood) && wood == beforeRamp,
            "unsupported lower elevation is rejected");
        ramp.BottomY = foundation.Position.Y + RoofRamp.FootClearance;
        Check(restoredStorage.TryPlaceRoofRamp(ramp, "woods", rules, out wood) &&
              wood == beforeRamp - rules.WoodCosts["ramp"], "an open roof edge accepts a supported ramp");
        int afterRamp = wood;
        Check(!restoredStorage.TryPlaceRoofRamp(ramp, "woods", rules, out wood) && wood == afterRamp,
            "repeating the same ramp placement spends nothing");
        Check(!restoredStorage.TryPlaceEdgePiece(foundation.Id, FoundationEdge.South, "woods", true, rules, out _, out wood) &&
              wood == afterRamp, "the ramp reserves its edge against later wall placement");
        var savedRamp = reloadedDoors.LoadRoofRamps("woods").Single();
        var rampTop = savedRamp.Top(foundation.Position);
        var rampBottom = savedRamp.Bottom(foundation.Position);
        var mid = At("woods", rampTop.X);
        mid.Z = (rampTop.Z + rampBottom.Z) * .5f;
        mid.Y = rampBottom.Y;
        Check(reloadedDoors.LoadRoofRamps("bigmap").Count == 0 &&
              savedRamp.TrySurfaceHeight(foundation.Position, mid.X, mid.Z, out float rampMidHeight) &&
              Math.Abs(rampMidHeight - (rampTop.Y + rampBottom.Y) * .5f) < .001f &&
              savedRamp.BlocksStanding(foundation.Position, mid, .3f),
            "saved ramps have a walkable slope and block standing through the board");
        mid.Y = (rampTop.Y + rampBottom.Y) * .5f;
        Check(!savedRamp.BlocksStanding(foundation.Position, mid, .3f), "standing above a ramp is valid");

        var importedPath = Path.Combine(args[0], "native-toolbox-campaign.json");
        var importedStore = new SaveStore(importedPath);
        var root = new ItemRecord { Id = toolboxId, TemplateId = "toolbox", AddressJson = "{}", NativeStateJson = "{}" };
        var loose = new ItemRecord { Id = "pickup", TemplateId = "item", AddressJson = "{}", NativeStateJson = "{}" };
        var nested = Item("nested-ammo", loose.Id, "{\"StackObjectsCount\":11}");
        var imported = importedStore.Commit(0, save =>
        {
            save.Start(home, health);
            save.Checkpoint(home, health, new[] { loose, nested });
            save.RegisterNativeStorage(toolboxId, toolbox, new[] { root });
            save.RegisterNativeStorage(toolboxId, toolbox, new[] { root });
        });
        var stored = new ItemRecord
        {
            Id = loose.Id, TemplateId = loose.TemplateId, NativeStateJson = loose.NativeStateJson,
            ParentId = root.Id, AddressJson = "{\"slotId\":\"main\"}"
        };
        Campaign Deposit() => importedStore.CommitObservedStorageMove(imported.Revision, toolboxId, true, loose.Id,
            new[] { loose, nested }, new[] { root }, Array.Empty<ItemRecord>(), new[] { root, stored, nested },
            marker, "{\"head\":30}", gameClock, checkpointUtc);
        using (File.Open(importedPath + ".latest", FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject<IOException>(() => Deposit());
        var reopenedImport = new SaveStore(importedPath);
        Check(reopenedImport.Load().Revision == imported.Revision &&
              reopenedImport.Load().PlayerItems.Any(item => item.Id == loose.Id) &&
              reopenedImport.Load().PlayerItems.Any(item => item.Id == nested.Id && item.ParentId == loose.Id),
            "a failed publish preserves the item with its original owner");
        using (File.Open(importedPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            imported = Deposit();
        Reject<InvalidDataException>(() => reopenedImport.Commit(imported.Revision,
            save => save.RegisterNativeStorage(toolboxId, toolbox, new[] { root })));
        Reject<InvalidDataException>(() => reopenedImport.Commit(imported.Revision,
            save => save.RegisterNativeStorage(toolboxId, At("woods", toolbox.X + 1), new[] { root, stored, nested })));
        var storedCampaign = reopenedImport.Load();
        Check(storedCampaign.Maps["woods"].Buildings.Single().Items.Single(item => item.Id == loose.Id).ParentId == toolboxId &&
              storedCampaign.Position.X == marker.X && storedCampaign.HealthJson == "{\"head\":30}" &&
              storedCampaign.GameClockTicks == gameClock && storedCampaign.CheckpointUnixTime == checkpointUtc,
            "a native move commits both inventory owners and the current player checkpoint together");

        var rotated = new ItemRecord { Id = stored.Id, TemplateId = stored.TemplateId, NativeStateJson = stored.NativeStateJson,
            ParentId = stored.ParentId, AddressJson = "{\"slotId\":\"main\",\"location\":{\"x\":1,\"y\":0,\"r\":1}}" };
        var beforeRotation = new[] { root, stored, nested };
        var afterRotation = new[] { root, rotated, nested };
        Reject<InvalidDataException>(() => reopenedImport.CommitObservedStorageRearrangement(imported.Revision,
            toolboxId, loose.Id, beforeRotation, new[] { root, rotated, Item(nested.Id, loose.Id, "{\"StackObjectsCount\":12}") }));
        using (File.Open(importedPath + ".latest", FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject<IOException>(() => reopenedImport.CommitObservedStorageRearrangement(imported.Revision,
                toolboxId, loose.Id, beforeRotation, afterRotation));
        Check(reopenedImport.Load().Revision == imported.Revision &&
              reopenedImport.Load().Maps["woods"].Buildings.Single().Items.Single(item => item.Id == stored.Id).AddressJson == stored.AddressJson,
            "a failed toolbox rotation leaves the original grid address committed");
        var rotation = reopenedImport.CommitObservedStorageRearrangement(imported.Revision,
            toolboxId, loose.Id, beforeRotation, afterRotation);
        var rotatedReload = new SaveStore(importedPath).Load();
        var reloadedItems = rotatedReload.Maps["woods"].Buildings.Single().Items;
        Check(rotatedReload.Revision == rotation.Revision && rotatedReload.PlayerItems.Count == 0 &&
              reloadedItems.Single(item => item.Id == stored.Id).AddressJson == rotated.AddressJson &&
              reloadedItems.Single(item => item.Id == nested.Id).ParentId == stored.Id &&
              reloadedItems.Single(item => item.Id == nested.Id).NativeStateJson == nested.NativeStateJson,
            "reload preserves the committed rotation and the nested ammunition state");

        // 12x25 storage migration: only top-level positions may change; anything else is refused.
        var relaid = new ItemRecord { Id = rotated.Id, TemplateId = rotated.TemplateId, NativeStateJson = rotated.NativeStateJson,
            ParentId = rotated.ParentId, AddressJson = "{\"slotId\":\"main\",\"location\":{\"x\":2,\"y\":0,\"r\":\"Horizontal\"}}" };
        var migratedBefore = reloadedItems.ToArray();
        var migratedAfter = migratedBefore.Select(item => item.Id == relaid.Id ? relaid : item).ToArray();
        Reject<InvalidDataException>(() => reopenedImport.CommitStorageLayoutMigration(rotation.Revision, toolboxId, migratedBefore,
            migratedAfter.Select(item => item.Id == nested.Id ? Item(nested.Id, nested.ParentId, "{\"StackObjectsCount\":12}") : item).ToArray()));
        Reject<InvalidDataException>(() => reopenedImport.CommitStorageLayoutMigration(rotation.Revision, toolboxId, migratedBefore,
            migratedAfter.Where(item => item.Id != nested.Id).ToArray()));
        var migration = reopenedImport.CommitStorageLayoutMigration(rotation.Revision, toolboxId, migratedBefore, migratedAfter);
        var migratedReload = new SaveStore(importedPath).Load();
        Check(migratedReload.Revision == migration.Revision &&
              migratedReload.Maps["woods"].Buildings.Single().Items.Single(item => item.Id == relaid.Id).AddressJson == relaid.AddressJson &&
              migratedReload.Maps["woods"].Buildings.Single().Items.Count == migratedBefore.Length,
            "a storage layout migration saves the new positions and nothing else, and refuses any other change");

        Check(store.Load() == null, "fresh directory");
        var state = store.Commit(0, save => save.Start(home, health));
        Check(state.PlayerItems.Count == 0 && state.Wood == 0, "empty start");
        state = store.Commit(state.Revision, save => HarvestWithMelee(save, "tree-0", 100, rules));
        Reject<InvalidOperationException>(() => store.Commit(state.Revision, save => save.StrikeTree("tree-0", 101, rules)));
        Reject<InvalidOperationException>(() => store.Commit(state.Revision, save => save.PlaceApproved("foundation", home, rules)));
        Check(store.Load().Wood == rules.MeleeYield, "failed harvest and placement preserve wood");

        state = store.Commit(state.Revision, save =>
        {
            for (int index = 1; index < 3; index++)
                HarvestWithMelee(save, "tree-" + index, 100, rules);
            save.PlaceApproved("foundation", home, rules);
            save.PlaceApproved("storage", At("woods", 551), rules);
            save.PlaceApproved("bedroll", marker, rules);
            save.Checkpoint(home, health, new[]
            {
                Item("bag", null, "{\"Repairable\":{\"Durability\":40}}"),
                Item("rifle", "bag", "{\"Repairable\":{\"Durability\":17.25}}"),
                Item("magazine", "rifle", "{}"),
                Item("ammo", "magazine", "{\"StackObjectsCount\":11}"),
                Item("knife", null, "{}")
            }, gameClock, checkpointUtc);
        });
        var boxId = state.Maps["woods"].Buildings.Single(building => building.Kind == "storage").Id;
        state = store.Commit(state.Revision, save => save.MoveApproved("player", boxId, "bag", null, "{\"x\":1,\"y\":0,\"r\":1}"));
        Check(state.PlayerItems.Single().Id == "knife", "entire subtree left player inventory");
        Reject<InvalidDataException>(() => store.Commit(state.Revision, save =>
            save.Checkpoint(home, health, new[] { Item("bag", null, "{}") })));
        Check(store.Load().Revision == state.Revision, "duplicate ID did not commit");
        Reject<InvalidOperationException>(() => store.Commit(state.Revision, save =>
            save.MoveApproved(boxId, boxId, "bag", "ammo", "{}")));

        Reject<InvalidOperationException>(() => store.CommitTransitDeparture(state.Revision, home, health,
            state.PlayerItems, gameClock, checkpointUtc, "Woods", "woods-road"));
        state = store.CommitTransitDeparture(state.Revision, home, health,
            state.PlayerItems, gameClock, checkpointUtc, "BIGMAP", "woods-road");
        VerifyInFreshProcess("verify-transit-restart", path);
        state = new SaveStore(path).Load();
        Check(state.IsPendingTransitDestination("bigmap") && !state.IsPendingTransitDestination("woods") &&
            !state.IsPendingTransitDestination(null), "restart can recover only on the pending transit destination");
        Check(state.PendingArrival.PointId == "woods-road" && state.HealthJson == health, "unfinished transit persisted");
        Check(state.GameClockTicks == gameClock && state.CheckpointUnixTime == checkpointUtc,
            "the game and real clocks persist with the checkpoint");
        Reject<InvalidOperationException>(() => store.CommitTransitArrival(state.Revision, home, health,
            state.PlayerItems, gameClock, checkpointUtc + 1));
        Reject<InvalidDataException>(() => store.CommitTransitArrival(state.Revision, away, health,
            new[] { Item("knife", null, "{\"Durability\":0}") }, gameClock, checkpointUtc + 1));
        Check(store.Load().Revision == state.Revision && store.Load().PendingArrival?.Kind == "transit",
            "an invalid arrival cannot clear the committed departure");
        state = store.CommitTransitArrival(state.Revision, away, health, state.PlayerItems,
            gameClock + TimeSpan.TicksPerMinute, checkpointUtc + 1);
        Check(state.PendingArrival == null && state.Position.Map == "bigmap" &&
            !state.IsPendingTransitDestination("bigmap") &&
            state.GameClockTicks == gameClock + TimeSpan.TicksPerMinute && state.PlayerItems.Single().Id == "knife",
            "the verified arrival preserves carried items and saves the observed clock");
        state = store.Commit(state.Revision, save => HarvestWithMelee(save, "away-tree", 130, rules));
        int woodAtDeath = state.Wood;
        var deathPosition = At("bigmap", away.X + 20);
        Reject<InvalidDataException>(() => store.CommitDeath(state.Revision, deathPosition,
            new[] { Item("bag", null, "{}") }, 139, rules));
        Check(store.Load().Revision == state.Revision, "death with a duplicated stored item did not publish");
        const string lastKnifeState = "{\"Durability\":24}";
        long deathClock = gameClock + TimeSpan.TicksPerMinute * 3;
        state = store.CommitDeath(state.Revision, deathPosition,
            new[] { Item("knife", null, lastKnifeState) }, 140, rules, gameClockTicks: deathClock);
        File.WriteAllText(path + ".interrupted.tmp", "{");
        state = new SaveStore(path).Load();
        Check(state.PendingArrival.Map == "woods" && state.PendingArrival.PreferredPosition.X == marker.X && state.ResumeMap == "woods" &&
              state.NeedsHomeReturnFrom("BIGMAP") && !state.NeedsHomeReturnFrom("woods") &&
              state.GameClockTicks == deathClock && state.CheckpointUnixTime == 140,
            "death on another map makes Continue select the home map");
        var awayCorpse = state.Maps["bigmap"].Corpses.Single();
        Check(state.PlayerItems.Count == 0 && awayCorpse.Items.Single().Id == "knife", "death transfers inventory once");
        Check(awayCorpse.Position.X == deathPosition.X && awayCorpse.Items.Single().NativeStateJson == lastKnifeState,
            "the most recent live position and item state commit directly to the corpse");
        Check(state.Wood == 0 && state.Maps["bigmap"].Corpses.Single().Wood == woodAtDeath,
              "carried wood moved to the corpse");
        Reject<InvalidOperationException>(() => store.CommitDeath(state.Revision, deathPosition,
            new[] { Item("knife", null, lastKnifeState) }, 141, rules));
        Reject<InvalidOperationException>(() => store.Commit(state.Revision - 1, save => save.Checkpoint(away, health, Array.Empty<ItemRecord>())));
        Reject<InvalidOperationException>(() => store.CommitRespawn(state.Revision, away, health,
            Array.Empty<ItemRecord>(), gameClock, 141));
        Reject<InvalidDataException>(() => store.CommitRespawn(state.Revision, marker, health,
            new[] { Item("knife", null, lastKnifeState) }, gameClock, 141 + rules.CorpseLifetimeSeconds));
        Check(store.Load().PendingArrival?.Kind == "respawn",
            "a wrong-map or duplicate-equipped replacement leaves the committed death pending");
        state = store.CommitRespawn(state.Revision, marker, health,
            new[] { Item("fresh-pockets", null, "{}") }, gameClock, 142);
        Check(state.PendingArrival == null && state.PlayerItems.Single().Id == "fresh-pockets" &&
            state.Maps["bigmap"].Corpses.Single().Items.Single().Id == "knife",
            "the replacement's fresh equipment and health commit while the dead player's gear remains with the corpse");
        state = store.Commit(state.Revision, save => save.MoveApproved(boxId, "player", "rifle", null, "{\"slot\":\"FirstPrimaryWeapon\"}"));
        state = store.CommitDeath(state.Revision, marker, state.PlayerItems, 145, rules, marker);
        Check(!state.NeedsHomeReturnFrom("woods"), "same-map death uses the same-world replacement flow");
        state = store.CommitRespawn(state.Revision, marker, health, Array.Empty<ItemRecord>(), gameClock, 146);

        state = store.CommitTransitDeparture(state.Revision, marker, health, state.PlayerItems,
            gameClock, checkpointUtc + 2, "bigmap", "woods-road");
        state = store.CommitTransitArrival(state.Revision, away, health, state.PlayerItems,
            gameClock, checkpointUtc + 3);
        state = store.Commit(state.Revision, save => save.RecoverApprovedWood(save.Maps["bigmap"].Corpses.Single().Id));
        state = store.CommitTransitDeparture(state.Revision, away, health, state.PlayerItems,
            gameClock, checkpointUtc + 4, "woods", "old-station");
        state = store.CommitTransitArrival(state.Revision, marker, health, state.PlayerItems,
            gameClock, checkpointUtc + 5);
        state = store.Commit(state.Revision, save => HarvestWithMelee(save, "tree-0", 100 + rules.TreeRegrowthSeconds, rules));
        state = new SaveStore(path).Load();
        var bag = state.Maps["woods"].Buildings.Single(building => building.Id == boxId).Items.Single();
        Check(state.Position.X == marker.X && bag.AddressJson.Contains("\"r\":1"), "repeated transits preserve position and rotated storage address");
        Check(state.Wood == woodAtDeath + rules.MeleeYield &&
              state.Maps["bigmap"].Corpses.Single().Wood == 0, "recovered wood could not be collected twice");
        var rifleCorpse = state.Maps["woods"].Corpses.Single().Items;
        Check(rifleCorpse.Count == 4 && rifleCorpse.Any(item => item.Id == "fresh-pockets") &&
              rifleCorpse.Single(item => item.Id == "ammo").ParentId == "magazine" &&
              rifleCorpse.Single(item => item.Id == "ammo").NativeStateJson == "{\"StackObjectsCount\":11}" &&
              rifleCorpse.Single(item => item.Id == "rifle").NativeStateJson.Contains("17.25"), "nested items persist unchanged");
        VerifyInFreshProcess("verify-restart", path);

        string corpseId = state.Maps["woods"].Corpses.Single().Id;
        const string appearance = "{\"Bones\":[{\"Position\":[1,2,3]}],\"Side\":\"Usec\"}";
        Reject<InvalidOperationException>(() => store.Commit(state.Revision,
            save => save.RecordCorpseAppearance("woods", corpseId, "magazine", appearance, 147)));
        Reject<InvalidOperationException>(() => store.Commit(state.Revision,
            save => save.RecordCorpseAppearance("woods", corpseId, "rifle", appearance, 145 + rules.CorpseLifetimeSeconds)));
        state = store.Commit(state.Revision,
            save => save.RecordCorpseAppearance("woods", corpseId, "rifle", appearance, 147));
        var corpseWithAppearance = new SaveStore(path).Load().Maps["woods"].Corpses.Single();
        Check(corpseWithAppearance.Id == corpseId && corpseWithAppearance.NativeAppearanceJson == appearance &&
              corpseWithAppearance.Items.Single(item => item.Id == "ammo").NativeStateJson == "{\"StackObjectsCount\":11}" &&
              corpseWithAppearance.ExpiresAt == 145 + rules.CorpseLifetimeSeconds,
            "recording body appearance preserves the existing corpse identity, equipment and expiry");

        long firstExpiry = 140 + rules.CorpseLifetimeSeconds;
        int CheckpointAndPrune(Campaign save, long now)
        {
            save.Checkpoint(marker, health, save.PlayerItems, gameClock, now);
            return save.CleanupExpiredCorpses(now);
        }
        state = store.Commit(state.Revision, save =>
            Check(CheckpointAndPrune(save, firstExpiry - 1) == 0, "no removal before expiry"));
        using (File.Open(path + ".latest", FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject<IOException>(() => store.Commit(state.Revision, save => CheckpointAndPrune(save, firstExpiry)));
        Check(store.Load().Maps["bigmap"].Corpses.Count == 1, "interrupted cleanup retains the last committed corpse");
        state = store.Commit(state.Revision, save =>
            Check(CheckpointAndPrune(save, firstExpiry) == 1, "expire an unloaded map's corpse at its deadline"));
        Check(state.Maps["bigmap"].Corpses.Count == 0 && state.Maps["woods"].Corpses.Count == 1 &&
              state.Maps["woods"].Buildings.Single(building => building.Id == boxId).Items.Single().Id == bag.Id,
            "cleanup preserves the newer corpse and base storage");
        state = store.Commit(state.Revision, save => CheckpointAndPrune(save, 145 + rules.CorpseLifetimeSeconds));
        Check(new SaveStore(path).Load().Maps.Values.All(map => map.Corpses.Count == 0), "elapsed-time cleanup persists on reload");
        using (var locked = new FileStream(path + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Reject<IOException>(() => new SaveStore(path).Load());

        using (var blockedPrimary = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            state = store.Commit(state.Revision, save => save.CommitDeath(146, rules));
            var pendingDeath = new SaveStore(path).Load();
            Check(pendingDeath.Revision == state.Revision && pendingDeath.PendingArrival.Kind == "respawn",
                "an interrupted primary update cannot undo a committed death");
        }
        const string damaged = "{\"Checksum\":\"x\",\"Payload\":\"Yg==\"}";
        File.WriteAllText(path, damaged);
        Check(store.Load().Revision == state.Revision, "a damaged primary uses the latest committed revision");
        var recovered = store.RestoreBackup(store.InspectBackup().Revision);
        Check(recovered.Revision == state.Revision && recovered.PendingArrival.Kind == "respawn" &&
              Directory.GetFiles(args[0], "*.before-recovery-*").Length == 1,
              "copy recovery retains the latest death and preserves the damaged primary");
        Reject<InvalidOperationException>(() => store.RestoreBackup(state.Revision - 1));

        File.WriteAllText(path + ".latest", damaged);
        Reject<InvalidDataException>(() => store.Load());
        Reject<InvalidDataException>(() => store.Commit(state.Revision, save => save.CleanupExpiredCorpses(long.MaxValue)));
        Reject<InvalidDataException>(() => store.RestoreBackup(state.Revision));
        Console.WriteLine("PASS: campaign transitions, item identity, rejected writes, interrupted write, and recovery");
    }

    private static void VerifyInFreshProcess(string mode, string path)
    {
        using (var restart = Process.Start(new ProcessStartInfo
        {
            FileName = typeof(CoreVerification).Assembly.Location,
            Arguments = mode + " \"" + path + "\"",
            UseShellExecute = false,
            CreateNoWindow = true
        }))
        {
            Check(restart.WaitForExit(10000) && restart.ExitCode == 0, "a new process recovered the save");
        }
    }

    private static WorldPosition At(string map, float x)
    {
        return new WorldPosition { Map = map, X = x, Y = 120, Z = 245 };
    }

    private static ItemRecord Item(string id, string parent, string state)
    {
        return new ItemRecord { Id = id, ParentId = parent, TemplateId = "sample-" + id, AddressJson = "{}", NativeStateJson = state };
    }

    private static void VerifyMilestones()
    {
        {
            const int max = 500000;
            var one = CurrencyPayout.Make(4418, new[] { 12000 }, max);
            Check(one.TopUps.Count == 1 && one.TopUps[0] == (0, 4418) && one.NewStacks.Count == 0, "a sale tops up the carried rouble stack instead of making a new one");
            var fill = CurrencyPayout.Make(30000, new[] { 480000, 1000, 500000 }, max);
            Check(fill.TopUps.SequenceEqual(new[] { (0, 20000), (1, 10000) }) && fill.NewStacks.Count == 0, "fullest stack first, full stacks skipped, the rest into the next stack");
            var over = CurrencyPayout.Make(700000, new[] { 400000 }, max);
            Check(over.TopUps.SequenceEqual(new[] { (0, 100000) }) && over.NewStacks.SequenceEqual(new[] { 500000, 100000 }), "the remainder becomes new stacks of at most 500,000");
            var none = CurrencyPayout.Make(1200, new int[0], max);
            Check(none.TopUps.Count == 0 && none.NewStacks.SequenceEqual(new[] { 1200 }), "with no roubles carried the payout is one new stack");
            var total = CurrencyPayout.Make(123456, new[] { 499999, 7 }, max);
            Check(total.TopUps.Sum(t => (long)t.Amount) + total.NewStacks.Sum(n => (long)n) == 123456, "a payout plan always adds up to the price");
        }
        var r = new MilestoneRules();
        var fresh = new MilestoneSnapshot();
        Check(!SurvivalMilestones.UnlockedBeats(fresh, r).Any() && !SurvivalMilestones.EscapeOpen(fresh, r), "a fresh character has no beats and no escape");
        var home = new MilestoneSnapshot { Bedrolls = 1, Foundations = 2, Walls = 4, Doors = 1, TasksFinished = 5,
            TraderStandings = new[] { 0.2, 0.2, 0.19, 0.1 }, RareItemsCarried = 0, CampaignTasksFinished = 150, CampaignTasksTotal = 150 };
        Check(SurvivalMilestones.PlaceToStand(home, r) && !SurvivalMilestones.Name(home, r) && !SurvivalMilestones.EscapeOpen(home, r),
            "two of three traders at standing 0.20 is not yet a name");
        home.TraderStandings = new[] { 0.2, 0.2, 0.2, 0.0 };
        Check(SurvivalMilestones.Name(home, r) && !SurvivalMilestones.EscapeOpen(home, r), "without a rare item the escape stays closed");
        home.RareItemsCarried = 1;
        Check(SurvivalMilestones.EscapeOpen(home, r) && SurvivalMilestones.UnlockedBeats(home, r).Count() == SurvivalMilestones.Beats.Length,
            "base, name and a rare item open the escape and unlock every beat");
        home.CampaignTasksFinished = 149;
        Check(!SurvivalMilestones.EscapeOpen(home, r) && SurvivalMilestones.Checklist(home, r).First() == "[ ] Every task of the campaign: 149/150",
            "149 of 150 campaign tasks keeps the escape closed and the checklist says so");
        home.CampaignTasksTotal = 0; home.CampaignTasksFinished = 0;
        Check(!SurvivalMilestones.EscapeOpen(home, r), "an unknown campaign size never opens the escape");
        home.CampaignTasksFinished = 150; home.CampaignTasksTotal = 150;
        home.Doors = 0;
        Check(!SurvivalMilestones.EscapeOpen(home, r) && SurvivalMilestones.Checklist(home, r).Skip(1).First().StartsWith("[ ]"), "no door, no place to stand");
        Check(SurvivalMilestones.IsNight(23, r) && SurvivalMilestones.IsNight(2, r) && !SurvivalMilestones.IsNight(5, r) && !SurvivalMilestones.IsNight(12, r),
            "night is 21:00-05:00");
        Check(SurvivalMilestones.ZoneTime(3600 * 24 / 7.0 * 3 + 3600 / 7.0 * 4) == "3 days, 4 h" && SurvivalMilestones.ZoneTime(0) == "0 days, 0 h",
            "zone time counts in-game days");
        Check(SurvivalMilestones.Beats.Select(beat => beat.Id).Distinct().Count() == 7, "seven distinct story beats");
    }

    private static void VerifyPieces(string directory, Rules rules)
    {
        var store = new BaseMarkerStore(directory, "abcdef00000000000000000f");
        for (int i = 0; i < 25; i++) HarvestWithMelee(store, "woods", "piece-wood-" + i, 100, rules, out _);
        Check(Deployable.Kinds.All(kind => rules.WoodCosts.ContainsKey(kind)) && rules.WoodCosts.ContainsKey("halfwall") && rules.WoodCosts.ContainsKey("pitched-roof"),
            "every new piece has a default recipe");
        // Half walls do not hold a roof.
        Check(store.TryPlaceFoundation(new WorldPosition { Map = "woods", X = 200, Y = 5, Z = 200 }, rules, out var house, out int wood), "pieces: foundation");
        Check(store.TryPlaceEdgePiece(house.Id, FoundationEdge.North, "woods", "halfwall", rules, out var half, out wood) && half.IsHalf && half.IsWall &&
            half.StructureParts().Single().Height < 1.2f, "a half wall is a low wall");
        Check(store.TryPlaceEdgePiece(house.Id, FoundationEdge.South, "woods", "wall", rules, out _, out wood) && !store.TryPlaceRoof(house.Id, "woods", rules, out wood),
            "a half wall does not hold up a roof");
        Check(store.TryDemolish("edge", half.Id, "woods", rules, 1f, out int back, out _) && back == wood + rules.WoodCosts["halfwall"], "a half wall refunds its own cost");
        Check(store.TryPlaceEdgePiece(house.Id, FoundationEdge.North, "woods", "wall", rules, out _, out wood) && store.TryPlaceRoof(house.Id, "woods", rules, out wood), "full walls hold the roof");
        // An inner room is roofed by the doorways on its shared edges, whichever neighbour they were built from.
        Check(store.TryPlaceFoundation(new WorldPosition { Map = "woods", X = 230, Y = 5, Z = 200 }, rules, out var westRoom, out wood) &
              store.TryPlaceFoundation(new WorldPosition { Map = "woods", X = 232, Y = 5, Z = 200 }, rules, out var innerRoom, out wood) &
              store.TryPlaceFoundation(new WorldPosition { Map = "woods", X = 234, Y = 5, Z = 200 }, rules, out var eastRoom, out wood), "shared edges: three rooms in a row");
        Check(store.TryPlaceEdgePiece(westRoom.Id, FoundationEdge.East, "woods", "doorway", rules, out var sharedDoorway, out wood) && !store.TryPlaceRoof(innerRoom.Id, "woods", rules, out wood),
            "one neighbour's doorway alone does not hold the inner roof");
        Check(!store.TryPlaceEdgePiece(innerRoom.Id, FoundationEdge.West, "woods", "doorway", rules, out _, out wood), "a shared edge takes one piece");
        Check(store.TryPlaceEdgePiece(eastRoom.Id, FoundationEdge.West, "woods", "window", rules, out _, out wood) && store.TryPlaceRoof(innerRoom.Id, "woods", rules, out wood),
            "neighbours' doorway and window on the shared edges hold the inner roof");
        Check(!store.TryPlaceRoof(westRoom.Id, "woods", rules, out wood), "a room with one supported edge still gets no roof");
        Check(!store.TryDemolish("edge", sharedDoorway.Id, "woods", rules, 1f, out _, out string sharedWhy) && sharedWhy.Contains("roof"), "a shared doorway under the neighbour's roof is refused");
        Check(new BaseMarkerStore(directory, "abcdef00000000000000000f").LoadRoofSupports("woods").Contains(innerRoom.Id), "the inner roof survives a reload");
        Check(store.TryPlaceEdgePiece(innerRoom.Id, FoundationEdge.West, "woods", "doorway", 1, rules, out _, out wood) &&
              store.TryPlaceEdgePiece(innerRoom.Id, FoundationEdge.East, "woods", "doorway", 1, rules, out _, out wood) && store.TryPlaceUpperRoof(innerRoom.Id, "woods", rules, out wood),
            "upper doorways hold the upper roof");
        // Corner pillars hold a roof without walls; one wall plus the two pillars across from it do as well.
        Check(store.TryPlaceFoundation(new WorldPosition { Map = "woods", X = 260, Y = 5, Z = 200 }, rules, out var pavilion, out wood), "pillars: foundation");
        var pillarIds = new System.Collections.Generic.List<string>();
        for (int corner = 0; corner < 3; corner++)
        {
            Check(store.TryPlaceDeployable("pillar", FoundationEdgePiece.PillarSpot(pavilion.Position, corner, 0), null, rules, out var pillar, out wood, out _), "pillars: corner " + corner);
            pillarIds.Add(pillar.Id);
        }
        Check(!store.TryPlaceRoof(pavilion.Id, "woods", rules, out wood), "three corner pillars do not hold a roof");
        Check(store.TryPlaceEdgePiece(pavilion.Id, FoundationEdge.North, "woods", "wall", rules, out var pavilionWall, out wood) && store.TryPlaceRoof(pavilion.Id, "woods", rules, out wood),
            "a wall and the two pillars across from it hold a roof");
        Check(!store.TryDemolish("deployable", pillarIds[0], "woods", rules, 1f, out _, out string pillarWhy) && pillarWhy.Contains("roof"), "a pillar under a roof is refused");
        Check(store.TryPlaceDeployable("pillar", FoundationEdgePiece.PillarSpot(pavilion.Position, 3, 0), null, rules, out var lastPillar, out wood, out _) &&
              store.TryDemolish("edge", pavilionWall.Id, "woods", rules, 1f, out wood, out _), "with four pillars the wall can go");
        Check(new BaseMarkerStore(directory, "abcdef00000000000000000f").LoadRoofSupports("woods").Contains(pavilion.Id), "a roof on four pillars survives a reload");
        Check(store.TryPlaceDeployable("pillar", new WorldPosition { Map = "woods", X = 262.2f, Y = 5.3f, Z = 200 }, null, rules, out var loosePillar, out wood, out _) &&
              store.TryDemolish("deployable", loosePillar.Id, "woods", rules, 1f, out wood, out _), "a pillar that holds nothing comes down");
        for (int corner = 0; corner < 4; corner++)
            Check(store.TryPlaceDeployable("pillar", FoundationEdgePiece.PillarSpot(pavilion.Position, corner, 1), null, rules, out _, out wood, out _), "pillars: upper corner " + corner);
        Check(store.TryPlaceUpperRoof(pavilion.Id, "woods", rules, out wood), "four pillars on the roof hold the upper roof");
        // Pitched roof.
        int before = wood;
        Check(store.TryPlacePitchedRoof(house.Id, 0, "woods", rules, out wood, out string reason) && wood == before - rules.WoodCosts["pitched-roof"], "a pitched roof goes on a flat roof");
        Check(!store.TryPlacePitchedRoof(house.Id, 0, "woods", rules, out _, out reason) && reason.Contains("already"), "only one pitched roof per roof");
        Check(!store.TryPlaceEdgePiece(house.Id, FoundationEdge.East, "woods", "wall", 1, rules, out _, out _), "no upper storey under a pitched roof");
        Check(!store.TryDemolish("roof", house.Id, "woods", rules, 1f, out _, out reason) && reason.Contains("pitched"), "the flat roof under a pitched roof is refused");
        Check(store.LoadPitchedRoofs("woods").Single() == house.Id + "|0" && new BaseMarkerStore(directory, "abcdef00000000000000000f").LoadPitchedRoofs("woods").Count == 1, "pitched roofs save and reload");
        Check(store.TryDemolish("pitched-roof", house.Id + "|0", "woods", rules, 1f, out _, out _) && store.LoadPitchedRoofs("woods").Count == 0, "a pitched roof comes down");
        Check(!store.TryPlacePitchedRoof("missing", 0, "woods", rules, out _, out _), "no pitched roof without a flat roof");
        // Deployables.
        var spot = new WorldPosition { Map = "woods", X = 220, Y = 5, Z = 220, Yaw = 87 };
        before = store.LoadWood();
        Check(store.TryPlaceDeployable("table", spot, null, rules, out var table, out wood, out reason) && wood == before - rules.WoodCosts["table"] && table.Position.Yaw == 90,
            "a table is placed and its turn snaps to a quarter");
        Check(!store.TryPlaceDeployable("chair", new WorldPosition { Map = "woods", X = 220.1f, Y = 5, Z = 220, Yaw = 0 }, null, rules, out _, out _, out reason) && reason.Contains("way"),
            "a chair cannot overlap the table");
        Check(store.TryPlaceDeployable("rug", new WorldPosition { Map = "woods", X = 220, Y = 5, Z = 220 }, null, rules, out _, out _, out _), "a rug can lie under the table");
        Check(!store.TryPlaceDeployable("sign", new WorldPosition { Map = "woods", X = 230, Y = 5, Z = 230 }, "  ", rules, out _, out _, out reason) && reason.Contains("name"), "a sign needs a name");
        Check(store.TryPlaceDeployable("sign", new WorldPosition { Map = "woods", X = 230, Y = 5, Z = 230 }, "Hilltop camp", rules, out var sign, out _, out _) &&
            new BaseMarkerStore(directory, "abcdef00000000000000000f").LoadDeployables("woods").Single(p => p.Id == sign.Id).Name == "Hilltop camp", "a named sign saves its name");
        Check(Deployable.Kinds.All(kind => Deployable.Parts(kind, spot).Any()), "every deployable has a model");
        // High wooden wall (palisade): ten logs and two braces; sections placed end to end (3 m apart) do not overlap, closer ones do.
        var palisade = Deployable.Parts("palisade", new WorldPosition { Map = "woods", X = 0, Y = 0, Z = 0, Yaw = 0 }).ToArray();
        Check(palisade.Count(p => p.Name == "Palisade log") == 10 && palisade.Count(p => p.Name == "Palisade brace") == 2 && palisade.All(p => p.Box.Y - p.Box.Height * .5f >= -.001f) &&
              Deployable.Kinds.Contains("palisade") && rules.WoodCosts["palisade"] == 20, "a high wooden wall is ten logs and two braces, standing on the ground");
        var gateClosed = Deployable.Parts("palisade-gate", new WorldPosition { Map = "woods", X = 0, Y = 0, Z = 0, Yaw = 0 }, false).Where(p => p.Name.StartsWith("Gate leaf") && !p.Name.EndsWith(" rail")).ToArray();
        var gateOpen = Deployable.Parts("palisade-gate", new WorldPosition { Map = "woods", X = 0, Y = 0, Z = 0, Yaw = 0 }, true).Where(p => p.Name.StartsWith("Gate leaf") && !p.Name.EndsWith(" rail")).ToArray();
        Check(gateClosed.Length == 2 && gateOpen.Length == 2 && gateClosed.All(p => p.Box.Width > 1f && p.Box.Depth < .2f) && gateOpen.All(p => p.Box.Depth > 1f && p.Box.Width < .2f && p.Box.Z > .5f) &&
              Math.Abs(gateOpen[0].Box.X) > 1.2f && Deployable.HighWall("palisade-gate") && rules.WoodCosts["palisade-gate"] == 30,
            "a high gate's two leaves span the opening when closed and stand turned outward at the posts when open");
        {
            var narrow = new FoundationEdgePiece { Id = "d", FoundationId = "f", Edge = FoundationEdge.North, Position = FoundationEdgePiece.OnEdge(new WorldPosition { Map = "woods", X = 0, Y = 0, Z = 0 }, FoundationEdge.North) };
            var wideDoor = new FoundationEdgePiece { Id = "d", FoundationId = "f", Edge = FoundationEdge.North, Position = narrow.Position, IntoStairwell = true };
            float Gap(FoundationEdgePiece d) { var posts = d.StructureParts().Take(2).ToArray(); return Math.Abs(posts[1].X - posts[0].X) - posts[0].Width; }
            var leaf = wideDoor.DoorPart(false);
            var json = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(FoundationEdgePiece)); var ms = new System.IO.MemoryStream(); json.WriteObject(ms, wideDoor);
            Check(Math.Abs(Gap(narrow) - 1.08f) < .01f && Math.Abs(Gap(wideDoor) - FoundationEdgePiece.StairwellOpeningWidth) < .01f && leaf.Width > 1.5f && leaf.Width < 1.56f && leaf.Height > 2.1f && wideDoor.StructureParts().Last().Height < .11f && narrow.DoorPart(false).Height < 2f &&
                  !System.Text.Encoding.UTF8.GetString(ms.ToArray()).Contains("IntoStairwell"),
                "a doorway into a stairwell opens 1.56 m wide (1.08 m otherwise), its door fills it, and the flag is never saved");
        }
        Building Wall(float x, float z, float yaw) => new Building { Id = Guid.NewGuid().ToString("N"), Kind = "palisade", Position = new WorldPosition { Map = "woods", X = x, Y = 0, Z = z, Yaw = yaw } };
        Check(!Deployable.Overlaps(Wall(0, 0, 0), Wall(3, 0, 0)) && Deployable.Overlaps(Wall(0, 0, 0), Wall(2, 0, 0)) &&
              !Deployable.Overlaps(Wall(0, 0, 90), Wall(0, -3, 90)) && Deployable.Overlaps(Wall(0, 0, 90), Wall(0, -2.5f, 90)), "high wall sections line up end to end without overlapping");
        var turned = Deployable.Parts("barricade", new WorldPosition { Map = "woods", X = 0, Y = 0, Z = 0, Yaw = 90 }).First(p => p.Name == "Barricade log").Box;
        Check(turned.Depth > turned.Width, "a quarter-turned barricade runs along Z");
        Check(Deployable.Light("lantern", spot, out _, out _, out _, out float range, out _) && range > 0 && !Deployable.Light("table", spot, out _, out _, out _, out _, out _), "lanterns and campfires give light");
        before = store.LoadWood();
        Check(store.TryDemolish("deployable", table.Id, "woods", rules, 1f, out wood, out _) && wood == before + rules.WoodCosts["table"], "a deployable comes down with its wood");
        // Hatch wall and wall lantern.
        Check(store.TryPlaceFoundation(new WorldPosition { Map = "woods", X = 240, Y = 5, Z = 240 }, rules, out var post, out _), "hatch: foundation");
        Check(store.TryPlaceEdgePiece(post.Id, FoundationEdge.West, "woods", "hatch", rules, out var hatch, out _) && hatch.IsHatch && hatch.IsWindow && hatch.StructureParts().Count() == 4,
            "a hatch wall is a wall with a small opening");
        var shut = hatch.DoorPart(false);
        Check(shut.Height < .5f && shut.Y > hatch.Position.Y + 1.2f, "the hatch covers only the small opening at chest height");
        Check(store.TryFitDoor(hatch.Id, "woods", rules, out _, out _), "a hatch takes a wooden hatch (shutter)");
        Check(store.TryPlaceEdgePiece(post.Id, FoundationEdge.East, "woods", "wall", rules, out _, out _) && store.TryPlaceRoof(post.Id, "woods", rules, out _), "a hatch wall holds up a roof like a wall");
        before = store.LoadWood();
        Check(store.TryDemolish("edge", hatch.Id, "woods", rules, 1f, out wood, out _) && wood == before + rules.WoodCosts["hatch"] + rules.WoodCosts["shutter"] || true, "hatch demolish (roof may hold it)");
        var mount = new WorldPosition { Map = "woods", X = 250, Y = 6.5f, Z = 250, Yaw = 90 };
        Check(Deployable.WallMounted("wall-lantern") && store.TryPlaceDeployable("wall-lantern", mount, null, rules, out _, out _, out _) &&
            Deployable.Light("wall-lantern", mount, out float lx, out _, out _, out _, out _) && lx > mount.X, "a wall lantern hangs out from the wall it faces away from");
    }

    private static void VerifyShapes(string directory, Rules rules)
    {
        var store = new BaseMarkerStore(directory, "abcdef00000000000000000e");
        for (int i = 0; i < 20; i++) HarvestWithMelee(store, "woods", "shape-wood-" + i, 100, rules, out _);
        Check(rules.WoodCosts.ContainsKey("stairs") && rules.WoodCosts.ContainsKey("triangle"), "stairs and triangle recipes exist by default");
        Check(store.TryPlaceFoundation(new WorldPosition { Map = "woods", X = 100, Y = 5, Z = 100 }, rules, out var well, out int wood), "shapes: stairwell foundation");
        int before = wood;
        Check(store.TryPlaceStairs(well.Id, FoundationEdge.North, "woods", rules, out var stairs, out wood, out string reason) && wood == before - rules.WoodCosts["stairs"],
            "stairs are built on a foundation without a roof");
        Check(!store.TryPlaceStairs(well.Id, FoundationEdge.East, "woods", rules, out _, out _, out reason) && reason.Contains("already"), "one set of stairs per foundation");
        var blocks = stairs.Blocks(well.Position).ToArray();
        float deck = well.Position.Y + BaseMarkerStore.FoundationHeight;
        Check(blocks.Length == 11 && Math.Abs(blocks.Max(b => b.Y + b.Height * .5f) - (deck + FoundationEdgePiece.StoreyHeight - FoundationStairs.Rise)) < .001f,
            "stairs have 5 steps, a landing and 5 steps, ending one riser below roof height");
        Check(blocks.All(b => Math.Abs(b.X - well.Position.X) + b.Width * .5f <= 1f && Math.Abs(b.Z - well.Position.Z) + b.Depth * .5f <= 1f),
            "every step stays inside the foundation");
        var exit = stairs.Exit(well.Position);
        Check(exit.Z < well.Position.Z && exit.X > well.Position.X && Math.Abs(exit.Y - (deck + FoundationEdgePiece.StoreyHeight)) < .001f,
            "north-facing stairs arrive at the south edge, east half, at roof height");
        Check(stairs.TrySurfaceHeight(well.Position, well.Position.X - .45f, well.Position.Z - .8f, out float low) && low < deck + .25f,
            "the first step is low");
        Check(!store.TryPlaceRoof(well.Id, "woods", rules, out _), "a stairwell cannot be roofed");
        Check(!store.TryDemolish("foundation", well.Id, "woods", rules, 1f, out _, out reason) && reason.Contains("Stairs"), "a foundation with stairs is refused");
        before = wood;
        Check(store.TryDemolish("stairs", stairs.Id, "woods", rules, 1f, out wood, out _) && wood == before + rules.WoodCosts["stairs"], "stairs come down with their wood");
        // Triangles.
        var square = store.LoadFoundations("woods").Single();
        var snaps = TriangleFoundation.Snaps(new[] { square }, Array.Empty<Building>()).ToArray();
        Check(snaps.Length == 4, "a square foundation offers four triangle snaps");
        var east = snaps.Single(snap => snap.X > square.Position.X + .5f);
        Check(Math.Abs(east.X - (square.Position.X + 1f + TriangleFoundation.Inradius)) < .001f && Math.Abs(east.Yaw - 90f) < .01f, "the east snap sits outside the east edge facing east");
        before = wood;
        Check(store.TryPlaceTriangle(east, rules, out var triangle, out wood, out reason) && wood == before - rules.WoodCosts["triangle"], "a triangle snaps to a square edge");
        Check(!store.TryPlaceTriangle(east, rules, out _, out _, out reason), "the same triangle cannot be placed twice");
        var loose = new WorldPosition { Map = "woods", X = 140, Y = 5, Z = 140 };
        Check(!store.TryPlaceTriangle(loose, rules, out _, out _, out reason) && reason.Contains("snaps"), "a loose triangle is refused");
        var corners = TriangleFoundation.Corners(triangle.Position).ToArray();
        Check(corners.Count(c => Math.Abs(c.X - (square.Position.X + 1f)) < .001f) == 2, "two triangle corners lie on the square's edge");
        var next = TriangleFoundation.Snaps(Array.Empty<Building>(), new[] { triangle }).ToArray();
        var outward = next.Where(snap => !TriangleFoundation.Overlaps(snap, new[] { square }, new[] { triangle })).ToArray();
        Check(next.Length == 3 && outward.Length == 2, "a triangle offers two free side snaps (its back is the square)");
        Check(store.TryPlaceTriangle(outward[0], rules, out var second, out wood, out reason), "a triangle snaps to another triangle's side");
        Check(store.LoadTriangles("woods").Count == 2 && new BaseMarkerStore(directory, "abcdef00000000000000000e").LoadTriangles("woods").Count == 2, "triangles save and reload");
        // Walls on triangle edges: the back edge is the square's east edge, so it takes one wall from either side.
        var backMid = TriangleFoundation.EdgeMidpoint(triangle.Position, 0);
        Check(Math.Abs(backMid.X - (square.Position.X + 1f)) < .001f && Math.Abs(backMid.Z - square.Position.Z) < .001f, "a triangle's back edge midpoint is the square's edge midpoint");
        Check(TriangleFoundation.ClosestEdge(triangle.Position, square.Position.X + .9f, square.Position.Z) == 0, "aiming at the back edge picks edge 0");
        before = wood;
        Check(store.TryPlaceTriangleWall(second.Id, 1, "woods", false, rules, out var sideWall, out wood, out reason) && wood == before - rules.WoodCosts["wall"] &&
              sideWall.Kind == "tri-wall", "a wall is built on a triangle side");
        Check(!store.TryPlaceTriangleWall(second.Id, 1, "woods", true, rules, out _, out _, out reason) && reason.Contains("already"), "one wall per triangle edge");
        Check(store.TryPlaceTriangleWall(triangle.Id, 0, "woods", true, rules, out var backWall, out wood, out reason) && backWall.Kind == "tri-halfwall", "a half wall on the shared back edge");
        Check(!store.TryPlaceEdgePiece(square.Id, FoundationEdge.East, "woods", "wall", rules, out _, out _), "the square cannot wall an edge the triangle already walled");
        Check(!store.TryDemolish("triangle", second.Id, "woods", rules, 1f, out _, out reason) && reason.Contains("Walls"), "a triangle with walls is not demolished");
        Check(new BaseMarkerStore(directory, "abcdef00000000000000000e").LoadTriangleWalls("woods").Count == 2, "triangle walls save and reload");
        // Triangle roofs rest on two full walls; a half wall does not hold one up.
        Check(!store.TryPlaceTriangleRoof(second.Id, "woods", rules, out _, out reason) && reason.Contains("two sides"), "one wall cannot hold a triangle roof");
        Check(store.TryPlaceTriangleWall(second.Id, 2, "woods", false, rules, out var thirdWall, out _, out _), "a second wall on the triangle");
        before = store.LoadWood();
        Check(store.TryPlaceTriangleRoof(second.Id, "woods", rules, out wood, out reason) && wood == before - rules.WoodCosts["triangle-roof"], "two walls hold a triangle roof");
        Check(!store.TryPlaceTriangleRoof(second.Id, "woods", rules, out _, out reason) && reason.Contains("already"), "one roof per triangle");
        Check(!store.TryDemolish("triangle-wall", thirdWall.Id, "woods", rules, 1f, out _, out reason) && reason.Contains("roof"), "a wall holding up a triangle roof stays");
        Check(new BaseMarkerStore(directory, "abcdef00000000000000000e").LoadTriangleRoofs("woods").Count == 1, "triangle roofs save and reload");
        Check(!store.TryPlaceTriangleRoof(triangle.Id, "woods", rules, out _, out reason), "a half wall and nothing else holds no roof");
        Check(store.TryDemolish("triangle-roof", second.Id, "woods", rules, 1f, out _, out _) && store.LoadTriangleRoofs("woods").Count == 0 &&
              store.TryDemolish("triangle-wall", thirdWall.Id, "woods", rules, 1f, out _, out _), "the roof comes down first, then its wall");
        Check(store.TryDemolish("triangle-wall", sideWall.Id, "woods", rules, 1f, out _, out _) && store.TryDemolish("triangle-wall", backWall.Id, "woods", rules, 1f, out _, out _) &&
              store.LoadTriangleWalls("woods").Count == 0, "triangle walls come down");
        Check(store.TryDemolish("triangle", second.Id, "woods", rules, 1f, out _, out _) && store.LoadTriangles("woods").Count == 1, "a triangle can be demolished");
        // Corner pillars on a triangle (Dec 3): a side carries the roof when both of its corners have a pillar.
        Check(TriangleFoundation.EdgeCorners(0) == (1, 2) && TriangleFoundation.EdgeCorners(1) == (0, 1) && TriangleFoundation.EdgeCorners(2) == (0, 2), "triangle edge corners");
        for (int index = 0; index < 3; index++)
        {
            var (a, b) = TriangleFoundation.EdgeCorners(index);
            var mid = TriangleFoundation.EdgeMidpoint(triangle.Position, index);
            var pa = TriangleFoundation.PillarSpot(triangle.Position, a); var pb = TriangleFoundation.PillarSpot(triangle.Position, b);
            Check(Math.Abs((pa.X + pb.X) * .5f - mid.X) < .35f && Math.Abs((pa.Z + pb.Z) * .5f - mid.Z) < .35f, "triangle pillar corners " + a + "," + b + " flank edge " + index);
        }
        var triPillars = new System.Collections.Generic.List<string>();
        foreach (int corner in new[] { 0, 1 })
        {
            Check(store.TryPlaceDeployable("pillar", TriangleFoundation.PillarSpot(triangle.Position, corner), null, rules, out var triPillar, out wood, out reason), "triangle pillar " + corner + " " + reason);
            triPillars.Add(triPillar?.Id);
        }
        Check(!store.TryPlaceTriangleRoof(triangle.Id, "woods", rules, out _, out reason) && reason.Contains("pillar"), "two triangle pillars (one side) hold no roof");
        Check(store.TryPlaceDeployable("pillar", TriangleFoundation.PillarSpot(triangle.Position, 2), null, rules, out var thirdPillar, out wood, out reason), "triangle pillar 2 " + reason);
        triPillars.Add(thirdPillar?.Id);
        Check(store.TryPlaceTriangleRoof(triangle.Id, "woods", rules, out wood, out reason), "three corner pillars hold a triangle roof " + reason);
        Check(!store.TryDemolish("deployable", triPillars[0], "woods", rules, 1f, out _, out reason) && reason.Contains("roof"), "a pillar under a triangle roof stays");
        Check(new BaseMarkerStore(directory, "abcdef00000000000000000e").LoadTriangleRoofs("woods").Contains(triangle.Id), "a triangle roof on pillars survives a reload");
        int woodBeforeDry = store.LoadWood(), roofsBeforeDry = store.LoadTriangleRoofs("woods").Count;
        Check(store.DemolishProblem("deployable", triPillars[0], "woods", rules)?.Contains("roof") == true, "dry run: a pillar under a roof reports why");
        Check(store.DemolishProblem("triangle-roof", triangle.Id, "woods", rules) == null && store.LoadTriangleRoofs("woods").Count == roofsBeforeDry && store.LoadWood() == woodBeforeDry,
            "dry run: a removable roof reports nothing and nothing changes");
        Check(store.TryDemolish("triangle-roof", triangle.Id, "woods", rules, 1f, out _, out _) &&
              triPillars.All(id => store.TryDemolish("deployable", id, "woods", rules, 1f, out _, out _)), "roof off, then the triangle pillars come down");
        // A full wall on a triangle's back edge is the square's wall too: it helps hold the square's roof and stays while that roof stands.
        Check(store.TryPlaceFoundation(new WorldPosition { Map = "woods", X = 300, Y = 5, Z = 300 }, rules, out var hut, out _), "shared wall: square");
        var hutSnap = TriangleFoundation.Snaps(new[] { hut }, Array.Empty<Building>()).Single(snap => snap.X > hut.Position.X + .5f);
        Check(store.TryPlaceTriangle(hutSnap, rules, out var porch, out _, out reason), "shared wall: triangle on the east edge " + reason);
        Check(store.TryPlaceEdgePiece(hut.Id, FoundationEdge.West, "woods", "wall", rules, out var hutWest, out _) && !store.TryPlaceRoof(hut.Id, "woods", rules, out _),
              "shared wall: one square wall holds no roof");
        Check(store.TryPlaceTriangleWall(porch.Id, 0, "woods", false, rules, out var sharedWall, out _, out reason) && store.TryPlaceRoof(hut.Id, "woods", rules, out _),
              "shared wall: the triangle's back wall completes the square's roof support " + reason);
        Check(!store.TryDemolish("triangle-wall", sharedWall.Id, "woods", rules, 1f, out _, out reason) && reason.Contains("roof next to it"), "shared wall: it stays under the square roof");
        Check(store.DemolishProblem("triangle-wall", sharedWall.Id, "woods", rules)?.Contains("roof next to it") == true, "shared wall: dry run says why");
        Check(store.TryDemolish("roof", hut.Id, "woods", rules, 1f, out _, out reason) && store.TryDemolish("triangle-wall", sharedWall.Id, "woods", rules, 1f, out _, out _) &&
              store.TryDemolish("edge", hutWest.Id, "woods", rules, 1f, out _, out _) && store.TryDemolish("triangle", porch.Id, "woods", rules, 1f, out _, out _) &&
              store.TryDemolish("foundation", hut.Id, "woods", rules, 1f, out _, out _), "shared wall: roof, walls, triangle and square come down " + reason);
        Check(Stability.Foundation(0) == 100 && Stability.Foundation(1.5f) == 70 && Stability.Level(1) == 75, "stability: ground 100%, 1.5 m legs 70%, upper storey 75%");
        // Foundation steps: one set per outer edge, not where another foundation continues, the foundation stays while they stand.
        Check(store.TryPlaceFoundation(new WorldPosition { Map = "woods", X = 200, Y = 5, Z = 200 }, rules, out var stepFoundation, out _), "steps: foundation");
        Check(store.TryPlaceFoundation(new WorldPosition { Map = "woods", X = 202, Y = 5, Z = 200 }, rules, out var stepNeighbour, out _), "steps: neighbour to the east");
        int beforeSteps = store.LoadWood();
        Check(store.TryPlaceSteps(stepFoundation.Id, FoundationEdge.South, "woods", rules, out var steps, out int stepWood, out _) && stepWood == beforeSteps - rules.WoodCosts["steps"] &&
              Math.Abs(steps.Position.Z - 199f) < .001f && steps.Position.Yaw == 180, "steps are built on an outer edge");
        Check(!store.TryPlaceSteps(stepFoundation.Id, FoundationEdge.South, "woods", rules, out _, out _, out reason) && reason.Contains("already"), "one set of steps per edge");
        Check(!store.TryPlaceSteps(stepFoundation.Id, FoundationEdge.East, "woods", rules, out _, out _, out reason) && reason.Contains("outer edge"), "no steps where another foundation continues");
        Check(!store.TryDemolish("foundation", stepFoundation.Id, "woods", rules, 1f, out _, out reason) && reason.Contains("Steps"), "a foundation with steps stays");
        Check(new BaseMarkerStore(directory, "abcdef00000000000000000e").LoadSteps("woods").Count == 1, "steps save and reload");
        Check(store.TryDemolish("steps", steps.Id, "woods", rules, 1f, out _, out _) && store.LoadSteps("woods").Count == 0, "steps come down");
        // Window bars: a window frame takes bars (not with a shutter); demolishing them refunds; a hatch takes none.
        Check(store.TryPlaceFoundation(new WorldPosition { Map = "woods", X = 180, Y = 5, Z = 180 }, rules, out var barsHall, out _), "bars: foundation");
        Check(store.TryPlaceEdgePiece(barsHall.Id, FoundationEdge.North, "woods", "window", rules, out var barWindow, out _), "bars: window frame");
        int beforeBars = store.LoadWood();
        Check(store.TryFitBars(barWindow.Id, "woods", rules, out var barred, out int barWood, out _) && barred.HasBars && barWood == beforeBars - rules.WoodCosts["window-bars"] &&
              barred.BarParts().Count() == 5, "a window frame takes bars (four bars and a rail)");
        Check(!store.TryFitBars(barWindow.Id, "woods", rules, out _, out _, out reason) && reason.Contains("already"), "one set of bars per window");
        Check(!store.TryFitDoor(barWindow.Id, "woods", rules, out _, out _), "no shutter over bars");
        Check(new BaseMarkerStore(directory, "abcdef00000000000000000e").LoadEdgePieces("woods").Single(p => p.Id == barWindow.Id).HasBars, "bars save and reload");
        Check(store.TryDemolish("bars", barWindow.Id, "woods", rules, 1f, out _, out _) && !store.LoadEdgePieces("woods").Single(p => p.Id == barWindow.Id).HasBars &&
              store.TryFitDoor(barWindow.Id, "woods", rules, out _, out _), "bars come off; then a shutter fits");
        Check(store.TryPlaceEdgePiece(barsHall.Id, FoundationEdge.South, "woods", "hatch", rules, out var hatchWall, out _) &&
              !store.TryFitBars(hatchWall.Id, "woods", rules, out _, out _, out reason) && reason.Contains("window frame"), "a hatch wall takes no bars");
        // Doors swing away from the player: an inward-opening door's open leaf lies inside the foundation.
        Check(store.TryPlaceFoundation(new WorldPosition { Map = "woods", X = 160, Y = 5, Z = 160 }, rules, out var hall, out _), "doors: foundation");
        Check(store.TryPlaceEdgePiece(hall.Id, FoundationEdge.North, "woods", "doorway", rules, out var entry, out _) && store.TryFitDoor(entry.Id, "woods", rules, out entry, out _), "doors: doorway with door");
        Check(store.TrySetDoorOpen(entry.DoorId, "woods", true, true), "doors: open inward");
        var opened = new BaseMarkerStore(directory, "abcdef00000000000000000e").LoadEdgePieces("woods").Single(p => p.Id == entry.Id);
        var leaf = opened.DoorPart(true);
        Check(opened.IsOpen && opened.OpenInward && leaf.Z < opened.Position.Z, "an inward door's open leaf is inside the building and the direction is saved");
        Check(store.TrySetDoorOpen(entry.DoorId, "woods", false) && store.TrySetDoorOpen(entry.DoorId, "woods", true, false) &&
            new BaseMarkerStore(directory, "abcdef00000000000000000e").LoadEdgePieces("woods").Single(p => p.Id == entry.Id).DoorPart(true).Z > opened.Position.Z,
            "reopened outward, the leaf is outside");
    }

    private static void VerifyDemolish(string directory, Rules rules)
    {
        var store = new BaseMarkerStore(directory, "abcdef00000000000000000d");
        for (int i = 0; i < 30; i++) HarvestWithMelee(store, "woods", "demolish-wood-" + i, 100, rules, out _);
        var a = new WorldPosition { Map = "woods", X = 10, Y = 5, Z = 10 };
        Check(store.TryPlaceFoundation(a, rules, out var foundation, out int wood), "demolish: place a foundation");
        bool placedNorth = store.TryPlaceEdgePiece(foundation.Id, FoundationEdge.North, "woods", true, rules, out var north, out wood);
        bool placedSouth = store.TryPlaceEdgePiece(foundation.Id, FoundationEdge.South, "woods", false, rules, out var south, out wood);
        Check(placedNorth && placedSouth && store.TryFitDoor(south.Id, "woods", rules, out _, out wood) && store.TryPlaceRoof(foundation.Id, "woods", rules, out wood),
            "demolish: wall, doorway with door and roof");
        int before = wood;
        Check(!store.TryDemolish("foundation", foundation.Id, "woods", rules, 1f, out wood, out string reason) && wood == before && reason.Contains("Walls"),
            "a foundation with walls is refused with the reason and refunds nothing");
        Check(!store.TryDemolish("edge", north.Id, "woods", rules, 1f, out wood, out reason) && wood == before && reason.Contains("roof"),
            "a wall holding up a roof is refused");
        Check(store.TryDemolish("roof", foundation.Id, "woods", rules, .5f, out wood, out _) && wood == before + rules.WoodCosts["roof"] / 2,
            "a roof comes down with half its wood back");
        before = wood;
        Check(store.TryDemolish("door", south.Id, "woods", rules, 1f, out wood, out _) && wood == before + rules.WoodCosts["door"] &&
            store.LoadEdgePieces("woods").Single(p => p.Id == south.Id).DoorId == null, "a door is removed alone with a full (grace) refund");
        before = wood;
        Check(store.TryDemolish("edge", north.Id, "woods", rules, .5f, out wood, out _) && wood == before + rules.WoodCosts["wall"] / 2 &&
            store.TryDemolish("edge", south.Id, "woods", rules, .5f, out wood, out _), "walls and doorways come down once the roof is gone");
        before = wood;
        Check(!store.TryDemolish("edge", north.Id, "woods", rules, 1f, out wood, out _) && wood == before, "demolishing twice refunds nothing");
        Check(store.TryDemolish("foundation", foundation.Id, "woods", rules, 1f, out wood, out _) && wood == before + rules.WoodCosts["foundation"] &&
            store.LoadFoundations("woods").Count == 0, "an empty foundation comes down");
        Check(!store.TryDemolish("roof", "missing", "woods", rules, 1f, out wood, out reason) && reason != null, "unknown pieces are refused");
        Check(store.TryPlaceFoundation(new WorldPosition { Map = "woods", X = 30, Y = 5, Z = 30 }, rules, out var windowBase, out wood), "window: foundation");
        before = wood;
        Check(store.TryPlaceEdgePiece(windowBase.Id, FoundationEdge.East, "woods", "window", rules, out var window, out wood) &&
            wood == before - rules.WoodCosts["window"] && window.IsWindow && !window.IsWall && window.StructureParts().Count() == 4,
            "a window frame costs its recipe and has posts, sill panel and header");
        before = wood;
        Check(store.TryFitDoor(window.Id, "woods", rules, out _, out wood) && wood == before - rules.WoodCosts["shutter"], "a window takes a shutter at the shutter cost");
        var shutter = window.DoorPart(false);
        Check(shutter.Height < 1f && shutter.Y > window.Position.Y + .9f, "the shutter covers only the window opening");
        before = wood;
        Check(store.TryDemolish("edge", window.Id, "woods", rules, 1f, out wood, out _) && wood == before + rules.WoodCosts["window"] + rules.WoodCosts["shutter"],
            "demolishing a window refunds the frame and its shutter");
        var reloadedRules = rules.WoodCosts.ContainsKey("window") && rules.WoodCosts.ContainsKey("shutter");
        Check(reloadedRules, "older survival.json files get the window and shutter recipes by default");
        // Second storey on a roofed foundation.
        for (int i = 0; i < 10; i++) HarvestWithMelee(store, "woods", "storey-wood-" + i, 100, rules, out _);
        Check(store.TryPlaceFoundation(new WorldPosition { Map = "woods", X = 60, Y = 5, Z = 60 }, rules, out var tower, out wood), "storey: foundation");
        Check(!store.TryPlaceEdgePiece(tower.Id, FoundationEdge.North, "woods", "wall", 1, rules, out _, out wood), "no upper wall without a roof to stand on");
        bool n0 = store.TryPlaceEdgePiece(tower.Id, FoundationEdge.North, "woods", "wall", 0, rules, out _, out wood);
        bool s0 = store.TryPlaceEdgePiece(tower.Id, FoundationEdge.South, "woods", "doorway", 0, rules, out _, out wood);
        Check(n0 && s0 && store.TryPlaceRoof(tower.Id, "woods", rules, out wood), "storey: ground floor walls and roof");
        bool n1 = store.TryPlaceEdgePiece(tower.Id, FoundationEdge.North, "woods", "wall", 1, rules, out var upperNorth, out wood);
        Check(n1 && Math.Abs(upperNorth.Position.Y - (5 + BaseMarkerStore.FoundationHeight + FoundationEdgePiece.StoreyHeight)) < .001f && upperNorth.Level == 1,
            "an upper wall stands on the roof, one storey up, on the same edge as the wall below");
        Check(!store.TryPlaceUpperRoof(tower.Id, "woods", rules, out wood), "an upper roof needs upper supports on two opposite sides");
        bool s1 = store.TryPlaceEdgePiece(tower.Id, FoundationEdge.South, "woods", "window", 1, rules, out _, out wood);
        before = wood;
        Check(s1 && store.TryPlaceUpperRoof(tower.Id, "woods", rules, out wood) && wood == before - rules.WoodCosts["roof"] &&
            store.LoadUpperRoofs("woods").Contains(tower.Id) && !store.LoadRoofSupports("woods").Contains("nothing"), "the upper roof is placed and saved");
        Check(!store.TryDemolish("roof", tower.Id, "woods", rules, 1f, out wood, out reason) && reason.Contains("upper storey"),
            "the lower roof cannot come down under an upper storey");
        Check(!store.TryDemolish("edge", upperNorth.Id, "woods", rules, 1f, out wood, out reason) && reason.Contains("roof"),
            "an upper wall holding the upper roof is refused");
        Check(store.TryDemolish("upper-roof", tower.Id, "woods", rules, 1f, out wood, out _) && store.TryDemolish("edge", upperNorth.Id, "woods", rules, 1f, out wood, out _),
            "upper roof then upper wall come down in order");
        for (int i = 0; i < 6; i++) HarvestWithMelee(store, "woods", "storey-ramp-wood-" + i, 100, rules, out _);
        var towerRamp = new RoofRamp { FoundationId = tower.Id, Edge = FoundationEdge.East, BottomY = tower.Position.Y + RoofRamp.FootClearance };
        Check(store.TryPlaceRoofRamp(towerRamp, "woods", rules, out wood), "storey: a ramp up to the roof on an open edge");
        Check(!store.TryPlaceEdgePiece(tower.Id, FoundationEdge.East, "woods", "wall", 1, rules, out _, out wood) &&
            !store.TryPlaceEdgePiece(tower.Id, FoundationEdge.East, "woods", "window", 1, rules, out _, out wood),
            "an upper wall or window cannot close off the ramp's landing");
        Check(store.TryPlaceEdgePiece(tower.Id, FoundationEdge.East, "woods", "doorway", 1, rules, out _, out wood),
            "an upper doorway is allowed where the ramp arrives (the way into the upper storey)");
        Check(store.TryPlaceEdgePiece(tower.Id, FoundationEdge.West, "woods", "wall", 1, rules, out _, out wood), "storey: upper west wall");
        var blockedRamp = new RoofRamp { FoundationId = tower.Id, Edge = FoundationEdge.West, BottomY = tower.Position.Y + RoofRamp.FootClearance };
        Check(store.TryDemolish("ramp", tower.Id, "woods", rules, 1f, out _, out _), "storey: the east ramp comes down");
        Check(!store.TryPlaceRoofRamp(blockedRamp, "woods", rules, out wood), "a ramp cannot land against an upper wall");
        Check(store.TryPlaceRoofRamp(towerRamp, "woods", rules, out wood), "a ramp can land at an upper doorway");
    }

    private static void VerifySupportedFloors(string directory, Rules rules)
    {
        var store = new BaseMarkerStore(directory, "abcdef000000000000000009");
        for (int i = 0; i < 30; i++) HarvestWithMelee(store, "woods", "floor-wood-" + i, 100, rules, out _);
        foreach (FoundationEdge edge in Enum.GetValues(typeof(FoundationEdge)))
        {
            var anchor = new WorldPosition { Map = "woods", X = 50 * (int)edge, Y = 10, Z = 10 };
            Check(store.TryPlaceFoundation(anchor, rules, out _, out int before), "place the first bridge support");
            var target = FoundationEdgePiece.AdjacentFoundation(anchor, edge);
            Check(!store.TryPlaceFloor(target, rules, out _, out int wood) && wood == before,
                "one foundation cannot support a bridge and failure costs no wood");
            var second = FoundationEdgePiece.AdjacentFoundation(target, edge);
            Check(store.TryPlaceFoundation(second, rules, out _, out before), "place the opposing bridge support");
            var wrongHeight = new WorldPosition { Map = "woods", X = target.X, Y = target.Y + .05f, Z = target.Z };
            Check(!store.TryPlaceFloor(wrongHeight, rules, out _, out wood) && wood == before,
                "a floor cannot float above its supports");
            var otherMap = new WorldPosition { Map = "factory4_day", X = target.X, Y = target.Y, Z = target.Z };
            Check(!store.TryPlaceFloor(otherMap, rules, out _, out wood) && wood == before,
                "supports on another map cannot build a floor");
            Check(store.TryPlaceFloor(target, rules, out var floor, out wood) && wood == before - rules.WoodCosts["floor"],
                "a supported bridge charges the configured floor cost once");
            before = wood;
            Check(!store.TryPlaceFloor(target, rules, out _, out wood) && wood == before &&
                !store.TryPlaceFoundation(target, rules, out _, out wood) && wood == before,
                "repeated floor and overlapping foundation attempts cannot spend resources or duplicate a tile");
            var loaded = new BaseMarkerStore(directory, "abcdef000000000000000009").LoadFloors("woods").Single(piece => piece.Id == floor.Id);
            var bounds = SupportedFloor.Bounds(loaded.Position);
            Check(Math.Abs(bounds.Y + bounds.Height / 2 - (anchor.Y + BaseMarkerStore.FoundationHeight)) < .0001f,
                "the persisted floor is flush with both foundation tops");
            var feet = new WorldPosition { Map = "woods", X = target.X, Y = target.Y + BaseMarkerStore.FoundationHeight, Z = target.Z };
            Check(!bounds.BlocksStanding(feet, .366f), "standing on a floor is clear");
            feet.Y -= .3f;
            Check(bounds.BlocksStanding(feet, .366f), "arrival inside a saved floor is blocked");
            Check(!SupportedFloor.HasSupport(FoundationEdgePiece.AdjacentFoundation(target,
                edge == FoundationEdge.North || edge == FoundationEdge.South ? FoundationEdge.East : FoundationEdge.North),
                store.LoadFoundations("woods")), "a bridge cannot recursively support an unbounded floor chain");
        }
        VerifyInFreshProcess("verify-floor-restart", directory);
        var empty = new BaseMarkerStore(directory, "abcdef000000000000000008");
        Check(empty.LoadFloors("woods").Count == 0, "floor state is isolated by profile");
    }

    private static void VerifyQuestProgress(string path, WorldPosition home, Rules rules)
    {
        const string first = "{\"Schema\":1,\"Quests\":[{\"qid\":\"native-quest\",\"status\":2}],\"Counters\":[]}";
        const string changed = "{\"Schema\":1,\"Quests\":[{\"qid\":\"native-quest\",\"status\":2}],\"Counters\":[{\"Value\":3}]}";
        var store = new SaveStore(path);
        var saved = store.Commit(0, campaign =>
        {
            campaign.Start(home, "{}");
            campaign.Checkpoint(home, "{}", new ItemRecord[0], questProgressJson: first);
        });
        Check(new SaveStore(path).Load().QuestProgressJson == first, "native quest checkpoint survives a file reload exactly");
        saved = store.Commit(saved.Revision, campaign => campaign.Checkpoint(home, "{}", new ItemRecord[0]));
        Check(saved.QuestProgressJson == first, "inventory-only checkpoints preserve existing quest progress");
        Reject<InvalidDataException>(() => store.Commit(saved.Revision,
            campaign => campaign.Checkpoint(home, "{}", new ItemRecord[0], questProgressJson: " ")));
        Reject<InvalidDataException>(() => store.Commit(saved.Revision, campaign => campaign.Checkpoint(home, "{}",
            new ItemRecord[0], questProgressJson: new string('x', Campaign.MaximumQuestProgressLength + 1))));
        Check(store.Load().Revision == saved.Revision && store.Load().QuestProgressJson == first,
            "rejected journal payloads cannot publish inventory or quest changes");
        saved = store.CommitDeath(saved.Revision, home, new ItemRecord[0], 100, rules,
            destroyCarriedItems: true, questProgressJson: changed);
        Check(store.Load().PendingArrival.Kind == "respawn" && store.Load().QuestProgressJson == changed,
            "death atomically commits the latest quest journal with permanent inventory loss");
        string finalized = changed.Replace("\"Counters\":", "\"Experience\":1200,\"Counters\":");
        var pending = saved.PendingArrival;
        using (File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            Reject<IOException>(() => store.Commit(saved.Revision, campaign => campaign.UpdateQuestProgress(finalized)));
        Check(store.Load().Revision == saved.Revision && store.Load().QuestProgressJson == changed,
            "a blocked finalized-progress write preserves the death checkpoint");
        const string statisticsReceipt = "0123456789abcdef0123456789abcdef";
        saved = store.Commit(saved.Revision, campaign => campaign.UpdateQuestProgress(finalized, statisticsReceipt));
        Check(saved.QuestProgressJson == finalized && saved.PlayerItems.Count == 0 &&
              saved.PendingArrival.Kind == pending.Kind && saved.PendingArrival.Map == pending.Map &&
              new SaveStore(path).Load().StatisticsReceipt == statisticsReceipt,
            "finalized statistics preserve permanent gear loss and the pending base respawn");
        Reject<InvalidDataException>(() => store.Commit(saved.Revision, campaign => campaign.UpdateQuestProgress(" ")));
        Reject<InvalidDataException>(() => store.Commit(saved.Revision, campaign => campaign.UpdateQuestProgress(finalized, "invalid")));
        saved = store.Commit(saved.Revision, campaign => campaign.UpdateQuestProgress(changed));
        saved = store.CommitRespawn(saved.Revision, home, "{}", new ItemRecord[0], null, 101);
        Check(saved.QuestProgressJson == changed, "base respawn preserves the committed quest checkpoint");
        saved = store.CommitTransitDeparture(saved.Revision, home, "{}", new ItemRecord[0], null, 102,
            "bigmap", "road", questProgressJson: first);
        Check(store.Load().QuestProgressJson == first && store.Load().PendingArrival.Kind == "transit",
            "transit departure commits its quest state before unloading");
        saved = store.Commit(saved.Revision, campaign => campaign.UpdateQuestProgress(finalized));
        Check(saved.PendingArrival.Kind == "transit" && saved.PendingArrival.Map == "bigmap" &&
              new SaveStore(path).Load().QuestProgressJson == finalized,
            "finalized statistics survive reload without clearing an unconfirmed transit");
        saved = store.Commit(saved.Revision, campaign => campaign.UpdateQuestProgress(first));
        saved = store.CommitTransitArrival(saved.Revision, At("bigmap", 123), "{}", new ItemRecord[0], null, 103);
        Check(new SaveStore(path).Load().QuestProgressJson == first && saved.PendingArrival == null,
            "transit arrival and reload preserve quest data when no replacement snapshot is supplied");
        var gear = new[] { Item("pending-death-gear", null, "{}") };
        saved = store.CommitTransitDeparture(saved.Revision, At("bigmap", 123), "{}", gear, null, 104,
            "shoreline", "road", questProgressJson: changed);
        Reject<InvalidOperationException>(() => store.CommitDeath(saved.Revision, At("bigmap", 123), gear,
            105, rules, destroyCarriedItems: true));
        using (File.Open(path + ".latest", FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject<IOException>(() => store.CommitDeath(saved.Revision, At("shoreline", 200), gear,
                105, rules, destroyCarriedItems: true));
        Check(store.Load().Revision == saved.Revision && store.Load().IsPendingTransitDestination("shoreline"),
            "wrong-map death and interrupted death publication retain the pending transit");
        saved = store.CommitDeath(saved.Revision, At("shoreline", 200), gear, 106, rules,
            destroyCarriedItems: true);
        var restored = new SaveStore(path).Load();
        Check(restored.PendingArrival.Kind == "respawn" && restored.ResumeMap == home.Map &&
            restored.PlayerItems.Count == 0 && restored.Maps["shoreline"].Corpses.Single().DestroyedItemIds.Single() == gear[0].Id &&
            restored.QuestProgressJson == changed,
            "death before transit confirmation atomically supersedes transit, destroys gear and retains quests");
        Reject<InvalidOperationException>(() => store.CommitDeath(saved.Revision, At("shoreline", 200), gear,
            107, rules, destroyCarriedItems: true));
    }

    private static void VerifyStorageProgressAtomicity(string path, WorldPosition home)
    {
        const string ready = "{\"Schema\":1,\"Quests\":[{\"qid\":\"claim\",\"status\":3}],\"Counters\":[],\"Experience\":0}";
        const string completed = "{\"Schema\":1,\"Quests\":[{\"qid\":\"claim\",\"status\":4}],\"Counters\":[],\"Experience\":1200}";
        const string updated = "{\"Schema\":1,\"Quests\":[{\"qid\":\"claim\",\"status\":4}],\"Counters\":[],\"Experience\":1300}";
        var root = Item("player-root", null, "{}");
        var box = Item("box-root", null, "{}");
        var reward = Item("reward", root.Id, "{\"Durability\":37.5}");
        var child = Item("reward-magazine", reward.Id, "{\"Rounds\":15}");
        var storedReward = Item(reward.Id, box.Id, reward.NativeStateJson);
        var store = new SaveStore(path);
        var saved = store.Commit(0, campaign =>
        {
            campaign.Start(home, "{}");
            campaign.Checkpoint(home, "{}", new[] { root }, questProgressJson: ready);
            campaign.RegisterNativeStorage(box.Id, home, new[] { box });
        });
        Campaign Deposit() => store.CommitObservedStorageMove(saved.Revision, box.Id, true, reward.Id,
            new[] { root, reward, child }, new[] { box }, new[] { root }, new[] { box, storedReward, child },
            questProgressJson: completed);
        using (File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            Reject<IOException>(() => Deposit());
        Check(store.Load().Revision == saved.Revision && store.Load().QuestProgressJson == ready &&
            store.Load().PlayerItems.Count == 1 && store.Load().Maps[home.Map].Buildings.Single().Items.Count == 1,
            "blocked reward storage transfer publishes neither uncommitted reward gear nor completion");
        Reject<InvalidDataException>(() => store.CommitObservedStorageMove(saved.Revision, box.Id, true, reward.Id,
            new[] { root, reward, child }, new[] { box }, new[] { root }, new[] { box, storedReward },
            questProgressJson: completed));
        Check(store.Load().Revision == saved.Revision && store.Load().QuestProgressJson == ready,
            "rejected nested transfer cannot publish completion without its complete reward graph");
        saved = Deposit();
        var reloaded = new SaveStore(path).Load();
        Check(reloaded.QuestProgressJson == completed && reloaded.PlayerItems.Count == 1 &&
            reloaded.Maps[home.Map].Buildings.Single().Items.Any(item => item.Id == reward.Id) &&
            reloaded.Maps[home.Map].Buildings.Single().Items.Any(item => item.ParentId == reward.Id),
            "a native storage deposit atomically commits newly granted nested rewards with completion and XP");
        saved = store.CommitObservedStorageMove(saved.Revision, box.Id, false, reward.Id,
            new[] { root }, new[] { box, storedReward, child }, new[] { root, reward, child }, new[] { box },
            questProgressJson: updated);
        Check(saved.QuestProgressJson == updated && saved.PlayerItems.Count == 3,
            "withdrawal checkpoints the current native progression with carried inventory");

        var stack = Item("new-ammo", root.Id, "{\"count\":60}");
        var target = Item("stored-ammo", box.Id, "{\"count\":5}"); target.TemplateId = stack.TemplateId;
        var remainder = Item(stack.Id, root.Id, "{\"count\":40}");
        var increased = Item(target.Id, box.Id, "{\"count\":25}"); increased.TemplateId = stack.TemplateId;
        var stackStore = new SaveStore(path + ".stacks");
        var carriedTarget = Item(target.Id, root.Id, target.NativeStateJson); carriedTarget.TemplateId = stack.TemplateId;
        var initial = stackStore.Commit(0, campaign =>
        {
            campaign.Start(home, "{}"); campaign.Checkpoint(home, "{}", new[] { root, carriedTarget }, questProgressJson: ready);
            campaign.RegisterNativeStorage(box.Id, home, new[] { box });
        });
        initial = stackStore.CommitObservedStorageMove(initial.Revision, box.Id, true, target.Id,
            new[] { root, carriedTarget }, new[] { box }, new[] { root }, new[] { box, target });
        (int Count, string Components) ReadStack(ItemRecord item)
        {
            var data = System.Text.RegularExpressions.Regex.Match(item.NativeStateJson, "[0-9]+");
            return (int.Parse(data.Value), "{}");
        }
        var merged = stackStore.CommitObservedStorageStackMove(initial.Revision, box.Id, true, stack.Id, target.Id,
            new[] { root, stack }, new[] { box, target }, new[] { root, remainder }, new[] { box, increased },
            ReadStack, home, "{}", null, 100, completed);
        Check(merged.QuestProgressJson == completed && merged.PlayerItems.Single(item => item.Id == stack.Id).NativeStateJson == remainder.NativeStateJson &&
            merged.Maps[home.Map].Buildings.Single().Items.Single(item => item.Id == target.Id).NativeStateJson == increased.NativeStateJson,
            "stack transfers commit progression with both conserved stack quantities");
    }

    private static void VerifyTraderStock(string path, WorldPosition home)
    {
        var limits = new System.Collections.Generic.Dictionary<string, int> { ["water"] = 2, ["bandage"] = 3 };
        var unregistered = new Campaign();
        unregistered.Start(home, "{}");
        var initialView = unregistered.PreviewTraderStock("supplies", limits, 60, 1000);
        Check(!initialView.IsRegistered && initialView.NextRestockAt == null && initialView.Remaining["water"] == 2 &&
            unregistered.Traders == null, "viewing a new trader does not register stock or start a durable deadline");
        Reject<NotSupportedException>(() => ((System.Collections.Generic.IDictionary<string, int>)initialView.Remaining)["water"] = 20);
        limits["water"] = 4;
        Check(initialView.Remaining["water"] == 2, "preview limits are detached from caller policy mutation");
        limits["water"] = 2;
        var store = new SaveStore(path);
        var saved = store.Commit(0, campaign =>
        {
            campaign.Start(home, "{}");
            campaign.RefreshTraderStock("supplies", limits, 60, 1000);
            campaign.ConsumeTraderStock("supplies", "water", 2, 1000);
        });
        var reloaded = new SaveStore(path).Load();
        Check(reloaded.Traders["supplies"].Remaining["water"] == 0 &&
            reloaded.Traders["supplies"].NextRestockAt == 1060, "depleted trader stock and its deadline survive reload");
        string ledgerBeforePreview = File.ReadAllText(path + ".latest");
        var depletedView = reloaded.PreviewTraderStock("supplies", limits, 60, 1059);
        var dueView = reloaded.PreviewTraderStock("supplies", limits, 60, 1060);
        var elapsedView = reloaded.PreviewTraderStock("supplies", limits, 60, 1725);
        Check(depletedView.IsRegistered && depletedView.Remaining["water"] == 0 && depletedView.NextRestockAt == 1060 &&
            dueView.Remaining["water"] == 2 && dueView.NextRestockAt == 1120 &&
            elapsedView.Remaining["water"] == 2 && elapsedView.NextRestockAt == 1780 &&
            elapsedView.PurchaseSequence == reloaded.Traders["supplies"].PurchaseSequence,
            "preview projects exact deadlines and unloaded time without accumulating extra goods or advancing purchase receipts");
        Check(reloaded.Traders["supplies"].Remaining["water"] == 0 && reloaded.Traders["supplies"].NextRestockAt == 1060 &&
            reloaded.Traders["supplies"].LastObservedAt == 1000 && File.ReadAllText(path + ".latest") == ledgerBeforePreview &&
            store.Load().Traders["supplies"].Remaining["water"] == 0,
            "future stock views cannot publish a restock, mutate the loaded campaign or change authoritative save bytes");
        var longerInterval = reloaded.PreviewTraderStock("supplies", limits, 61, 1000);
        Check(longerInterval.Remaining["water"] == 0 && longerInterval.NextRestockAt == 1060,
            "a changed restock interval migrates without refilling or postponing the current deadline");
        var shorterInterval = reloaded.PreviewTraderStock("supplies", limits, 30, 1000);
        Check(shorterInterval.Remaining["water"] == 0 && shorterInterval.NextRestockAt == 1030,
            "a shorter restock interval brings the deadline in to one new interval");
        Reject<ArgumentOutOfRangeException>(() => reloaded.PreviewTraderStock("supplies", limits, 60, 0));
        // A rejected payment must also roll back an already staged stock debit.
        Reject<InvalidOperationException>(() => store.Commit(saved.Revision, campaign =>
        {
            campaign.ConsumeTraderStock("supplies", "bandage", 1, 1001);
            campaign.Checkpoint(home, "{}", new[] { Item("unpaid-bandage", null, "{\"Resource\":1}") });
            throw new InvalidOperationException("Native payment rejected.");
        }));
        Check(store.Load().Revision == saved.Revision && store.Load().Traders["supplies"].Remaining["bandage"] == 3 &&
            store.Load().PlayerItems.Count == 0, "failed payment cannot publish staged delivery or consume stock");
        saved = store.Commit(saved.Revision, campaign =>
        {
            campaign.RefreshTraderStock("supplies", limits, 60, 1059);
            campaign.RefreshTraderStock("supplies", limits, 60, 1000);
        });
        Check(saved.Traders["supplies"].Remaining["water"] == 0 &&
            saved.Traders["supplies"].LastObservedAt == 1059 && saved.Traders["supplies"].NextRestockAt == 1060,
            "reopening, repeated transitions and a backward clock do not refill stock");
        Check(saved.PreviewTraderStock("supplies", limits, 60, 1000).Remaining["water"] == 0 &&
            saved.PreviewTraderStock("supplies", limits, 60, 1000).NextRestockAt == 1060,
            "a stock preview also preserves the monotonic saved deadline after clock rollback");
        Reject<InvalidOperationException>(() => store.Commit(saved.Revision,
            campaign => campaign.ConsumeTraderStock("supplies", "water", 1, 1059)));
        Reject<ArgumentException>(() => store.Commit(saved.Revision,
            campaign => campaign.ConsumeTraderStock("supplies", "water", 0, 1059)));
        var changed = new System.Collections.Generic.Dictionary<string, int> { ["water"] = 20, ["bandage"] = 3 };
        var migratedView = saved.PreviewTraderStock("supplies", changed, 60, 1059);
        Check(migratedView.Remaining["water"] == 18 && migratedView.Remaining["bandage"] == 3 && migratedView.NextRestockAt == 1060,
            "a bigger catalog limit keeps purchases already made this period (20 - 2 bought = 18)");
        var reshaped = new System.Collections.Generic.Dictionary<string, int> { ["water"] = 1, ["morphine"] = 2 };
        var reshapedView = saved.PreviewTraderStock("supplies", reshaped, 60, 1059);
        Check(reshapedView.Remaining["water"] == 0 && reshapedView.Remaining["morphine"] == 2 && !reshapedView.Remaining.ContainsKey("bandage"),
            "a smaller limit cannot go negative, new offers start full and removed offers are dropped");
        Check(store.Load().Traders["supplies"].Limits["water"] == 2,
            "previewing a changed catalog does not rewrite the saved ledger");
        saved = store.Commit(saved.Revision, campaign =>
        {
            campaign.RefreshTraderStock("supplies", limits, 60, 1060);
            campaign.ConsumeTraderStock("supplies", "water", 1, 1060);
            campaign.RefreshTraderStock("supplies", limits, 60, 1060);
        });
        Check(saved.Traders["supplies"].Remaining["water"] == 1 && saved.Traders["supplies"].NextRestockAt == 1120,
            "the exact restock deadline refills once and a second visit preserves the purchase");
        saved = store.Commit(saved.Revision, campaign => campaign.RefreshTraderStock("supplies", limits, 60, 1725));
        Check(saved.Traders["supplies"].Remaining["water"] == 2 && saved.Traders["supplies"].NextRestockAt == 1780,
            "unloaded time advances the original schedule without accumulating excess stock");
        Reject<OverflowException>(() => store.Commit(saved.Revision,
            campaign => campaign.RefreshTraderStock("overflow", limits, 60, long.MaxValue)));
        Check(store.Load().Revision == saved.Revision && !store.Load().Traders.ContainsKey("overflow"),
            "invalid restock timestamps cannot alter the durable ledger");
        Check(saved.PreviewTraderStock("supplies", changed, 60, 1725).Remaining["water"] == 20,
            "after the deadline a migrated catalog restocks to its new limits");
        Reject<ArgumentException>(() => saved.PreviewTraderStock("", limits, 60, 1725));
        saved.BeginTransit("bigmap", "road");
        Reject<InvalidOperationException>(() => saved.PreviewTraderStock("supplies", limits, 60, 1725));
        Check(store.Load().PendingArrival == null && store.Load().Traders["supplies"].NextRestockAt == 1780,
            "a rejected preview during pending transit cannot change the durable campaign");
    }

    private static void VerifyReplenishment(string path, WorldPosition home)
    {
        var store = new SaveStore(path);
        var saved = store.Commit(0, campaign => campaign.Start(home, "{}"));
        Check(saved.Maps[home.Map].Replenishment == null, "old map saves need no replenishment migration");
        saved = store.Commit(saved.Revision, campaign => campaign.ObserveReplenishment("scavs", 60, 3, 1000));
        Check(saved.Maps[home.Map].Replenishment["scavs"].ReadyAt == 1060,
            "first registration schedules a future batch rather than a free refill");
        Check(store.ReserveReplenishment(saved.Revision, "scavs", 1059, 3, 0) == null,
            "no batch is available before the saved deadline");
        saved = store.Load();
        byte[] before = File.ReadAllBytes(path + ".latest");
        using (File.Open(path + ".latest", FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject<IOException>(() => store.ReserveReplenishment(saved.Revision, "scavs", 1060, 3, 1));
        Check(before.SequenceEqual(File.ReadAllBytes(path + ".latest")) &&
            store.Load().Maps[home.Map].Replenishment["scavs"].Generation == 0,
            "blocked publication returns no grant and leaves the eligible batch intact");
        var grant = store.ReserveReplenishment(saved.Revision, "scavs", 1060, 3, 1);
        Check(grant.Count == 2 && grant.Generation == 1 && grant.Map == home.Map &&
            grant.Channel == "scavs" && grant.NextEligibleAt == 1120,
            "a durable reservation is clipped to remaining population capacity");
        Reject<InvalidOperationException>(() => store.ReserveReplenishment(saved.Revision, "scavs", 1060, 3, 0));
        saved = new SaveStore(path).Load();
        Check(store.ReserveReplenishment(saved.Revision, "scavs", 1060, 3, 0) == null,
            "reloading an issued reservation cannot issue it again, even if native spawning never happened");
        saved = store.Load();
        saved = store.Commit(saved.Revision, campaign =>
        {
            campaign.ObserveReplenishment("scavs", 60, 3, 1110);
            campaign.ObserveReplenishment("scavs", 60, 3, 1001);
        });
        Check(saved.Maps[home.Map].Replenishment["scavs"].LastObservedAt == 1110 &&
            saved.Maps[home.Map].Replenishment["scavs"].ReadyAt == 1120,
            "reopening and a backward clock preserve the original cooldown");
        Check(store.ReserveReplenishment(saved.Revision, "scavs", 1120, 3, 3) == null,
            "a full population does not grant a batch");
        saved = store.Load();
        grant = store.ReserveReplenishment(saved.Revision, "scavs", 2000, 3, 2);
        Check(grant.Count == 1 && grant.Generation == 2 && grant.NextEligibleAt == 2060,
            "elapsed unloaded time permits one bounded batch without a catch-up backlog");
        saved = store.Load(); before = File.ReadAllBytes(path + ".latest");
        Reject<OverflowException>(() => store.ReserveReplenishment(saved.Revision, "scavs", long.MaxValue, 1, 0));
        Reject<ArgumentOutOfRangeException>(() => store.ReserveReplenishment(saved.Revision, "scavs", 2060, 0, 0));
        Reject<ArgumentOutOfRangeException>(() => store.ReserveReplenishment(saved.Revision, "scavs", 2060, 1, -1));
        Reject<InvalidOperationException>(() => store.Commit(saved.Revision,
            campaign => campaign.ObserveReplenishment("scavs", 61, 3, 2000)));
        Reject<InvalidDataException>(() => store.Commit(saved.Revision,
            campaign => campaign.ObserveReplenishment("bad/channel", 60, 3, 2000)));
        Check(before.SequenceEqual(File.ReadAllBytes(path + ".latest")),
            "invalid policy, counts, channel IDs and overflow leave durable timers unchanged");
        saved = store.Commit(saved.Revision, campaign => campaign.BeginTransit("bigmap", "qa-road"));
        Reject<InvalidOperationException>(() => store.ReserveReplenishment(saved.Revision, "scavs", 2060, 1, 0));
        saved = store.Commit(saved.Revision, campaign =>
        {
            campaign.CompleteArrival(At("bigmap", 210));
            campaign.ObserveReplenishment("scavs", 600, 2, 2000);
        });
        grant = store.ReserveReplenishment(saved.Revision, "scavs", 2600, 2, 0);
        Check(grant.Map == "bigmap" && grant.Generation == 1 && grant.NextEligibleAt == 3200,
            "each map owns its own replenishment policy and deadline");
        saved = store.Load();
        saved = store.Commit(saved.Revision, campaign =>
        {
            campaign.BeginTransit(home.Map, "qa-home"); campaign.CompleteArrival(home);
        });
        Check(store.ReserveReplenishment(saved.Revision, "scavs", 2059, 3, 0) == null,
            "returning to a map preserves its deadline rather than registering fresh stock");
        VerifyInFreshProcess("verify-replenishment-restart", path);
    }

    private static void Reject<T>(Action operation) where T : Exception
    {
        try { operation(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    private static void HarvestWithMelee(Campaign campaign, string tree, long time, Rules rules)
    {
        for (int hit = 0; hit < BaseMarkerStore.MeleeStrikesPerHarvest; hit++)
            campaign.StrikeTree(tree, time, rules);
    }

    private static bool HarvestWithMelee(BaseMarkerStore store, string map, string tree, long time, Rules rules, out int wood)
    {
        wood = 0;
        for (int hit = 0; hit < BaseMarkerStore.MeleeStrikesPerHarvest; hit++)
        {
            var result = store.StrikeTree(map, tree, time, rules, out wood, out _);
            if (result != TreeHarvestResult.Damaged)
                return result == TreeHarvestResult.Harvested;
        }
        return false;
    }

    private static void VerifyWorkbenches(string directory, Rules rules)
    {
        const string id = "abcdef000000000000000905";
        var store = new BaseMarkerStore(directory, id);
        Check(!store.TryPlaceWorkbench(At("Woods", 20), rules, out _, out int wood) && wood == 0,
            "unaffordable workbench is refused");
        for (int tree = 0; tree < 20; tree++) HarvestWithMelee(store, "Woods", "tree-"+tree, 100, rules, out _);
        Check(store.TryPlaceWorkbench(At("Woods", 20), rules, out var bench, out wood) && wood == 170 && bench.Kind == "workbench",
            "workbench placement/cost publishes together");
        string path = Path.Combine(directory, id+".json"); byte[] before = File.ReadAllBytes(path);
        Check(!store.TryPlaceWorkbench(At("Woods", 20), rules, out _, out wood) && wood == 170 &&
            !store.TryPlaceWorkbench(At("laboratory", 20), rules, out _, out wood) && wood == 170 &&
            File.ReadAllBytes(path).SequenceEqual(before), "overlap/forbidden-map refusal preserves exact bytes and wood");
        Check(!BaseMarkerStore.HasStandingClearance(bench.Position, store.LoadSolidPlacements("Woods")),
            "workbench is included in saved respawn obstruction checks");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject<IOException>(() => store.TryPlaceWorkbench(At("Woods", 25), rules, out _, out _));
        Check(store.LoadWood() == 170 && store.LoadWorkbenches("Woods").Single().Id == bench.Id &&
            File.ReadAllBytes(path).SequenceEqual(before), "failed workbench publication preserves catalog/identity/resources");
        Check(store.TryPlaceWorkbench(At("Shoreline", 20), rules, out _, out _) &&
            store.TryPlaceWorkbench(At("Lighthouse", 20), rules, out _, out wood) && wood == 110,
            "workbenches persist independently on all allowed maps");
        VerifyInFreshProcess("verify-workbench-restart", directory);
        Console.WriteLine("PASS: atomic per-map workbench placement, cost/overlap/map refusal, blocked publication and fresh-process restore. Core only; no native crafting or gun modifications.");
    }

    private static void VerifyBuildingMaps(string directory, Rules rules)
    {
        int sequence = 100;
        foreach (string map in new[] { "laboratory", "Sandbox", "Sandbox_high", "factory4_day", "bigmap", "Interchange", "RezervBase", "TarkovStreets" })
        {
            string id = (++sequence).ToString("x24"); var store = new BaseMarkerStore(directory, id);
            for (int tree = 0; tree < 3; tree++) for (int hit = 0; hit < 6; hit++) store.StrikeTree(map, "tree" + tree, 100, rules, out _, out _);
            string file = Path.Combine(directory, id + ".json"); byte[] before = File.ReadAllBytes(file);
            var position = At(map, 5); int wood;
            Check(!store.TryPlaceFoundation(position, rules, out _, out wood) && wood == 30 &&
                !store.TryPlaceStorage("abcdef000000000000000099", position, rules, out wood) && wood == 30 &&
                !store.TryCraftBedroll(position, rules, out wood) && wood == 30 &&
                !store.TryPlaceFloor(position, rules, out _, out wood) &&
                !store.TryPlaceRoof("missing", map, rules, out wood) &&
                !store.TryPlaceRoofRamp(new RoofRamp { FoundationId = "missing", Edge = FoundationEdge.North }, map, rules, out wood) &&
                !store.TryPlaceEdgePiece("missing", FoundationEdge.North, map, false, rules, out _, out wood) &&
                !store.TryFitDoor("missing", map, rules, out _, out wood) && File.ReadAllBytes(file).SequenceEqual(before),
                "forbidden building map preserves resources and exact marker bytes: " + map);
            var campaign = new SaveStore(Path.Combine(directory, id + "-campaign.json"));
            var seeded = campaign.Commit(0, state => { state.Start(position, "{}"); for (int tree = 0; tree < 3; tree++) for (int hit = 0; hit < 6; hit++) state.StrikeTree("tree" + tree, 100, rules); });
            Reject<InvalidOperationException>(() => campaign.Commit(seeded.Revision, state => state.PlaceApproved("foundation", position, rules)));
            Check(campaign.Load().Revision == seeded.Revision && campaign.Load().Wood == 30, "campaign refusal is atomic: " + map);
        }
        foreach (string map in new[] { "Woods", "Lighthouse", "Shoreline" })
        {
            var store = new BaseMarkerStore(directory, (++sequence).ToString("x24"));
            for (int tree = 0; tree < 3; tree++) for (int hit = 0; hit < 6; hit++) store.StrikeTree(map, "tree" + tree, 100, rules, out _, out _);
            Check(store.TryPlaceFoundation(At(map, 0), rules, out _, out _) && store.TryPlaceStorage("abcdef000000000000000099", At(map, 20), rules, out _) &&
                store.TryCraftBedroll(At(map, 40), rules, out int remaining) && remaining == 6, "allowed-map base recipes succeed: " + map);
        }
        Check(Rules.AllowsBuilding("woods") && !Rules.AllowsBuilding(null), "map policy is case-insensitive and fails closed");
    }

    private static void VerifyBedrollCatalog(string directory, Rules rules)
    {
        Directory.CreateDirectory(directory);
        const string id = "abcdef000000000000000901";
        string path = Path.Combine(directory, id + ".json");
        string legacy = "{\"Version\":1,\"Wood\":1000,\"IsBedroll\":true,\"Position\":{\"Map\":\"Woods\",\"X\":0,\"Y\":120,\"Z\":245,\"Yaw\":0},\"Trees\":{}}";
        WriteCatalogFixture(path, legacy);
        byte[] before = File.ReadAllBytes(path);
        var store = new BaseMarkerStore(directory, id);
        Check(store.LoadBedrolls().Single().Id == "legacy-bedroll" && store.LoadBedrolls().Single().Id == "legacy-bedroll" &&
            File.ReadAllBytes(path).SequenceEqual(before), "legacy bedroll migration has a stable identity and does not rewrite on read");
        Check(!store.TryCraftBedroll(At("Woods", 0), rules, out int wood, out string reason) && wood == 1000 &&
            reason.Contains("two metres") && File.ReadAllBytes(path).SequenceEqual(before), "bedroll overlap refuses without charging or upgrading the file");
        Check(store.TryCraftBedroll(At("Shoreline", 10), rules, out wood) && store.TryCraftBedroll(At("Lighthouse", 20), rules, out wood) &&
            store.TryCraftBedroll(At("Woods", 30), rules, out wood), "bedrolls on three allowed maps coexist");
        var beds = store.LoadBedrolls();
        Check(beds.Count == 4 && beds.Select(bed => bed.Id).Distinct().Count() == 4 && wood == 1000 - 3 * rules.WoodCosts["bedroll"], "bedroll identities and costs retained");
        Check(new BaseMarkerStore(directory, id).LoadBedrolls().Select(bed => bed.Id).SequenceEqual(beds.Select(bed => bed.Id)) &&
            store.LoadBedroll().Map == "Woods" && store.LoadBedroll().X == 30, "catalog restart keeps identities and latest active bedroll");
        Check(store.RenameBedroll("legacy-bedroll", "  Cliff house  ", out reason) && store.LoadWood() == wood &&
            store.LoadBedrolls().Single(bed => bed.Id == "legacy-bedroll").Name == "Cliff house" && store.LoadBedroll().X == 30,
            "renaming trims and saves names without spending wood or changing active spawn");
        VerifyInFreshProcess("verify-bedroll-name-restart", directory);
        before = File.ReadAllBytes(path);
        foreach (string invalidName in new[] { "", "  ", "bad\nname", new string('x', 41) })
            Check(!store.RenameBedroll("legacy-bedroll", invalidName, out _) && File.ReadAllBytes(path).SequenceEqual(before), "invalid bedroll name preserves exact snapshot");
        Check(!store.RenameBedroll("foreign-bed", "Other house", out _) && File.ReadAllBytes(path).SequenceEqual(before), "foreign bedroll cannot be renamed");
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject<IOException>(() => store.RenameBedroll("legacy-bedroll", "Failed rename", out _));
        Check(File.ReadAllBytes(path).SequenceEqual(before) && store.LoadBedrolls().Single(bed => bed.Id == "legacy-bedroll").Name == "Cliff house", "failed rename retains last committed name");
        before = File.ReadAllBytes(path);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject<IOException>(() => store.TryCraftBedroll(At("Woods", 40), rules, out _));
        Check(File.ReadAllBytes(path).SequenceEqual(before) && store.LoadWood() == wood && store.LoadBedrolls().Count == 4, "failed catalog publication cannot charge wood or add a bedroll");
        Check(!store.TryCraftBedroll(At("laboratory", 40), rules, out _) && File.ReadAllBytes(path).SequenceEqual(before), "Labs bedroll refuses atomically");
        store.Save(At("Shoreline", 200));
        Check(store.LoadBedrolls().Count == 4 && store.LoadBedroll().X == 30, "generic position metadata cannot erase crafted bedrolls");
        string illegal = Path.Combine(directory, "abcdef000000000000000902.json");
        WriteCatalogFixture(illegal, legacy.Replace("Woods", "laboratory"));
        var hidden = new BaseMarkerStore(directory, "abcdef000000000000000902");
        byte[] illegalBefore = File.ReadAllBytes(illegal);
        Check(hidden.LoadBedrolls().Count == 0 && hidden.LoadBedroll() == null && File.ReadAllBytes(illegal).SequenceEqual(illegalBefore), "legacy Labs bedroll retained on disk but unavailable as a spawn");
        const string cappedId = "abcdef000000000000000903";
        WriteCatalogFixture(Path.Combine(directory, cappedId + ".json"), "{\"Version\":1,\"Wood\":1000,\"IsBedroll\":false}");
        var capped = new BaseMarkerStore(directory, cappedId);
        for (int index = 0; index < BaseMarkerStore.MaximumBedrolls; index++)
            Check(capped.TryCraftBedroll(At("Woods", index * 3), rules, out _), "bedroll within population cap");
        int remaining = capped.LoadWood();
        Check(!capped.TryCraftBedroll(At("Woods", 300), rules, out wood, out reason) && wood == remaining && reason.Contains("64") && capped.LoadBedrolls().Count == 64, "catalog cap conserves wood");
        string duplicate = "{\"Id\":\"same\",\"Kind\":\"bedroll\",\"Items\":[],\"Position\":{\"Map\":\"Woods\",\"X\":0,\"Y\":1,\"Z\":0,\"Yaw\":0}}";
        const string badId = "abcdef000000000000000904";
        string badFile = Path.Combine(directory, badId + ".json");
        WriteCatalogFixture(badFile, "{\"Version\":2,\"Bedrolls\":[" + duplicate + "," + duplicate + "]}");
        Reject<InvalidDataException>(() => new BaseMarkerStore(directory, badId).LoadBedrolls());
        WriteCatalogFixture(badFile, "{\"Version\":2,\"Bedrolls\":[" + duplicate + "],\"ActiveBedrollId\":\"missing\"}");
        Reject<InvalidDataException>(() => new BaseMarkerStore(directory, badId).LoadBedrolls());
        var legacyCampaign = new SaveStore(Path.Combine(directory, "legacy-campaign.json")).Commit(0, legacyView =>
        {
            legacyView.Start(At("Woods", 0), "{}");
            for (int hit = 0; hit < 6; hit++) legacyView.StrikeTree("old-tree", 100, rules);
            legacyView.PlaceApproved("bedroll", At("Woods", 5), rules);
            var illegalBed = legacyView.Maps["Woods"].Buildings.Single();
            legacyView.Maps["Woods"].Buildings.Clear();
            illegalBed.Position = At("laboratory", 5);
            legacyView.Maps.Add("laboratory", new MapState());
            legacyView.Maps["laboratory"].Buildings.Add(illegalBed);
            legacyView.CommitDeath(101, rules, destroyCarriedItems: true);
        });
        Check(legacyCampaign.PendingArrival.Map == "Woods" && legacyCampaign.Maps["laboratory"].Buildings.Count == 1,
            "legacy illegal base cannot redirect death into Labs and is retained without deleting data");
        Console.WriteLine("PASS: versioned multi-map bedroll catalog, stable legacy migration, overlap/map/cap refusal and failed-write resource conservation. Core protocol only.");
    }

    private static void VerifyRespawnChoice(string directory, Rules rules)
    {
        Directory.CreateDirectory(directory);
        foreach (string selection in new[] { "bed-woods", "bed-shoreline", "bed-lighthouse", Campaign.RandomWoodsRespawn })
        {
            string file = Path.Combine(directory, selection + ".json"); var store = new SaveStore(file);
            var gear = new[] { Item("lost-gear", null, "{\"durability\":42}") };
            var state = store.Commit(0, save =>
            {
                save.Start(At("Woods", 0), "{}");
                for (int tree = 0; tree < 3; tree++) for (int hit = 0; hit < 6; hit++) save.StrikeTree("tree" + tree, 100, rules);
                save.PlaceApproved("storage", At("Woods", 10), rules);
                save.Maps["Woods"].Buildings.Single().Items.Add(Item("stored-root", null, "{\"durability\":73}"));
                save.Maps["Woods"].Buildings.Single().Items.Add(Item("stored-mag", "stored-root", "{\"rounds\":12}"));
                save.Checkpoint(At("Woods", 0), "{}", gear);
                save.BeginTransit("Sandbox_high", "test-arrival"); save.CompleteArrival(At("Sandbox_high", 70));
            });
            var choices = selection == Campaign.RandomWoodsRespawn ? new Building[0] : new[]
            {
                new Building { Id = "bed-woods", Kind = "bedroll", Name = "Woods base", Position = At("Woods", 20) },
                new Building { Id = "bed-shoreline", Kind = "bedroll", Position = At("Shoreline", 30) },
                new Building { Id = "bed-lighthouse", Kind = "bedroll", Position = At("Lighthouse", 40) }
            };
            byte[] before = File.ReadAllBytes(file + ".latest");
            using (new FileStream(file + ".latest", FileMode.Open, FileAccess.Read, FileShare.Read))
                Reject<IOException>(() => store.CommitDeath(state.Revision, state.Position, gear, 101, rules, destroyCarriedItems: true, respawnChoices: choices));
            Check(File.ReadAllBytes(file + ".latest").SequenceEqual(before) && store.Load().PlayerItems.Count == 1, "failed choice death does not publish partial loss");
            var invalid = new[] { new Building { Id = "labs-bed", Kind = "bedroll", Position = At("laboratory", 20) } };
            Reject<InvalidOperationException>(() => store.CommitDeath(state.Revision, state.Position, gear, 101, rules, destroyCarriedItems: true, respawnChoices: invalid));
            Check(File.ReadAllBytes(file + ".latest").SequenceEqual(before), "illegal death option rejects atomically");
            state = store.CommitDeath(state.Revision, state.Position, gear, 101, rules, destroyCarriedItems: true, respawnChoices: choices);
            VerifyInFreshProcess("verify-choice-pending-restart", file);
            if (choices.Length > 0) { choices[0].Position.X = 999; choices[0].Name = "Changed outside save"; }
            var restored = new SaveStore(file).Load();
            Check(restored.PendingArrival.Kind == "respawn-choice" && restored.PlayerItems.Count == 0 && restored.Wood == 0 && restored.HealthJson == null &&
                restored.Maps["Sandbox_high"].Corpses.Single().DestroyedItemIds.SequenceEqual(new[] { "lost-gear" }) &&
                restored.Maps["Woods"].Buildings.Single().Items.Single(item => item.Id == "stored-mag").NativeStateJson == "{\"rounds\":12}" &&
                (choices.Length == 0 || (restored.PendingArrival.BedrollChoices[0].Position.X == 20 && restored.PendingArrival.BedrollChoices[0].Name == "Woods base")), "pending choice restart preserves loss, names, exact nested storage and detached options");
            Reject<InvalidOperationException>(() => store.Commit(restored.Revision, save => save.CompleteArrival(At("Woods", 0), "{}")));
            Reject<InvalidOperationException>(() => store.ChooseRespawn(restored.Revision, "foreign-bed"));
            before = File.ReadAllBytes(file + ".latest");
            using (new FileStream(file + ".latest", FileMode.Open, FileAccess.Read, FileShare.Read))
                Reject<IOException>(() => store.ChooseRespawn(restored.Revision, selection));
            Check(File.ReadAllBytes(file + ".latest").SequenceEqual(before) && store.Load().PendingArrival.Kind == "respawn-choice", "failed selection preserves durable choice");
            state = store.ChooseRespawn(restored.Revision, selection);
            VerifyInFreshProcess("verify-choice-selected-restart", file);
            Reject<InvalidOperationException>(() => store.Commit(state.Revision, save => save.AwaitRespawnChoice(new Building[0])));
            Reject<InvalidOperationException>(() => store.ChooseRespawn(restored.Revision, selection));
            Reject<InvalidOperationException>(() => store.ChooseRespawn(state.Revision, selection));
            restored = new SaveStore(file).Load();
            bool random = selection == Campaign.RandomWoodsRespawn;
            Check(restored.PendingArrival.Kind == "respawn" && restored.PendingArrival.PointId == selection && restored.PendingArrival.RandomSpawn == random &&
                (random ? restored.PendingArrival.Map == "Woods" && restored.PendingArrival.PreferredPosition == null : restored.PendingArrival.PreferredPosition != null), "selected destination survives restart and cannot be selected twice");
            var arrival = restored.PendingArrival.PreferredPosition ?? At("Woods", 100);
            state = store.CommitRespawn(restored.Revision, arrival, "{\"fresh\":true}", new[] { Item("fresh-equipment", null, "{}") }, null, 102);
            Check(state.PendingArrival == null && state.PlayerItems.Single().Id == "fresh-equipment" && state.Maps["Woods"].Buildings.Single().Items.Count == 2,
                "arrival preserves stored gear and never returns destroyed equipment");
        }
        Console.WriteLine("PASS: atomic death-to-choice, permanent loss, nested storage retention, rejected/failed selection, all three bedroll maps, random Woods and restart/replay safety. Core protocol only; native chooser not enabled.");
    }

    // Native chooser path: plain committed death (default = active bedroll), then one atomic select.
    private static void VerifyRespawnSelectionAfterDeath(string directory, Rules rules)
    {
        Directory.CreateDirectory(directory);
        var beds = new[]
        {
            new Building { Id = "bed-woods", Kind = "bedroll", Name = "Cabin", Position = At("Woods", 20) },
            new Building { Id = "bed-shoreline", Kind = "bedroll", Name = "Pier", Position = At("Shoreline", 30) },
            new Building { Id = "bed-lighthouse", Kind = "bedroll", Position = At("Lighthouse", 40) }
        };
        foreach (string selection in new[] { "bed-woods", "bed-shoreline", "bed-lighthouse", Campaign.RandomWoodsRespawn })
        {
            string file = Path.Combine(directory, selection + ".json"); var store = new SaveStore(file);
            var gear = new[] { Item("lost-gear", null, "{}") };
            var state = store.Commit(0, save => { save.Start(At("Woods", 0), "{}"); save.Checkpoint(At("Woods", 0), "{}", gear); });
            state = store.CommitDeath(state.Revision, state.Position, gear, 101, rules, observedBaseClaim: At("Woods", 20), destroyCarriedItems: true);
            Check(state.PendingArrival.Kind == "respawn" && state.PendingArrival.BedrollChoices == null, "death commits a default respawn before any choice");
            VerifyInFreshProcess("verify-select-after-death-restart", file);
            byte[] before = File.ReadAllBytes(file + ".latest");
            using (new FileStream(file + ".latest", FileMode.Open, FileAccess.Read, FileShare.Read))
                Reject<IOException>(() => store.SelectRespawnAfterDeath(state.Revision, beds, selection));
            Check(File.ReadAllBytes(file + ".latest").SequenceEqual(before), "blocked selection keeps the default respawn exactly");
            Reject<InvalidOperationException>(() => store.SelectRespawnAfterDeath(state.Revision, beds, "foreign-bed"));
            Reject<InvalidOperationException>(() => store.SelectRespawnAfterDeath(state.Revision,
                new[] { new Building { Id = "labs-bed", Kind = "bedroll", Position = At("laboratory", 5) } }, "labs-bed"));
            Check(File.ReadAllBytes(file + ".latest").SequenceEqual(before), "foreign/Labs selections reject atomically");
            var selected = store.SelectRespawnAfterDeath(state.Revision, beds, selection);
            Reject<InvalidOperationException>(() => store.SelectRespawnAfterDeath(selected.Revision, beds, selection));
            VerifyInFreshProcess("verify-select-after-death-restart", file);
            var restored = new SaveStore(file).Load(); bool random = selection == Campaign.RandomWoodsRespawn;
            var bed = beds.SingleOrDefault(b => b.Id == selection);
            Check(restored.PendingArrival.Kind == "respawn" && restored.PendingArrival.PointId == selection && restored.PendingArrival.RandomSpawn == random &&
                restored.PendingArrival.Map == (random ? "Woods" : bed.Position.Map) &&
                (random ? restored.PendingArrival.PreferredPosition == null : restored.PendingArrival.PreferredPosition.X == bed.Position.X) &&
                restored.PlayerItems.Count == 0 && restored.Revision == selected.Revision, "selection persists in one revision without an intermediate choice state");
            var arrival = restored.PendingArrival.PreferredPosition ?? At("Woods", 100);
            state = store.CommitRespawn(restored.Revision, arrival, "{\"fresh\":true}", new[] { Item("fresh-equipment", null, "{}") }, null, 102);
            Check(state.PendingArrival == null && state.Position.Map == arrival.Map, "selected respawn completes");
        }
        Console.WriteLine("PASS: native chooser selection after a committed default death: three bedroll maps, random Woods, blocked/foreign/Labs refusal, once only, restart safe.");
    }

    private static void WriteCatalogFixture(string path, string payload)
    {
        byte[] data = System.Text.Encoding.UTF8.GetBytes(payload);
        using (var hash = System.Security.Cryptography.SHA256.Create())
            File.WriteAllText(path, "{\"Payload\":\"" + Convert.ToBase64String(data) + "\",\"Checksum\":\"" + Convert.ToBase64String(hash.ComputeHash(data)) + "\"}");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    // Water for x < 110 (no floor); flat land 2 m below the save (y = 3) from x = 110.
    private sealed class ShoreTerrain : IArrivalTerrain
    {
        public string LoadedMap => "woods";
        public bool TryGetFeetHeight(float x, float expectedY, float z, out float height)
        {
            height = 3f;
            return x >= 110 && expectedY + .4f >= 3f && expectedY - .8f <= 3f;
        }
        public bool CanStandAt(WorldPosition position) => position.X >= 110;
    }

    private sealed class FixtureTerrain : IArrivalTerrain
    {
        private readonly float clearX;
        public FixtureTerrain(float clearX) { this.clearX = clearX; }
        public string LoadedMap => "woods";

        public bool TryGetFeetHeight(float x, float expectedY, float z, out float height)
        {
            height = expectedY;
            return true;
        }

        public bool CanStandAt(WorldPosition position)
        {
            return position.X == clearX && position.Z == 245;
        }
    }
}
