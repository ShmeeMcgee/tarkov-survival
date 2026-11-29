using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using TarkovSurvival;

internal static class TraderPurchaseVerification
{
    private static ItemRecord Record(string id, string parent, string template, string state) =>
        new ItemRecord { Id = id, ParentId = parent, TemplateId = template, NativeStateJson = state, AddressJson = "{\"slot\":\"" + id + "\"}" };
    private static ItemRecord Money(string id, int count) => Record(id, "root", "rubles", count + ":cash-components");
    private static (int Count, string Components) ReadStack(ItemRecord item)
    {
        int split = item.NativeStateJson.IndexOf(':');
        return (int.Parse(item.NativeStateJson.Substring(0, split)), item.NativeStateJson.Substring(split + 1));
    }
    private static ItemRecord[] Before() => new[] { Record("root", null, "equipment", "1:equipment"), Money("cash-a", 300),
        Money("cash-b", 500), Record("carried-med", "root", "medical", "1:charges=8") };
    private static ItemRecord[] Products(string id = "purchased-gun") => new[] {
        Record(id, "root", "weapon", "1:durability=37.5;max=62.25"),
        Record("purchased-mag", id, "magazine", "1:condition=original"),
        Record("purchased-ammo", "purchased-mag", "ammo", "16:cartridge=original") };
    private static ItemRecord[] After(ItemRecord[] goods, int cash = 400) => new[] {
        Before()[0], Money("cash-b", cash), Before()[3] }.Concat(goods).ToArray();
    private static TraderOffer Offer(long price = 400) => new TraderOffer("field-trader", "basic-weapon", "weapon", "rubles", price);

    public static void VerifyFresh(string path)
    {
        var saved = new SaveStore(path).Load();
        Check(saved.Traders["field-trader"].Remaining["basic-weapon"] == 1 &&
            saved.Traders["field-trader"].PurchaseSequence == 1 && saved.PlayerItems.Count == 6 &&
            saved.PlayerItems.Single(item => item.Id == "cash-b").NativeStateJson == "400:cash-components" &&
            saved.PlayerItems.Single(item => item.Id == "purchased-gun").NativeStateJson == "1:durability=37.5;max=62.25" &&
            saved.PlayerItems.Single(item => item.Id == "purchased-ammo").ParentId == "purchased-mag" &&
            saved.QuestProgressJson == "{\"Quest\":\"Started\"}", "Fresh process lost stock, payment, native product graph or progression.");
    }

