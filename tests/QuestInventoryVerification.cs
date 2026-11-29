using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using TarkovSurvival;

internal static class QuestInventoryVerification
{
    private static ItemRecord Item(string id, string parent = null) => new ItemRecord
    { Id = id, ParentId = parent, TemplateId = "quest-" + id, AddressJson = "{}", NativeStateJson = "{\"StackObjectsCount\":1}" };

    public static void VerifyFresh(string path)
    {
        var saved = new SaveStore(path).Load();
        Check(saved.PendingArrival?.Kind == "respawn" && saved.QuestItems.Count == 0 && saved.PlayerItems.Count == 0 &&
            saved.Maps.Values.SelectMany(map => map.Corpses).Single().DestroyedItemIds.Contains("quest-object") &&
            saved.QuestProgressJson == "{\"stage\":2}", "a fresh process preserves committed quest-object loss with its journal");
    }

    public static void Run(string path, WorldPosition home, Rules rules)
    {
        var store = new SaveStore(path);
        var equipment = new[] { Item("equipment") };
        var quest = new[] { Item("quest-root"), Item("quest-object", "quest-root") };
        var saved = store.Commit(0, campaign => { campaign.Start(home, "{}"); campaign.Checkpoint(home, "{}", equipment); });
        Check(new SaveStore(path).Load().QuestItems == null, "older campaigns without the optional inventory remain supported");
        saved = store.Commit(saved.Revision, campaign =>
        {
            campaign.Checkpoint(home, "{}", equipment, questProgressJson: "{\"stage\":1}");
            campaign.CheckpointQuestInventory(quest);
        });
        Check(new SaveStore(path).Load().QuestItems.Count == 2 && saved.PlayerItems.Count == 1,
            "separate quest roots persist without becoming ordinary carried equipment");
        Reject<InvalidDataException>(() => store.Commit(saved.Revision,
            campaign => campaign.QuestItems.Add(Item("unexpected-second-root"))));
        string original = File.ReadAllText(path + ".latest");
        Reject<InvalidDataException>(() => store.Commit(saved.Revision, campaign => campaign.CheckpointQuestInventory(new[] { Item("equipment") })));
        Reject<InvalidDataException>(() => store.Commit(saved.Revision, campaign => campaign.CheckpointQuestInventory(
            new[] { Item("first-root"), Item("second-root") })));
        Reject<InvalidDataException>(() => store.Commit(saved.Revision, campaign => campaign.CheckpointQuestInventory(new[] { Item("orphan", "missing") })));
        Reject<InvalidDataException>(() => store.Commit(saved.Revision, campaign => campaign.CheckpointQuestInventory(new[] { Item("a", "b"), Item("b", "a") })));
        Reject<InvalidDataException>(() => store.Commit(saved.Revision, campaign => campaign.CheckpointQuestInventory(Enumerable.Range(0, 8193).Select(index => Item("q" + index)).ToArray())));
        Reject<InvalidOperationException>(() => store.Commit(saved.Revision, campaign =>
        {
            campaign.CheckpointQuestInventory(new[] { Item("replacement") });
            campaign.Checkpoint(home, "{}", equipment, questProgressJson: "{\"stage\":99}");
            throw new InvalidOperationException("Interrupted quest transfer.");
        }));
        Check(File.ReadAllText(path + ".latest") == original && store.Load().QuestProgressJson == "{\"stage\":1}",
            "invalid graphs and failed changes cannot split quest ownership from its journal");
        saved = store.Commit(saved.Revision, campaign =>
        {
            campaign.CheckpointQuestInventory(new[] { quest[0] });
            campaign.Checkpoint(home, "{}", equipment, questProgressJson: "{\"handedIn\":true}");
        });
        Check(store.Load().QuestItems.Count == 1 && store.Load().QuestProgressJson == "{\"handedIn\":true}",
            "a hand-in can publish item removal and objective progress in one revision");

        saved = store.CommitTransitDeparture(saved.Revision, home, "{}", equipment, null, 100,
            "bigmap", "road", questProgressJson: "{\"stage\":2}", questItems: quest);
        var away = new WorldPosition { Map = "bigmap", X = 20, Y = 10, Z = 30 };
        original = File.ReadAllText(path + ".latest");
        Reject<InvalidDataException>(() => store.CommitTransitArrival(saved.Revision, away, "{}", equipment, null, 101,
            questItems: new[] { Item("quest-root") }));
        Reject<InvalidOperationException>(() => store.Commit(saved.Revision, campaign => campaign.CheckpointQuestInventory(quest)));
        Check(File.ReadAllText(path + ".latest") == original && store.Load().QuestItems.Count == 2,
            "arrival mismatch and pending-world edits cannot publish quest-object loss");
        saved = store.CommitTransitArrival(saved.Revision, away, "{}", equipment, null, 101, questItems: quest);
        Check(saved.QuestItems.Count == 2 && new SaveStore(path).Load().Position.Map == "bigmap",
            "transit preserves exact separate quest inventory through reload");
        Reject<InvalidOperationException>(() => store.CommitDeath(saved.Revision, away, equipment, 102, rules));
        original = File.ReadAllText(path + ".latest");
        using (var locked = new FileStream(path + ".latest", FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject<IOException>(() => store.CommitDeath(saved.Revision, away, equipment, 102, rules, destroyCarriedItems: true, questItems: quest));
        Check(File.ReadAllText(path + ".latest") == original && store.Load().QuestItems.Count == 2,
            "blocked death publication keeps quest items and journal together for retry");
        saved = store.CommitDeath(saved.Revision, away, equipment, 102, rules, destroyCarriedItems: true, questItems: quest);
        VerifyFresh(path);
        using (var restart = Process.Start(new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName,
            "verify-quest-inventory-restart \"" + path + "\"") { UseShellExecute = false, CreateNoWindow = true }))
        { restart.WaitForExit(); Check(restart.ExitCode == 0, "fresh-process quest loss recovery failed"); }
        original = File.ReadAllText(path + ".latest");
        Reject<InvalidDataException>(() => store.CommitRespawn(saved.Revision, home, "{}",
            new[] { Item("replacement-equipment") }, null, 103, questItems: quest));
        Check(File.ReadAllText(path + ".latest") == original && store.Load().PendingArrival.Kind == "respawn",
            "respawn cannot publish destroyed quest identities");
        var freshQuest = new[] { Item("replacement-quest-root") };
        using (var locked = new FileStream(path + ".latest", FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject<IOException>(() => store.CommitRespawn(saved.Revision, home, "{}",
                new[] { Item("replacement-equipment") }, null, 103, questItems: freshQuest));
        Check(File.ReadAllText(path + ".latest") == original, "failed respawn split replacement roots from pending death");
        saved = store.CommitRespawn(saved.Revision, home, "{}", new[] { Item("replacement-equipment") }, null, 103,
            questItems: freshQuest);
        Reject<InvalidDataException>(() => store.Commit(saved.Revision, campaign => campaign.CheckpointQuestInventory(quest)));
        Check(store.Load().QuestItems.Count == 1 && store.Load().QuestItems[0].Id == freshQuest[0].Id,
            "fresh intrinsic quest root persists and destroyed identities cannot reappear after base respawn");
        var firstDeath = new SaveStore(path + ".first-death").CommitDeath(0, home, equipment, 110, rules,
            initialSpawn: home, destroyCarriedItems: true, questItems: quest);
        Check(firstDeath.QuestItems.Count == 0 && firstDeath.PendingArrival.Kind == "respawn",
            "a death before the first living checkpoint still commits quest-object loss");
        Console.WriteLine("PASS: separate quest inventory identity, atomic journal/transit/death, blocked publication and fresh-process recovery. Core protocol only; no native quest pickup tested.");
    }

    private static void Check(bool valid, string message) { if (!valid) throw new Exception(message); }
    private static void Reject<T>(Action action) where T : Exception
    { try { action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
}
