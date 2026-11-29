using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TarkovSurvival;
using TarkovSurvival.Client;

internal static class NativeInventoryVerification
{
    private static void Main(string[] args)
    {
        VerifySurvivalProfileSelection(args[2]);
        VerifySessionFlagRestore();
        var presets = JArray.Parse(File.ReadAllText(args[0]));
        var ruleSet = Rules.Load(args[1]);
        int moved = 0;
        foreach (var preset in presets)
        {
            var wireItems = (JArray)preset["Items"];
            var snapshot = FlatItemRecords.Read(wireItems.ToString(Formatting.None));
            Check(JToken.DeepEquals(wireItems, JArray.Parse(FlatItemRecords.Write(snapshot))),
                "The installed game's preset wire data was changed.");

            var root = snapshot.Single(item => item.ParentId == null);
            var weapon = snapshot.FirstOrDefault(item => item.ParentId == root.Id &&
                JObject.Parse(item.AddressJson)["slotId"]?.Value<string>() == "FirstPrimaryWeapon");
            if (weapon == null)
                continue;

            var gameStore = new SaveStore(Path.Combine(args[2], Guid.NewGuid().ToString("N"), "campaign.json"));
            var home = new WorldPosition { Map = "woods", X = 10, Y = 4, Z = -6 };
            var state = gameStore.Commit(0, save =>
            {
                save.Start(home, "{}");
                for (int index = 0; save.Wood < ruleSet.WoodCosts["storage"]; index++)
                    for (int strike = 0; strike < BaseMarkerStore.MeleeStrikesPerHarvest; strike++)
                        save.StrikeTree("fixture-" + index, 100, ruleSet);
                save.PlaceApproved("storage", home, ruleSet);
                save.Checkpoint(home, "{}", snapshot);
            });
            string box = state.Maps["woods"].Buildings.Single().Id;
            const string grid = "{\"slotId\":\"main\",\"location\":{\"x\":0,\"y\":1,\"r\":1}}";
            var subtreeIds = new HashSet<string>(StringComparer.Ordinal) { weapon.Id };
            int previousCount;
            do
            {
                previousCount = subtreeIds.Count;
                foreach (var child in snapshot)
                    if (child.ParentId != null && subtreeIds.Contains(child.ParentId))
                        subtreeIds.Add(child.Id);
            } while (subtreeIds.Count != previousCount);
            var expectedSubtree = wireItems.Where(item => subtreeIds.Contains((string)item["_id"]))
                .Select(item => item.DeepClone()).ToList();
            var detached = (JObject)expectedSubtree.Single(item => (string)item["_id"] == weapon.Id);
            detached.Remove("parentId");
            detached["slotId"] = "main";
            detached["location"] = JObject.Parse(grid)["location"];
            var destination = FlatItemRecords.Read(new JArray(expectedSubtree).ToString(Formatting.None));
            var source = snapshot.Where(item => !subtreeIds.Contains(item.Id)).ToArray();

            InventoryTransfer.VerifyWholeMove(snapshot, Array.Empty<ItemRecord>(), weapon.Id, source, destination);
            InventoryTransfer.VerifyWholeMove(destination, source, weapon.Id, Array.Empty<ItemRecord>(), snapshot);
            RejectMove(() => InventoryTransfer.VerifyWholeMove(snapshot, Array.Empty<ItemRecord>(), weapon.Id, snapshot, destination));
            var changed = new JArray(expectedSubtree.Select(item => item.DeepClone()));
            ((JObject)changed.Single(item => (string)item["_id"] == weapon.Id))["upd"] = new JObject();
            var changedRecords = FlatItemRecords.Read(changed.ToString(Formatting.None));
            if (!JToken.DeepEquals(changed, new JArray(expectedSubtree)))
                RejectMove(() => InventoryTransfer.VerifyWholeMove(snapshot, Array.Empty<ItemRecord>(), weapon.Id, source, changedRecords));

            RejectMove(() => gameStore.CommitObservedMove(state.Revision, "player", box, weapon.Id, null,
                grid, snapshot, destination));
            var unchanged = gameStore.Load();
            Check(unchanged.Revision == state.Revision && unchanged.Maps["woods"].Buildings.Single().Items.Count == 0,
                "Rejecting a duplicated native move changed the committed campaign.");
            gameStore.CommitObservedMove(state.Revision, "player", box, weapon.Id, null, grid, source, destination);

            var reloaded = gameStore.Load();
            var stored = reloaded.Maps["woods"].Buildings.Single().Items;
            Check(stored.All(item => reloaded.PlayerItems.All(carried => carried.Id != item.Id)),
                "A stored item also appeared in the player inventory.");
            Check(JToken.DeepEquals(new JArray(expectedSubtree), JArray.Parse(FlatItemRecords.Write(stored))),
                "A weapon build changed after a storage move and reload.");

            // First withdraw the weapon, then model moving it again after the
            // last player checkpoint. The pre-move box must always be current.
            RejectMove(() => gameStore.CommitObservedStorageMove(reloaded.Revision, box, false, weapon.Id,
                source, Array.Empty<ItemRecord>(), snapshot, Array.Empty<ItemRecord>()));
            reloaded = gameStore.CommitObservedStorageMove(reloaded.Revision, box, false, weapon.Id,
                source, destination, snapshot, Array.Empty<ItemRecord>());
            reloaded = gameStore.Commit(reloaded.Revision, save => save.Checkpoint(home, "{}", source));
            reloaded = gameStore.CommitObservedStorageMove(reloaded.Revision, box, true, weapon.Id,
                snapshot, Array.Empty<ItemRecord>(), source, destination);
            var latest = gameStore.Load();
            Check(latest.Revision == reloaded.Revision &&
                JToken.DeepEquals(new JArray(expectedSubtree),
                    JArray.Parse(FlatItemRecords.Write(latest.Maps["woods"].Buildings.Single().Items))),
                "A weapon obtained after the last checkpoint was not committed with the box.");
            moved++;
        }
        Check(moved > 0, "No installed weapon presets participated in a storage move.");
        VerifyStackTransfer(presets, args[2]);
        VerifyTraderPurchase(presets, args[2]);
        Console.WriteLine("PASS: {0} installed Tarkov presets round-tripped; {1} weapon transfers preserved the original wire state.", presets.Count, moved);
    }