    public static void Run(string path, WorldPosition home)
    {
        var before = Before(); var goods = Products(); var after = After(goods);
        var payment = new[] { "cash-a", "cash-b" };
        TraderPurchase.Verify(Offer(), 1, before, after, goods, payment, ReadStack);
        var secondGoods = Products().Select(item => Record(item.Id + "-second",
            item.ParentId == "root" ? "root" : item.ParentId + "-second", item.TemplateId, item.NativeStateJson)).ToArray();
        var batch = goods.Concat(secondGoods).ToArray();
        TraderPurchase.Verify(Offer(), 2, before, new[] { before[0], before[3] }.Concat(batch).ToArray(), batch, payment, ReadStack);
        Reject<InvalidDataException>(() => TraderPurchase.Verify(Offer(), 1, before, After(goods, 401), goods, payment, ReadStack));
        Reject<InvalidDataException>(() => TraderPurchase.Verify(Offer(), 1, before, After(goods, 399), goods, payment, ReadStack));
        Reject<InvalidDataException>(() => TraderPurchase.Verify(Offer(), 1, before, after, goods, new[] { "cash-a", "cash-a" }, ReadStack));
        Reject<InvalidDataException>(() => TraderPurchase.Verify(Offer(), 1, before, after, goods, new[] { "root" }, ReadStack));
        Reject<InvalidDataException>(() => TraderPurchase.Verify(Offer(), 2, before, after, goods, payment, ReadStack));
        Reject<OverflowException>(() => TraderPurchase.Verify(Offer(long.MaxValue), 2, before, after, goods, payment, ReadStack));
        var changed = after.Select(item => item.Id == "carried-med" ? Record(item.Id, item.ParentId, item.TemplateId, "1:charges=7") : item).ToArray();
        Reject<InvalidDataException>(() => TraderPurchase.Verify(Offer(), 1, before, changed, goods, payment, ReadStack));
        changed = after.Select(item => item.Id == "purchased-ammo" ? Record(item.Id, item.ParentId, item.TemplateId, "30:cartridge=original") : item).ToArray();
        Reject<InvalidDataException>(() => TraderPurchase.Verify(Offer(), 1, before, changed, goods, payment, ReadStack));
        changed = after.Select(item => item.Id == "cash-b" ? Record(item.Id, item.ParentId, item.TemplateId, "400:altered-components") : item).ToArray();
        Reject<InvalidDataException>(() => TraderPurchase.Verify(Offer(), 1, before, changed, goods, payment, ReadStack));
        var reused = Products("cash-a");
        Reject<InvalidDataException>(() => TraderPurchase.Verify(Offer(), 1, before, After(reused), reused, payment, ReadStack));
        var cyclic = Products(); cyclic[1].ParentId = "purchased-ammo";
        Reject<InvalidDataException>(() => TraderPurchase.Verify(Offer(), 1, before, After(cyclic), cyclic, payment, ReadStack));
        var wrong = Before(); wrong[1].TemplateId = "dollars";
        Reject<InvalidDataException>(() => TraderPurchase.Verify(Offer(), 1, wrong, after, goods, payment, ReadStack));
        var currencyWithChild = before.Concat(new[] { Record("illegal-child", "cash-a", "object", "1:x") }).ToArray();
        Reject<InvalidDataException>(() => TraderPurchase.Verify(Offer(), 1, currencyWithChild, after, goods, payment, ReadStack));

        var store = new SaveStore(path);
        var saved = store.Commit(0, campaign =>
        {
            campaign.Start(home, "{}"); campaign.Checkpoint(home, "{}", before);
            campaign.RefreshTraderStock("field-trader", new Dictionary<string, int> { ["basic-weapon"] = 2 }, 60, 1000);
        });
        Func<long, Campaign> buy = revision => store.CommitObservedTraderPurchase(revision, Offer(), 1, 0, before, after,
            goods, payment, ReadStack, home, "{}", 100000, 1001, "{\"Quest\":\"Started\"}");
        var exact = File.ReadAllBytes(path + ".latest");
        using (var locked = new FileStream(path + ".latest", FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject<IOException>(() => buy(saved.Revision));
        Check(File.ReadAllBytes(path + ".latest").SequenceEqual(exact) && store.Load().Traders["field-trader"].Remaining["basic-weapon"] == 2 &&
            store.Load().PlayerItems.Count == 4 && store.Load().QuestProgressJson == null,
            "Blocked publication consumed payment, delivered products, stock or progression.");
        saved = buy(saved.Revision);
        VerifyFresh(path);
        Reject<InvalidOperationException>(() => buy(saved.Revision - 1));
        // Replaying the pre-purchase inventory cannot mint the same graph again.
        Reject<InvalidOperationException>(() => buy(saved.Revision));
        Reject<InvalidDataException>(() => store.CommitObservedTraderPurchase(saved.Revision, Offer(), 1, 1,
            before, after, goods, payment, ReadStack, home, "{}", 100000, 1002));

        var start = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName,
            "verify-trader-purchase-restart \"" + path + "\"") { UseShellExecute = false, CreateNoWindow = true };
        using (var child = Process.Start(start)) { child.WaitForExit(); Check(child.ExitCode == 0, "Fresh-process purchase restore failed."); }
        saved = store.Commit(saved.Revision, campaign => campaign.Checkpoint(home, "{}", after));
        Reject<InvalidOperationException>(() => buy(saved.Revision));
        saved = store.Commit(saved.Revision, campaign => campaign.RefreshTraderStock("field-trader",
            new Dictionary<string, int> { ["basic-weapon"] = 2 }, 60, 1061));
        Reject<InvalidOperationException>(() => buy(saved.Revision));
        Check(store.Load().Traders["field-trader"].PurchaseSequence == 1 &&
            store.Load().Traders["field-trader"].Remaining["basic-weapon"] == 2,
            "An autosave or restock reset the durable purchase sequence.");

        var collision = new SaveStore(path + ".collision");
        var baseline = collision.Commit(0, campaign =>
        {
            campaign.Start(home, "{}"); campaign.Checkpoint(home, "{}", before);
            campaign.RefreshTraderStock("field-trader", new Dictionary<string, int> { ["basic-weapon"] = 2 }, 60, 1000);
            campaign.Maps[home.Map].Buildings.Add(new Building { Id = "saved-box", Kind = "storage", Position = home,
                Items = new List<ItemRecord> { Record("purchased-gun", null, "weapon", "1:already-stored") } });
        });
        Reject<InvalidDataException>(() => collision.CommitObservedTraderPurchase(baseline.Revision, Offer(), 1, 0, before,
            after, goods, payment, ReadStack, home, "{}", 100000, 1001));
        Check(collision.Load().Revision == baseline.Revision && collision.Load().Traders["field-trader"].Remaining["basic-weapon"] == 2,
            "A duplicate product identity across saved storage charged stock.");
        baseline = collision.Commit(baseline.Revision, campaign => campaign.BeginTransit("bigmap", "road"));
        Reject<InvalidOperationException>(() => collision.CommitObservedTraderPurchase(baseline.Revision, Offer(), 1, 0,
            before, after, goods, payment, ReadStack, home, "{}", 100000, 1001));
        Console.WriteLine("PASS: trader purchase payment/product conservation, atomic stock/items/progression, blocked publication and fresh-process restore.");
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
}
