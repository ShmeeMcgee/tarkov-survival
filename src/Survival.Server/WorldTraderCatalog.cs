using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Utils;
using Path = System.IO.Path;

namespace TarkovSurvival.Server;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class WorldTraderRules
{
    public int Schema { get; set; }
    public string TraderId { get; set; } = "";
    public string CurrencyTemplate { get; set; } = "";
    public long RestockSeconds { get; set; }
    public List<WorldTraderOfferRules> Offers { get; set; } = [];
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class WorldTraderOfferRules
{
    public string Id { get; set; } = "";
    public string Template { get; set; } = "";
    public int MaximumStock { get; set; }
    public decimal HandbookPriceMultiplier { get; set; }
}

public sealed record WorldTraderOffer(string Id, string Template, int MaximumStock, long UnitPrice);
public sealed record WorldTraderCatalog(string TraderId, string CurrencyTemplate, long RestockSeconds, IReadOnlyList<WorldTraderOffer> Offers)
{
    // A quote remains valid only while the effective catalog is unchanged.
    // Canonical order ignores file formatting and offer display order; price,
    // stock, identity and schedule changes invalidate prepared transactions.
    public string PolicyId => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
        Schema = 1, TraderId, CurrencyTemplate, RestockSeconds,
        Offers = Offers.OrderBy(offer => offer.Id, StringComparer.Ordinal).ToArray()
    }))).ToLowerInvariant();

    // The eight camp traders (one map each; Storyteller removed Nov 25 - he has no Tarkov body model).
    // Therapist keeps world-traders.json; the others use world-traders-<id>.json.
    public static readonly HashSet<string> FieldTraders = new(StringComparer.Ordinal)
    {
        "54cb57776803fa99248b456e", "54cb50c76803fa8b248b4571", "579dc571d53a0658a154fbec", "58330581ace78e27b8b10cee",
        "5935c25fb3acc3127c3d8cd9", "5a7c2eca46aef81a7ca2145d", "5ac3b934156ae10c4430e83c", "5c0647fdd443bc2504c2d371",
    };

    public const decimal SellFraction = 0.35m;

    public static string PathFor(string folder, string traderId) =>
        Path.Combine(folder, traderId == "54cb57776803fa99248b456e" ? "world-traders.json" : "world-traders-" + traderId + ".json");

    public static WorldTraderCatalog Load(string path, IReadOnlyDictionary<MongoId, TemplateItem> templates, IEnumerable<HandbookItem> handbook)
    {
        var rules = JsonSerializer.Deserialize<WorldTraderRules>(File.ReadAllText(path)) ?? throw new InvalidDataException("Missing trader policy.");
        return Create(rules, templates, handbook);
    }

    public static WorldTraderCatalog Create(WorldTraderRules rules, IReadOnlyDictionary<MongoId, TemplateItem> templates, IEnumerable<HandbookItem> handbook)
    {
        bool NativeId(string value) => value != null && Regex.IsMatch(value, @"\A[a-f0-9]{24}\z", RegexOptions.CultureInvariant);
        if (rules.Schema != 1 || !FieldTraders.Contains(rules.TraderId) ||
            rules.CurrencyTemplate != "5449016a4bdc2d6f028b456f" || !NativeId(rules.TraderId) ||
            rules.RestockSeconds < 60 || rules.RestockSeconds > 86400 || rules.Offers is not { Count: > 0 and <= 16 } ||
            !templates.ContainsKey(new MongoId(rules.CurrencyTemplate)))
            throw new InvalidDataException("A field catalog requires a camp trader, native rubles, 1–16 offers and a 60–86400 second restock policy.");
        var values = handbook.Where(item => item.Price > 0).GroupBy(item => item.Id)
            .ToDictionary(group => group.Key, group => group.Single().Price!.Value);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var offers = new List<WorldTraderOffer>();
        foreach (var offer in rules.Offers)
        {
            if (offer == null || offer.Id == null || offer.Id.Length > 64 ||
                !Regex.IsMatch(offer.Id, @"\A[a-z0-9][a-z0-9_-]*\z", RegexOptions.CultureInvariant) || !ids.Add(offer.Id) ||
                !NativeId(offer.Template) || offer.Template == rules.CurrencyTemplate || offer.MaximumStock < 1 || offer.MaximumStock > 20 ||
                offer.HandbookPriceMultiplier < 1 || offer.HandbookPriceMultiplier > 100)
                throw new InvalidDataException("Invalid field-trader offer identity, template, stock limit or price multiplier.");
            var nativeId = new MongoId(offer.Template);
            if (!templates.TryGetValue(nativeId, out var template) || template.Properties == null || template.Properties.QuestItem == true ||
                !values.TryGetValue(nativeId, out var referencePrice))
                throw new InvalidDataException("The field offer requires an installed, priced, nonquest native item.");
            // Ammo packs are sold full (WorldTraderPresets), so their price includes the rounds inside: the box's own
            // handbook value is only the cardboard (1,000 for every pack).
            if (template.Parent.ToString() == "543be5cb4bdc2deb348b4568" && template.Properties.StackSlots?.FirstOrDefault() is { } stackSlot &&
                stackSlot.Properties?.Filters?.FirstOrDefault()?.Filter?.FirstOrDefault() is { } round && values.TryGetValue(round, out var roundPrice))
                referencePrice += roundPrice * (int)(stackSlot.MaxCount ?? 0);
            long price = checked((long)decimal.Ceiling(checked((decimal)referencePrice * offer.HandbookPriceMultiplier)));
            if (price <= 0) throw new InvalidDataException("Invalid native handbook price.");
            offers.Add(new WorldTraderOffer(offer.Id, offer.Template, offer.MaximumStock, price));
        }
        return new WorldTraderCatalog(rules.TraderId, rules.CurrencyTemplate, rules.RestockSeconds, offers.AsReadOnly());
    }
}