    private static void VerifyTraderPurchase(JArray presets, string directory)
    {
        // Wire/state verification only: the price, cash placement and transaction
        // are fixtures, not native inventory admission or a playable trade UI.
        var preset = presets.First(value => value["Items"].Any(item => (string)item["slotId"] == "FirstPrimaryWeapon") &&
            value["Items"].Any(item => (string)item["slotId"] == "Pockets"));
        var items = (JArray)preset["Items"];
        var root = items.Single(item => item["parentId"] == null);
        var pockets = items.Single(item => (string)item["slotId"] == "Pockets");
        var weapon = items.Single(item => (string)item["slotId"] == "FirstPrimaryWeapon");
        var ids = new HashSet<string>(StringComparer.Ordinal) { (string)weapon["_id"] };
        int previous;
        do
        {
            previous = ids.Count;
            foreach (var item in items)
                if (ids.Contains((string)item["parentId"] ?? "")) ids.Add((string)item["_id"]);
        } while (ids.Count != previous);
        var productsWire = new JArray(items.Where(item => ids.Contains((string)item["_id"])).Select(item => item.DeepClone()));
        const string cashId = "abcdef000000000000000099", rubles = "5449016a4bdc2d6f028b456f";
        JObject Currency(int count) => new JObject { ["_id"] = cashId, ["_tpl"] = rubles,
            ["parentId"] = (string)pockets["_id"], ["slotId"] = "pocket1",
            ["upd"] = new JObject { ["StackObjectsCount"] = count, ["SpawnedInSession"] = false } };
        var beforeWire = new JArray(root.DeepClone(), pockets.DeepClone(), Currency(1000));
        var afterWire = new JArray(root.DeepClone(), pockets.DeepClone(), Currency(875));
        foreach (var item in productsWire) afterWire.Add(item.DeepClone());
        var before = FlatItemRecords.Read(beforeWire.ToString(Formatting.None));
        var after = FlatItemRecords.Read(afterWire.ToString(Formatting.None));
        var products = FlatItemRecords.Read(productsWire.ToString(Formatting.None));
        var offer = new TraderOffer("field-trader", "wire-fixture", (string)weapon["_tpl"], rubles, 125);
        var home = new WorldPosition { Map = "woods", X = 1, Y = 2, Z = 3 };
        var store = new SaveStore(Path.Combine(directory, "native-trader-purchase", "campaign.json"));
        var saved = store.Commit(0, campaign =>
        {
            campaign.Start(home, "{}"); campaign.Checkpoint(home, "{}", before);
            campaign.RefreshTraderStock("field-trader", new Dictionary<string, int> { ["wire-fixture"] = 2 }, 60, 1000);
        });
        var changed = JArray.Parse(afterWire.ToString());
        changed.Single(item => (string)item["_id"] == cashId)["upd"]["SpawnedInSession"] = true;
        RejectMove(() => store.CommitObservedTraderPurchase(saved.Revision, offer, 1, 0, before,
            FlatItemRecords.Read(changed.ToString(Formatting.None)), products, new[] { cashId }, FlatItemRecords.ReadStack,
            home, "{}", null, 1001));
        store.CommitObservedTraderPurchase(saved.Revision, offer, 1, 0, before, after, products, new[] { cashId },
            FlatItemRecords.ReadStack, home, "{}", null, 1001);
        var restored = new SaveStore(Path.Combine(directory, "native-trader-purchase", "campaign.json")).Load();
        Check(JToken.DeepEquals(afterWire, JArray.Parse(FlatItemRecords.Write(restored.PlayerItems))) &&
            restored.Traders["field-trader"].PurchaseSequence == 1 &&
            restored.Traders["field-trader"].Remaining["wire-fixture"] == 1,
            "Actual Tarkov wire components changed across an atomic purchase and reload.");
        Console.WriteLine("PASS: installed weapon preset purchase retained {0} native product records and exact currency state through reload; altered cash FIR rejected.", products.Count);
    }

