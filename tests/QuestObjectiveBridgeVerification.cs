// Core verification for Survival quest objective bridges. Args: <temp dir> <survival.json> <survival-bridges.json>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TarkovSurvival;

internal static class QuestObjectiveBridgeVerification
{
    private static int Main(string[] args)
    {
        Directory.CreateDirectory(args[0]);
        var rules = Rules.Load(args[1]);
        var all = QuestObjectiveBridge.Load(args[2]);
        Check(all.Count == 14, "all exported bridge objectives load (150 quests, 8 traders)");
        // User policy (2026-11-22): no build quests at all. The export must contain travel bridges only.
        Check(all.All(o => o.Type == "visit_map"), "export has no construction or base-network objectives (travel only)");
        Check(all.All(o => o.Map != null && o.Count == 1), "every exported travel objective names one destination");

        foreach (var bad in new[] {
            "[{\"questId\":\"zz\",\"conditionId\":\"aaaaaaaaaaaaaaaaaaaaaaaa\",\"objective\":{\"type\":\"visit_map\",\"map\":\"Woods\",\"count\":1}}]",
            "[{\"questId\":\"aaaaaaaaaaaaaaaaaaaaaaaa\",\"conditionId\":\"bbbbbbbbbbbbbbbbbbbbbbbb\",\"objective\":{\"type\":\"build_place\",\"kind\":\"wall\",\"map\":\"laboratory\",\"count\":1}}]",
            "[{\"questId\":\"aaaaaaaaaaaaaaaaaaaaaaaa\",\"conditionId\":\"bbbbbbbbbbbbbbbbbbbbbbbb\",\"objective\":{\"type\":\"build_place\",\"kind\":\"castle\",\"map\":\"Woods\",\"count\":1}}]",
            "[{\"questId\":\"aaaaaaaaaaaaaaaaaaaaaaaa\",\"conditionId\":\"bbbbbbbbbbbbbbbbbbbbbbbb\",\"objective\":{\"type\":\"own_base\",\"maps\":[\"Woods\",\"Factory\"],\"requiredKinds\":[\"storage\"]}}]",
            "[{\"questId\":\"aaaaaaaaaaaaaaaaaaaaaaaa\",\"conditionId\":\"bbbbbbbbbbbbbbbbbbbbbbbb\",\"objective\":{\"type\":\"kill_boss\",\"map\":\"Woods\",\"count\":1}}]",
            "[{\"questId\":\"aaaaaaaaaaaaaaaaaaaaaaaa\",\"conditionId\":\"bbbbbbbbbbbbbbbbbbbbbbbb\",\"objective\":{\"type\":\"visit_map\",\"map\":\"Woods\",\"count\":1}},{\"questId\":\"aaaaaaaaaaaaaaaaaaaaaaaa\",\"conditionId\":\"BBBBBBBBBBBBBBBBBBBBBBBB\",\"objective\":{\"type\":\"visit_map\",\"map\":\"Woods\",\"count\":1}}]" })
        {
            string file = Path.Combine(args[0], Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(file, bad);
            Reject(() => QuestObjectiveBridge.Load(file));
        }
        Console.WriteLine("PASS: rejected malformed id, Labs construction, unknown kind, non-build base map, unsupported type and duplicate condition");

        // Real saved base built through Core placement APIs.
        var store = new BaseMarkerStore(Path.Combine(args[0], "markers"), "6afe813185e3293368e87de4");
        long time = 1000;
        for (int tree = 0; tree < 3; tree++)
            for (int hit = 0; hit < 6; hit++) store.StrikeTree("Woods", "tree-" + tree, time++, rules, out _, out _);
        Check(store.LoadWood() == 30, "six hits on each of three trees yield 30 wood");
        var counts = new Func<string, IReadOnlyDictionary<string, int>>(map => QuestObjectiveBridge.PieceCounts(store, map));
        // Construction support stays in Core (synthetic objective) even though the shipped campaign no longer uses it.
        var foundation = new BridgeObjective("aaaaaaaaaaaaaaaaaaaaaaaa", "eeeeeeeeeeeeeeeeeeeeeeee", "build_place", "Woods", "foundation", 1, new string[0], new string[0]);
        var visitShore = new BridgeObjective("aaaaaaaaaaaaaaaaaaaaaaaa", "bbbbbbbbbbbbbbbbbbbbbbbb", "visit_map", "Shoreline", null, 1, new string[0], new string[0]);
        var network = new BridgeObjective("aaaaaaaaaaaaaaaaaaaaaaaa", "cccccccccccccccccccccccc", "own_base", null, null, 0, new[] { "Woods" }, new[] { "foundation", "bedroll" });
        var walls = new BridgeObjective("aaaaaaaaaaaaaaaaaaaaaaaa", "dddddddddddddddddddddddd", "build_place", "woods", "wall", 2, new string[0], new string[0]);
        Check(QuestObjectiveBridge.Desired(foundation, counts, "Woods", 0) == 0 && QuestObjectiveBridge.Desired(network, counts, "Woods", 0) == 0,
            "nothing built yet: construction and base objectives stay at zero");
        var at = new WorldPosition { Map = "Woods", X = 10, Y = 0, Z = 10 };
        Check(store.TryPlaceFoundation(at, rules, out _, out int left) && left == 18, "a native-rule foundation costs 12 wood");
        Check(QuestObjectiveBridge.Desired(foundation, counts, "Shoreline", 0) == 1, "existing owned foundation counts toward a construction objective from another map");
        Check(QuestObjectiveBridge.Desired(network, counts, "Woods", 0) == 0, "base network still needs its bedroll");
        Check(store.TryCraftBedroll(new WorldPosition { Map = "Woods", X = 20, Y = 0, Z = 20 }, rules, out _, out string reason), "bedroll crafted: " + reason);
        Check(QuestObjectiveBridge.Desired(network, counts, "Woods", 0) == 1, "foundation plus bedroll completes the Woods base-network objective");
        Check(QuestObjectiveBridge.Desired(walls, counts, "Woods", 0) == 0, "lower-case map ids resolve to the saved Woods base");
        Check(QuestObjectiveBridge.Desired(visitShore, counts, "Woods", 0) == 0 && QuestObjectiveBridge.Desired(visitShore, counts, "shoreline", 0) == 1 &&
            QuestObjectiveBridge.Desired(visitShore, counts, "Woods", 1) == 1, "travel credits on arrival and stays credited after leaving");
        Check(QuestObjectiveBridge.PieceCounts(store, "Lighthouse").Values.All(v => v == 0), "other maps report no pieces");
        Console.WriteLine("Core-only: native counters, quest controller and game transit are not exercised here.");
        return 0;
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        catch (System.Runtime.Serialization.SerializationException) { return; }
        throw new Exception("FAILED: malformed bridge accepted");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("FAILED: " + message);
        Console.WriteLine("PASS: " + message);
    }
}