public sealed record WorldTraderCatalogRequest(string? TraderId) : IRequestData;
public sealed record WorldTraderCatalogResponse(bool Available, string? Reason, WorldTraderCatalog? Catalog);

// Read-only policy/price discovery. This does not replenish stock, accept payment,
// deliver items or expose normal menu trading. Campaign ownership stays in the
// durable client transaction until a live native commerce adapter is verified.
[Injectable]
public sealed class WorldTraderCatalogRouter(JsonUtil json, SaveServer saves, TemplateTable templates) : StaticRouter(json,
[
    new RouteAction<WorldTraderCatalogRequest>("/survival/trader/catalog", (_, request, id, _, cancellation) =>
    {
        cancellation.ThrowIfCancellationRequested();
        WorldTraderCatalogResponse response;
        try
        {
            if (!SurvivalEdition.Matches(saves.GetProfile(id)?.ProfileInfo?.Edition))
                response = new(false, "Survival profile required.", null);
            else if (request.TraderId == null || !WorldTraderCatalog.FieldTraders.Contains(request.TraderId))
                response = new(false, "This field trader is unavailable.", null);
            else
            {
                string path = WorldTraderCatalog.PathFor(Path.GetDirectoryName(typeof(WorldTraderCatalogRouter).Assembly.Location)!, request.TraderId);
                response = File.Exists(path)
                    ? new(true, null, WorldTraderCatalog.Load(path, templates.Items, templates.Handbook.Items))
                    : new(false, "This trader has no field supplies.", null);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        { response = new(false, "The field catalog is unavailable; check the profile and trader policy.", null); }
        return ValueTask.FromResult(json.Serialize(response)!);
    })
]);

// Selling at a camp (2026-11-23): unit buy-back prices for carried items, a fixed fraction of the native
// handbook value (camps pay little; buying back costs far more). Currency, quest and unpriced items are 0 (unsellable).
public sealed record WorldTraderSellQuoteRequest(string? TraderId, string[]? Templates, int Standing = 0) : IRequestData;
public sealed record WorldTraderSellQuoteResponse(bool Available, string? Reason, Dictionary<string, long>? Prices,
    string[]? Wanted = null, decimal WantedMultiplier = 1m, long WantedSecondsLeft = 0, decimal StandingBonusPerLevel = 0m);

[Injectable]
public sealed class WorldTraderSellQuoteRouter(JsonUtil json, SaveServer saves, TemplateTable templates) : StaticRouter(json,
[
    new RouteAction<WorldTraderSellQuoteRequest>("/survival/trader/sellquote", (_, request, id, _, cancellation) =>
    {
        cancellation.ThrowIfCancellationRequested();
        WorldTraderSellQuoteResponse response;
        try
        {
            if (!SurvivalEdition.Matches(saves.GetProfile(id)?.ProfileInfo?.Edition))
                response = new(false, "Survival profile required.", null);
            else if (request.TraderId == null || !WorldTraderCatalog.FieldTraders.Contains(request.TraderId) || request.Templates == null || request.Templates.Length > 128)
                response = new(false, "Ask a camp trader for up to 128 item types.", null);
            else
            {
                var values = templates.Handbook.Items.Where(item => item.Price > 0).GroupBy(item => item.Id.ToString())
                    .ToDictionary(group => group.Key, group => group.First().Price!.Value, StringComparer.Ordinal);
                var prices = new Dictionary<string, long>(StringComparer.Ordinal);
                // Wanted board: this trader pays more for a few rotating items (WantedBoard.cs, wanted-board.json).
                var board = WantedBoard.For(Path.GetDirectoryName(typeof(WorldTraderSellQuoteRouter).Assembly.Location)!, request.TraderId,
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                decimal standing = 1m + board.StandingBonusPerLevel * Math.Clamp(request.Standing, 0, WantedBoard.MaximumStanding);
                foreach (string template in request.Templates.Distinct(StringComparer.Ordinal))
                {
                    long price = 0;
                    if (template != "5449016a4bdc2d6f028b456f" && values.TryGetValue(template, out var reference) &&
                        templates.Items.TryGetValue(new MongoId(template), out var native) && native.Properties?.QuestItem != true)
                        price = Math.Max(1, (long)Math.Floor((decimal)reference * Math.Min(WantedBoard.MaximumShare, WorldTraderCatalog.SellFraction * standing *
                            (board.Wanted.Contains(template, StringComparer.Ordinal) ? board.Multiplier : 1m))));
                    prices[template] = price;
                }
                response = new(true, null, prices, board.Wanted, board.Multiplier, board.SecondsLeft, board.StandingBonusPerLevel);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        { response = new(false, "Selling is unavailable: " + error.Message, null); }
        return ValueTask.FromResult(json.Serialize(response)!);
    })
]);