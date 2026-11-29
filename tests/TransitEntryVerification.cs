using System;
using System.IO;
using System.Linq;
using TarkovSurvival;

internal static class TransitEntryVerification
{
    private const string Card = "5c94bbff86f7747ee735c08f";
    private static ItemRecord Item(string id, string parent, string template, string state) => new ItemRecord
    { Id = id, ParentId = parent, TemplateId = template, NativeStateJson = state, AddressJson = "{}" };
    private static (int Count, string Components) Stack(ItemRecord item)
    { var fields = item.NativeStateJson.Split('|'); return (int.Parse(fields[1]), fields[0]); }
    public static void Run(string path, WorldPosition home)
    {
        var root = Item("entry-root", null, "equipment", "same|1");
        var card = Item("entry-card", root.Id, Card, "same|1");
        var cash = Item("entry-cash", root.Id, "rubles", "same|1000");
        var before = new[] { root, card, cash }; var after = new[] { root, cash };
        var questRoot = Item("entry-quest-root", null, "quest-root", "same|1");
        var quest = new[] { questRoot, Item("entry-quest-object", questRoot.Id, "quest-object", "same|1") };
        var store = new SaveStore(path);
        var saved = store.Commit(0, campaign => { campaign.Start(home, "{}"); campaign.Checkpoint(home, "{}", before); });
        TransitEntryCost.Verify(Card, card.Id, before, after, Stack);
        Reject<InvalidDataException>(() => TransitEntryCost.Verify("wrong-card", card.Id, before, after, Stack));
        Reject<InvalidDataException>(() => TransitEntryCost.Verify(Card, card.Id, before, before, Stack));
        Reject<InvalidDataException>(() => TransitEntryCost.Verify(Card, card.Id, before, new[] { root }, Stack));
        Reject<InvalidDataException>(() => TransitEntryCost.Verify(Card, card.Id, before.Concat(new[] { card }).ToArray(), after, Stack));
        Reject<InvalidDataException>(() => TransitEntryCost.Verify(Card, card.Id,
            before.Concat(new[] { Item("nested", card.Id, "other", "same|1") }).ToArray(), after, Stack));
        var stackTwo = Item(card.Id, root.Id, Card, "same|2");
        TransitEntryCost.Verify(Card, card.Id, new[] { root, stackTwo, cash }, before, Stack);
        Reject<InvalidDataException>(() => TransitEntryCost.Verify(Card, card.Id, new[] { root, stackTwo, cash }, after, Stack));
        Reject<InvalidDataException>(() => TransitEntryCost.Verify(Card, card.Id, new[] { root, stackTwo, cash },
            new[] { root, Item(card.Id, root.Id, Card, "changed|1"), cash }, Stack));
        string original = File.ReadAllText(path + ".latest");
        Reject<InvalidDataException>(() => store.CommitPaidTransitDeparture(saved.Revision, home, "{}", before, after,
            Card, card.Id, Stack, null, 100, "laboratory", "FAC_TRANSIT_14", questItems: new[] { card }));
        // Reusing the paid card ID as a separate root must fail before charging,
        // even though that ID disappears from the post-payment equipment tree.
        Reject<InvalidDataException>(() => store.CommitPaidTransitDeparture(saved.Revision, home, "{}", before, after,
            Card, card.Id, Stack, null, 100, "laboratory", "FAC_TRANSIT_14",
            questItems: new[] { Item(card.Id, null, "quest-root", "same|1") }));
        Check(File.ReadAllText(path + ".latest") == original, "invalid quest ownership published a paid departure");
        using (var blocked = new FileStream(path + ".latest", FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject<IOException>(() => store.CommitPaidTransitDeparture(saved.Revision, home, "{}", before, after,
                Card, card.Id, Stack, null, 100, "laboratory", "FAC_TRANSIT_14", "{\"travel\":1}", quest));
        Check(File.ReadAllText(path + ".latest") == original && store.Load().PlayerItems.Any(item => item.Id == card.Id) &&
            store.Load().PendingArrival == null && store.Load().QuestItems == null,
            "failed departure split card payment from pending transit or quest ownership");
        saved = store.CommitPaidTransitDeparture(saved.Revision, home, "{}", before, after,
            Card, card.Id, Stack, null, 100, "laboratory", "FAC_TRANSIT_14", "{\"travel\":1}", quest);
        var restarted = new SaveStore(path).Load();
        Check(restarted.IsPendingTransitDestination("laboratory") && restarted.PlayerItems.Count == 2 &&
            !restarted.PlayerItems.Any(item => item.Id == card.Id) && restarted.QuestProgressJson == "{\"travel\":1}" &&
            restarted.QuestItems.Count == 2 && restarted.QuestItems.Single(item => item.ParentId != null).Id == quest[1].Id,
            "recovery did not preserve entry cost with the pending destination/journal");
        original = File.ReadAllText(path + ".latest");
        Reject<InvalidOperationException>(() => store.CommitPaidTransitDeparture(saved.Revision, home, "{}", before, after,
            Card, card.Id, Stack, null, 101, "laboratory", "FAC_TRANSIT_14"));
        Check(File.ReadAllText(path + ".latest") == original, "a repeated pending departure charged or published again");
        var arrival = new WorldPosition { Map = "laboratory", X = 1, Y = 2, Z = 3 };
        Reject<InvalidDataException>(() => store.CommitTransitArrival(saved.Revision, arrival, "{}", after, null, 101,
            questItems: new[] { questRoot }));
        Check(File.ReadAllText(path + ".latest") == original, "arrival lost a paid-transit quest object");
        store.CommitTransitArrival(saved.Revision, arrival, "{}", after, null, 101, questItems: quest);
        Check(!store.Load().PlayerItems.Any(item => item.Id == card.Id), "arrival restored a consumed entry card");
        Console.WriteLine("PASS: exact one-item transit cost, atomic quest/journal ownership, collision rejection before payment, blocked-write/retry, pending replay and verified arrival recovery. Core protocol only.");
    }
    private static void Check(bool valid, string message) { if (!valid) throw new Exception(message); }
    private static void Reject<T>(Action action) where T : Exception
    { try { action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
}
