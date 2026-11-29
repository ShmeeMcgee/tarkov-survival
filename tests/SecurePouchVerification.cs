using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TarkovSurvival;

internal static class SecurePouchVerification
{
    internal static void Verify(string directory, Rules rules, Action<string, string> verifyFresh)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "pouch.json");
        var store = new SaveStore(path);
        var gear = new[]
        {
            Item("equipment", null), Item("pockets", "equipment", "{\"slotId\":\"Pockets\"}"),
            Item("pouch", "equipment", "{\"slotId\":\"SecuredContainer\"}", "{}", SecurePouchSnapshot.DefaultTemplate),
            Item("wallet", "pouch"), Item("cash", "wallet", "{\"slotId\":\"main\"}", "{\"upd\":{\"StackObjectsCount\":12500}}"),
            Item("medicine", "pouch", "{\"slotId\":\"main\"}", "{\"upd\":{\"MedKit\":{\"HpResource\":31}}}"),
            Item("ammo", "pouch", "{\"slotId\":\"main\"}", "{\"upd\":{\"StackObjectsCount\":17},\"SpawnedInSession\":true}"),
            Item("key", "pouch", "{\"slotId\":\"main\"}", "{\"upd\":{\"Key\":{\"NumberOfUsages\":4}}}"),
            Item("compass", "pockets", "{\"slotId\":\"SpecialSlot1\"}"),
            Item("marker", "pockets", "{\"slotId\":\"SpecialSlot3\"}", "{\"upd\":{\"StackObjectsCount\":1}}"),
            Item("pocket-junk", "pockets", "{\"slotId\":\"pocket1\",\"location\":{\"x\":0,\"y\":0,\"r\":\"Horizontal\"}}"),
            Item("lost-rifle", "equipment", "{\"slotId\":\"FirstPrimaryWeapon\"}", "{\"upd\":{\"Repairable\":{\"Durability\":42}}}"),
            Item("lost-scope", "lost-rifle")
        };
        var state = store.Commit(0, saved =>
        {
            saved.Start(At("Woods"), "{}");
            for (int tree = 0; tree < 2; tree++) for (int hit = 0; hit < 6; hit++) saved.StrikeTree("tree" + tree, 100, rules);
            saved.PlaceApproved("storage", At("Woods"), rules);
            saved.Maps["Woods"].Buildings.Single().Items.Add(Item("stored-rifle", null, "{}", "{\"durability\":73}"));
            saved.Checkpoint(At("Woods"), "{}", gear);
            saved.BeginTransit("Sandbox_high", "test"); saved.CompleteArrival(At("Sandbox_high"));
        });
        var expected = SecurePouchSnapshot.Capture(gear, "pouch");
        Check(expected.Count == 8 && expected.Single(item => item.Id == "pouch").ParentId == null &&
              expected.Single(item => item.Id == "compass").ParentId == null && expected.Single(item => item.Id == "marker").AddressJson.Contains("SpecialSlot3") &&
              expected.All(item => item.Id != "pocket-junk"), "complete nested pouch and special-slot items isolated from equipment; pocket grid items not kept");
        Reject<InvalidDataException>(() => SecurePouchSnapshot.Capture(gear, "lost-rifle"));
        byte[] before = File.ReadAllBytes(path + ".latest");
        Reject<InvalidOperationException>(() => store.CommitDeath(state.Revision, state.Position, gear, 101, rules, securePouchId: "pouch"));
        Reject<InvalidDataException>(() => store.CommitDeath(state.Revision, state.Position, gear, 101, rules, destroyCarriedItems: true, securePouchId: "missing-pouch"));
        Check(File.ReadAllBytes(path + ".latest").SequenceEqual(before), "invalid pouch policy or identity leaves living snapshot exact");
        using (new FileStream(path + ".latest", FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject<IOException>(() => store.CommitDeath(state.Revision, state.Position, gear, 101, rules, destroyCarriedItems: true,
                respawnChoices: new Building[0], securePouchId: "pouch"));
        Check(File.ReadAllBytes(path + ".latest").SequenceEqual(before) && store.Load().PlayerItems.Count == gear.Length, "failed protected death preserves prior complete inventory");
        state = store.CommitDeath(state.Revision, state.Position, gear, 101, rules, destroyCarriedItems: true,
            respawnChoices: new Building[0], securePouchId: "pouch");
        VerifyPending(path);
        verifyFresh("verify-pouch-pending-restart", path);
        var corpse = state.Maps["Sandbox_high"].Corpses.Single();
        Check(corpse.Items.Count == 0 && corpse.DestroyedItemIds.OrderBy(id => id).SequenceEqual(new[] { "equipment", "lost-rifle", "lost-scope", "pocket-junk", "pockets" }), "all outside gear permanently tombstoned and pouch absent from corpse");
        state = store.ChooseRespawn(state.Revision, Campaign.RandomWoodsRespawn);
        var replacement = Fresh(expected, "fresh-equipment", "fresh-pockets");
        var missing = replacement.Where(item => item.Id != "ammo").ToArray();
        Reject<InvalidDataException>(() => store.CommitRespawn(state.Revision, At("Woods"), "{}", missing, null, 102));
        var modified = Fresh(expected, "fresh-equipment", "fresh-pockets"); modified.Single(item => item.Id == "medicine").NativeStateJson = "{}";
        Reject<InvalidDataException>(() => store.CommitRespawn(state.Revision, At("Woods"), "{}", modified, null, 102));
        var extra = Fresh(expected, "fresh-equipment", "fresh-pockets").Concat(new[] { Item("extra-cash", "wallet") }).ToArray();
        Reject<InvalidDataException>(() => store.CommitRespawn(state.Revision, At("Woods"), "{}", extra, null, 102));
        before = File.ReadAllBytes(path + ".latest");
        using (new FileStream(path + ".latest", FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject<IOException>(() => store.CommitRespawn(state.Revision, At("Woods"), "{}", replacement, null, 102));
        Check(File.ReadAllBytes(path + ".latest").SequenceEqual(before) && store.Load().PreservedPouchItems.Count == 8, "failed attachment keeps durable pouch ownership");
        state = store.CommitRespawn(state.Revision, At("Woods"), "{}", replacement, null, 102);
        Check(state.PreservedPouchItems == null && state.PlayerItems.Count == 10 && state.Maps["Woods"].Buildings.Single().Items.Single().Id == "stored-rifle", "pouch ownership atomically released to replacement; base intact");
        SecurePouchSnapshot.VerifyRestored(expected, state.PlayerItems);
        Reject<InvalidOperationException>(() => store.CommitRespawn(state.Revision, At("Woods"), "{}", replacement, null, 103));
        state = store.CommitDeath(state.Revision, state.Position, state.PlayerItems, 104, rules, destroyCarriedItems: true, securePouchId: "pouch");
        state = store.CommitRespawn(state.Revision, At("Woods"), "{}", Fresh(expected, "second-equipment", "second-pockets"), null, 105);
        SecurePouchSnapshot.VerifyRestored(expected, state.PlayerItems);
        Check(state.Maps.Values.SelectMany(map => map.Corpses).All(body => !body.DestroyedItemIds.Contains("pouch")), "repeated deaths preserve exact pouch IDs and never duplicate corpse ownership");
        Console.WriteLine("PASS: atomic protected-pouch and special-slot death/attachment, nested currency/ammo/medical/key state, outside-gear loss, missing/modified/extra-item refusal, blocked writes and repeated deaths. Core only; native pouch not enabled.");
    }

    internal static void VerifyPending(string path)
    {
        var state = new SaveStore(path).Load();
        Check(state.PendingArrival.Kind == "respawn-choice" && state.PlayerItems.Count == 0 && state.PreservedPouchItems.Count == 8 &&
            state.PreservedPouchItems.Single(item => item.Id == "medicine").NativeStateJson.Contains("31") &&
            state.PreservedPouchItems.Single(item => item.Id == "cash").NativeStateJson.Contains("12500"), "protected nested state survives pending-choice reload");
    }

    private static List<ItemRecord> Fresh(IEnumerable<ItemRecord> retained, string root, string pockets) => new[]
    { Item(root, null), Item(pockets, root, "{\"slotId\":\"Pockets\"}") }.Concat(retained.Select(item =>
        Item(item.Id, item.ParentId ?? (SecurePouchSnapshot.IsSpecialSlot(item.AddressJson) ? pockets : root), item.AddressJson, item.NativeStateJson, item.TemplateId))).ToList();
    private static WorldPosition At(string map) => new WorldPosition { Map = map, X = 10, Y = 10, Z = 10 };
    private static ItemRecord Item(string id, string parent, string address = "{}", string state = "{}", string template = "fixture") =>
        new ItemRecord { Id = id, ParentId = parent, AddressJson = address, NativeStateJson = state, TemplateId = template };
    private static void Reject<T>(Action action) where T : Exception
    { try { action(); } catch (T) { return; } throw new Exception("Expected rejection: " + typeof(T).Name); }
    private static void Check(bool valid, string message) { if (!valid) throw new Exception(message); }
}