    private static void VerifyStackTransfer(JArray presets, string directory)
    {
        const string playerId = "abcdef000000000000000001";
        const string boxId = "abcdef000000000000000002";
        const string sourceId = "abcdef000000000000000003";
        const string splitId = "abcdef000000000000000004";
        const string provisionalId = "abcdef000000000000000005";
        var sample = (JObject)presets.SelectMany(preset => preset["Items"])
            .First(item => (int?)item["upd"]?["StackObjectsCount"] >= 2);
        string template = (string)sample["_tpl"];
        ItemRecord Stack(string id, string parent, int count, int x = 0)
        {
            var wire = (JObject)sample.DeepClone();
            wire["_id"] = id;
            wire["parentId"] = parent;
            wire["slotId"] = "main";
            wire["location"] = new JObject { ["x"] = x, ["y"] = 0, ["r"] = 0 };
            wire["upd"]["StackObjectsCount"] = count;
            return FlatItemRecords.Read(new JArray(wire).ToString(Formatting.None)).Single();
        }
        var player = new ItemRecord { Id = playerId, TemplateId = template, NativeStateJson = "{}", AddressJson = "{}" };
        var box = new ItemRecord { Id = boxId, TemplateId = template, NativeStateJson = "{}", AddressJson = "{}" };
        var original = Stack(sourceId, playerId, 20);
        var remaining = Stack(sourceId, playerId, 13);
        var split = Stack(splitId, boxId, 7);
        var position = new WorldPosition { Map = "woods", X = 1, Y = 2, Z = 3 };
        string path = Path.Combine(directory, "stack-transfer", "campaign.json");
        var store = new SaveStore(path);
        var before = store.Commit(0, save =>
        {
            save.Start(position, "{}");
            save.Checkpoint(position, "{}", new[] { player, original });
            save.RegisterNativeStorage(boxId, position, new[] { box });
        });

        var sourceBefore = new[] { player, original };
        var targetBefore = new[] { box };
        var sourceAfter = new[] { player, remaining };
        var expectedTargetAfter = new[] { box, Stack(provisionalId, boxId, 7) };
        string VerifyCompletion(params ItemRecord[] arrived) => InventoryTransfer.VerifyCompletedSplit(
            sourceBefore, targetBefore, sourceAfter, expectedTargetAfter, provisionalId, sourceAfter, arrived);
        Check(VerifyCompletion(box, split) == splitId, "The completed split must use the final engine-generated ID.");
        Check(VerifyCompletion(expectedTargetAfter) == provisionalId, "The engine may retain the original split ID.");
        RejectMove(() => VerifyCompletion(box, Stack(sourceId, boxId, 7)));
        RejectMove(() => VerifyCompletion(box, Stack(splitId, boxId, 8)));
        RejectMove(() => VerifyCompletion(box, split, Stack(provisionalId, boxId, 7)));

        Campaign Deposit(ItemRecord arrived) => store.CommitObservedStorageStackMove(before.Revision, boxId, true, sourceId,
            splitId, sourceBefore, targetBefore, sourceAfter, new[] { box, arrived }, FlatItemRecords.ReadStack,
            position, "{}", null, 101);
        RejectMove(() => Deposit(Stack(splitId, boxId, 8)));
        var changed = Stack(splitId, boxId, 7);
        var updates = JObject.Parse(changed.NativeStateJson);
        updates["upd"]["SpawnedInSession"] = updates["upd"]["SpawnedInSession"]?.Value<bool>() != true;
        changed.NativeStateJson = updates.ToString(Formatting.None);
        RejectMove(() => Deposit(changed));
        Check(store.Load().Revision == before.Revision, "The invalid split changed the committed save.");
        var deposited = Deposit(split);
        var restart = new SaveStore(path).Load();
        Check(restart.Revision == deposited.Revision &&
            restart.PlayerItems.Single(item => item.Id == sourceId).NativeStateJson == remaining.NativeStateJson &&
            restart.Maps["woods"].Buildings.Single().Items.Single(item => item.Id == splitId).NativeStateJson == split.NativeStateJson,
            "The split IDs and counts were not preserved after reload.");

        store.CommitObservedStorageStackMove(deposited.Revision, boxId, false, splitId, sourceId,
            new[] { player, remaining }, new[] { box, split }, new[] { player, original }, new[] { box },
            FlatItemRecords.ReadStack, position, "{}", null, 102);
        restart = new SaveStore(path).Load();
        Check(restart.Maps["woods"].Buildings.Single().Items.Single().Id == boxId &&
            FlatItemRecords.ReadStack(restart.PlayerItems.Single(item => item.Id == sourceId)).Count == 20,
            "Merging a box stack back left a duplicate or changed the total quantity.");

        var storedWhole = new[] { box, Stack(sourceId, boxId, 20) };
        var stored = store.CommitObservedStorageMove(restart.Revision, boxId, true, sourceId, sourceBefore, targetBefore,
            new[] { player }, storedWhole);
        var storedSplit = new[] { box, Stack(sourceId, boxId, 13), Stack(splitId, boxId, 7, x: 1) };
        Campaign SplitInside(IReadOnlyList<ItemRecord> items) => store.CommitObservedStorageStackRearrangement(
            stored.Revision, boxId, sourceId, splitId, storedWhole, items, FlatItemRecords.ReadStack);
        RejectMove(() => SplitInside(new[] { box, Stack(sourceId, boxId, 13), Stack(splitId, boxId, 8, x: 1) }));
        RejectMove(() => SplitInside(storedSplit.Concat(new[] { Stack(provisionalId, boxId, 1, x: 2) }).ToArray()));
        bool failedWrite = false;
        using (File.Open(path + ".latest", FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try { SplitInside(storedSplit); }
            catch (IOException) { failedWrite = true; }
        }
        Check(failedWrite && store.Load().Revision == stored.Revision, "A rejected toolbox split must keep the old revision.");
        var splitSaved = SplitInside(storedSplit);
        var reloadedSplit = new SaveStore(path).Load();
        Check(reloadedSplit.Revision == splitSaved.Revision &&
            reloadedSplit.Maps["woods"].Buildings.Single().Items.Single(item => item.Id == splitId)
                .AddressJson == storedSplit[2].AddressJson,
            "A split inside storage must retain the new stack identity and grid address on reload.");
        store.CommitObservedStorageStackRearrangement(reloadedSplit.Revision, boxId, splitId, sourceId,
            storedSplit, storedWhole, FlatItemRecords.ReadStack);
        Check(store.Load().Maps["woods"].Buildings.Single().Items.Count == 2,
            "Merging inside the toolbox must remove the consumed stack.");
        Console.WriteLine("PASS: split completion, final stack identity, quantity, item updates and ownership.");
    }

    private static void VerifySurvivalProfileSelection(string gameRoot)
    {
        const string survival = "abcd00000000000000000001";
        const string standard = "abcd00000000000000000002";
        const string local = "-config={'BackendUrl':'https://127.0.0.1:6969','Version':'live','MatchingVersion':'live'}";
        string profiles = Path.Combine(gameRoot, "SPT_Runtime", "user", "profiles");
        Directory.CreateDirectory(profiles);
        File.WriteAllText(Path.Combine(profiles, survival + ".json"), "{\"info\":{\"edition\":\"Tarkov Survival\"}}");
        File.WriteAllText(Path.Combine(profiles, standard + ".json"), "{\"info\":{\"edition\":\"Standard\"}}");
        Check(SurvivalProfile.ReadActiveProfile(gameRoot, new[] { local, "-token=" + survival }) == survival,
            "The official launcher format must select the local survival profile.");
        Check(SurvivalProfile.ReadActiveProfile(gameRoot, new[] { local, "-token=" + standard }) == null,
            "A standard profile must retain its normal game setup.");
        Check(SurvivalProfile.ReadActiveProfile(gameRoot,
            new[] { "-config={'BackendUrl':'https://192.0.2.10:6969'}", "-token=" + survival }) == null,
            "A nonlocal server cannot enable the survival hooks.");
        Check(SurvivalProfile.ReadActiveProfile(gameRoot, new[] { local, "-token=../profile" }) == null,
            "A malformed profile ID cannot select a file.");
        Console.WriteLine("PASS: local survival profile selection and standard/remote profile isolation.");
    }

    private static void VerifySessionFlagRestore()
    {
        var saved = JArray.Parse(@"[
            {'_id':'abcd00000000000000000001','_tpl':'abcd00000000000000000101','parentId':null},
            {'_id':'abcd00000000000000000002','_tpl':'abcd00000000000000000102','parentId':'abcd00000000000000000001','slotId':'Backpack'},
            {'_id':'abcd00000000000000000003','_tpl':'abcd00000000000000000103','parentId':'abcd00000000000000000002','slotId':'main','location':{'x':0,'y':0,'r':1},'upd':{'SpawnedInSession':true,'Map':{'Markers':[]}}},
            {'_id':'abcd00000000000000000004','_tpl':'abcd00000000000000000104','parentId':'abcd00000000000000000002','slotId':'main','location':{'x':2,'y':0,'r':0},'upd':{'SpawnedInSession':true,'FoodDrink':{'HpPercent':60.0}}},
            {'_id':'abcd00000000000000000005','_tpl':'abcd00000000000000000105','parentId':'abcd00000000000000000001','slotId':'Holster','upd':{'Repairable':{'Durability':37.5,'MaxDurability':62.25}}},
            {'_id':'abcd00000000000000000006','_tpl':'abcd00000000000000000106','parentId':'abcd00000000000000000005','slotId':'mod_magazine','upd':{'SpawnedInSession':true,'StackObjectsCount':1}}
        ]");
        var records = FlatItemRecords.Read(saved.ToString(Formatting.None));
        string originalRecords = FlatItemRecords.Write(records);
        var cleared = (JArray)saved.DeepClone();
        foreach (var item in cleared.OfType<JObject>())
            if (item["upd"] is JObject state) state.Remove("SpawnedInSession");
        ((JObject)cleared[0]).Remove("parentId");
        var flags = FlatItemRecords.SavedSessionFlags(records, cleared.ToString(Formatting.None));
        Check(flags.Count == 6 && flags.Count(entry => entry.Value) == 3 &&
            !flags["abcd00000000000000000005"], "FIR reset recovery preserves true and false flags on nested native items.");
        void RejectChanged(Action<JArray> change)
        {
            var altered = (JArray)cleared.DeepClone(); change(altered);
            RejectMove(() => FlatItemRecords.SavedSessionFlags(records, altered.ToString(Formatting.None)));
        }
        RejectChanged(items => items[3]["upd"]["FoodDrink"]["HpPercent"] = 59.0);
        RejectChanged(items => items[4]["upd"]["Repairable"]["Durability"] = 36.5);
        RejectChanged(items => items[5]["upd"]["StackObjectsCount"] = 2);
        RejectChanged(items => items[2]["location"]["x"] = 1);
        RejectChanged(items => items[3]["parentId"] = "abcd00000000000000000001");
        RejectChanged(items => items[2]["upd"]["Map"]["Markers"] = new JArray(new JObject { ["text"] = "changed" }));
        RejectChanged(items => items[3]["_id"] = "abcd00000000000000000009");
        RejectChanged(items => items[3]["_id"] = items[2]["_id"].DeepClone());
        RejectChanged(items => items[3]["upd"]["SpawnedInSession"] = "true");
        Check(FlatItemRecords.Write(records) == originalRecords, "Session-flag validation does not rewrite the saved inventory.");
        Console.WriteLine("PASS: FIR recovery rejects item, placement, resource, durability, quantity and marker changes before applying flags.");
    }

    private static void RejectMove(Action move)
    {
        try { move(); }
        catch (InvalidDataException) { return; }
        throw new InvalidDataException("The expected native move rejection did not occur.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidDataException(message);
    }
}
