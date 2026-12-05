using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using BepInEx.Configuration;
using BepInEx.Logging;
using EFT;
using EFT.InputSystem;
using EFT.InventoryLogic;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // The world stays active; purchases use displayed quotes and native inventory.
    internal sealed class NativeTraderShop : IDisposable
    {
        private readonly ConfigEntry<bool> enabled;
        private readonly NativeWorldTraderTasks contact;
        private readonly NativeCheckpointProbe checkpoint;
        private readonly ManualLogSource log;
        // Chosen quantities are remembered per trader and offer for the whole game session (clamped to what is in stock).
        private static readonly Dictionary<string, int> quantities = new Dictionary<string, int>(StringComparer.Ordinal);
        // Buy-list order: 0 = as the trader lists it, 1 = name, 2 = cheapest first, 3 = in stock first.
        internal static int SortMode;
        private static readonly string[] SortNames = { "Sort: trader", "Sort: name", "Sort: price", "Sort: in stock" };
        internal static int IconsDrawnForQa => SurvivalIcons.Drawn;

        private static string Wait(long seconds)
        {
            seconds = Math.Max(0, seconds);
            return seconds >= 3600 ? (seconds / 3600) + "h " + (seconds % 3600 / 60) + "m" : seconds >= 60 ? (seconds / 60) + "m " + (seconds % 60).ToString("00") + "s" : seconds + "s";
        }

        private string RestockText()
        {
            if (stock?.NextRestockAt == null) return null;
            long at = stock.NextRestockAt.Value, left = at - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return "Restock in " + Wait(left) + " (" + DateTimeOffset.FromUnixTimeSeconds(at).ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture) + ")";
        }
        private GameWorld world;
        private Player actor;
        private NativeTraderPurchaseCoordinator coordinator;
        private CancellationTokenSource lifetime;
        private NativeTraderCatalogSnapshot catalog;
        private NativeTraderCatalogSnapshot presented;
        private TraderStockPreview stock;
        private NativeTraderShopInput input;
        private InputTree tree;
        private GUIStyle text, button;
        private Vector2 scroll;
        private int generation;
        private long settingsEpoch, openedEpoch;
        private bool loading, disposed;
        private float nextStockCheck;
        private string status;
        // Sell tab (2026-11-23): server-quoted buy-back prices per template for carried items.
        private bool selling, sellLoading;
        private Dictionary<string, long> sellPrices = new Dictionary<string, long>(StringComparer.Ordinal);
        // Wanted board (Dec 3): what this trader pays extra for right now, from the server's sell quote.
        private string[] wanted = new string[0]; private float wantedMultiplier = 1f; private float wantedUntil;
        internal string[] WantedForQa => wanted; internal float WantedMultiplierForQa => wantedMultiplier;
        private Vector2 sellScroll;
        // Barter page (Dec 4): swaps from barters.json for this trader, run through the crafting pipeline.
        private bool bartering, barterBusy; private Vector2 barterScroll; private float nextBarterCheck;
        private readonly Dictionary<NativeCrafting.Recipe, string> barterMissing = new Dictionary<NativeCrafting.Recipe, string>();
        internal static int Barters;   // QA counter
        private float standingBonus;   // per rank, from the server's sell quote (0 until the Sell page has asked)
        internal string StandingForQa => actor == null ? null : TraderStanding.Describe(actor.ProfileId, contact.ShopTrader, standingBonus);
        internal bool IsOpen => !ReferenceEquals(actor, null);

        internal NativeTraderShop(ConfigFile config, NativeWorldTraderTasks contact, NativeCheckpointProbe checkpoint, ManualLogSource log)
        {
            this.contact = contact; this.checkpoint = checkpoint; this.log = log;
            enabled = config.Bind("WorldTraders", "EnableFieldSupplies", true,
                "Trader camps sell supplies (with their tasks under the Tasks button). Turn off to open tasks directly.");
            enabled.SettingChanged += OnSettingChanged;
        }

        private void OnSettingChanged(object sender, EventArgs args)
        {
            // A config reload may occur off-thread. Invalidate/cancel managed
            // requests here; remove Unity input nodes on the next main-thread tick.
            Interlocked.Increment(ref settingsEpoch);
            try { lifetime?.Cancel(); } catch (ObjectDisposedException) { }
            coordinator?.CancelPending();
        }

        internal bool AvailableFor(Player buyer) => !disposed && enabled.Value && buyer?.Profile != null && SurvivalProfile.Matches(buyer.ProfileId);

        internal bool TryOpen(GameWorld current, Player buyer, string traderId)
        {
            if (!AvailableFor(buyer) || IsOpen || contact == null) return false;
            contact.SelectShop(traderId);
            if (contact.CanPurchaseAtContact(current, buyer) != true) return false;
            bool opened = OpenAdmitted(current, buyer);
            if (opened) SurvivalFeedback.Sound(EFT.UI.EUISoundType.MenuTraderPress);
            return opened;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool OpenAdmitted(GameWorld current, Player buyer)
        {
            long epoch = Interlocked.Read(ref settingsEpoch);
            try
            {
                coordinator = new NativeTraderPurchaseCoordinator(current, buyer, checkpoint, contact, log);
                tree = GameObject.Find("___Input")?.GetComponent<InputTree>();
                if (tree == null) throw new InvalidOperationException("The native input tree is unavailable.");
                input = new GameObject("Survival Trader Input").AddComponent<NativeTraderShopInput>();
                input.Blocking = true; tree.Add(input);
                world = current; actor = buyer; lifetime = new CancellationTokenSource(); generation++;
                openedEpoch = epoch;
                if (Interlocked.Read(ref settingsEpoch) != epoch) { Close(); return false; }
                scroll = Vector2.zero; buyer.Move(Vector2.zero);
                Refresh(false); return true;
            }
            catch (Exception error) { log?.LogWarning("Supply menu could not open: " + error.Message); Close(); return false; }
        }

        internal void Update()
        {
            if (!IsOpen) return;
            if (!AvailableFor(actor) || openedEpoch != Interlocked.Read(ref settingsEpoch) ||
                contact.CanPurchaseAtContact(world, actor) != true || Input.GetKeyDown(KeyCode.Escape))
            { Close(); return; }
            if (!loading && catalog != null && Time.realtimeSinceStartup >= nextStockCheck && !NativeTraderPurchasePrototype.RequiresRecovery)
            { nextStockCheck = Time.realtimeSinceStartup + 1; RefreshStock(); }
        }

        private void RefreshStock()
        {
            try
            {
                var saved = NativeCheckpointProbe.OpenStore(actor.ProfileId).Load();
                stock = saved?.PreviewTraderStock(catalog.TraderId, catalog.StockLimits, catalog.RestockSeconds,
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            }
            catch (Exception error) { stock = null; status = "Supplies are temporarily unavailable."; log?.LogWarning("Supply stock preview failed: " + error.Message); }
        }

        private async void Refresh(bool keepStatus)
        {
            if (!IsOpen || loading || coordinator.IsBusy) return;
            int request = generation;
            var current = world; var buyer = actor; var cancellation = lifetime.Token;
            loading = true; if (!keepStatus) status = "Checking supplies…";
            try
            {
                var fetched = await NativeTraderCatalogClient.Fetch(current, buyer, contact, cancellation);
                if (!IsOpen || generation != request) return;
                catalog = fetched; RefreshStock(); if (!keepStatus && stock != null) status = null;
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (IsOpen && generation == request) { catalog = null; stock = null; status = "Supplies are temporarily unavailable. Try Refresh."; log?.LogWarning("Supply catalog failed: " + error.Message); }
            }
            finally { if (generation == request) loading = false; }
        }

        private long KnownRubles()
        {
            var controller = actor.InventoryController;
            return controller.Inventory.Equipment.GetAllItems().Where(item => item.TemplateId.ToString() == NativeTraderCatalogSnapshot.Rubles &&
                ReferenceEquals(item.Owner, controller) && item.StackObjectsCount > 0 &&
                controller.SearchController.GetObserverItemState(item, item.CurrentAddress) == EObserverItemState.Known)
                .Sum(item => (long)item.StackObjectsCount);
        }

        private static string NameOf(NativeTraderCatalogOffer offer)
        {
            string key = offer.Template + " Name", value = key.Localized();
            return string.IsNullOrEmpty(value) || value == key ? offer.Id : value;
        }

        internal void Draw()
        {
            if (!IsOpen) return;
            if (text == null) { text = new GUIStyle(GUI.skin.label) { fontSize = 16, wordWrap = true }; button = new GUIStyle(GUI.skin.button) { fontSize = 16 }; }
            float width = Mathf.Min(680, Screen.width - 32), height = Mathf.Min(620, Screen.height - 32);
            var bounds = new Rect((Screen.width - width) * .5f, (Screen.height - height) * .5f, width, height);
            int depth = GUI.depth; var tint = GUI.color;
            GUI.depth = -1000; GUI.color = new Color(.055f, .06f, .055f, 1); GUI.DrawTexture(bounds, Texture2D.whiteTexture); GUI.color = tint;
            try
            {
                if (Event.current.type == EventType.Repaint) presented = catalog;
                GUI.ModalWindow(0x534c5452, bounds, id => DrawPage(width, height), NativeTraderRoster.NameOf(contact.ShopTrader) + " — Supplies");
            }
            finally { GUI.depth = depth; GUI.color = tint; }
        }

        // Successful trades read green, refusals and failures red, everything else neutral.
        private GUIStyle StatusStyle(string message) =>
            message.StartsWith("Purchased", StringComparison.Ordinal) || message.StartsWith("Sold", StringComparison.Ordinal) || message.StartsWith("Traded", StringComparison.Ordinal) ? SurvivalSkin.GoodText :
            message.IndexOf("fail", StringComparison.OrdinalIgnoreCase) >= 0 || message.IndexOf("could not", StringComparison.OrdinalIgnoreCase) >= 0 ||
            message.IndexOf("not enough", StringComparison.OrdinalIgnoreCase) >= 0 || message.IndexOf("can't", StringComparison.OrdinalIgnoreCase) >= 0 || message.IndexOf("unavailable", StringComparison.OrdinalIgnoreCase) >= 0 ? SurvivalSkin.BadText : text;

        private void DrawPage(float width, float height)
        {
            long rubles = KnownRubles(); bool idle = !loading && !coordinator.IsBusy && !NativeTraderPurchasePrototype.RequiresRecovery;
            GUI.Label(new Rect(20, 32, width - 40, 28), "Roubles carried: " + rubles.ToString("N0", CultureInfo.CurrentCulture) + " ₽", SurvivalSkin.Header);
            GUI.Label(new Rect(20, 62, width - 40, 24), "Leave room in your bags for purchases. The world keeps running while you trade.", SurvivalSkin.Hint);
            string standing = actor == null ? null : TraderStanding.Describe(actor.ProfileId, contact.ShopTrader, standingBonus);
            if (standing != null) GUI.Label(new Rect(20, 86, width - 40, 24), standing, SurvivalSkin.Hint);
            bool oldEnabled = GUI.enabled; GUI.enabled = oldEnabled && idle;
            if (GUI.Button(new Rect(20, 120, 122, 32), "Tasks", button))
            { var current = world; var buyer = actor; string trader = contact.ShopTrader; Close(); contact.OpenFor(current, buyer, trader); GUI.enabled = oldEnabled; return; }
            if (GUI.Button(new Rect(150, 120, 122, 32), "Refresh", button)) { if (selling) RefreshSellPrices(); else Refresh(false); }
            if (GUI.Button(new Rect(280, 120, 122, 32), selling ? "Buy" : "Sell", button)) { selling = !selling; bartering = false; status = null; if (selling) RefreshSellPrices(); }
            if (GUI.Button(new Rect(410, 120, 122, 32), bartering ? "Shop" : "Barter", button)) { bartering = !bartering; selling = false; status = null; nextBarterCheck = 0; }
            GUI.enabled = oldEnabled;
            string restock = RestockText();
            if (restock != null) GUI.Label(new Rect(width - 300, 34, 280, 26), restock, SurvivalSkin.Hint);
            if (bartering) { DrawBarter(width, height, oldEnabled && idle); return; }
            if (selling) { DrawSell(width, height, oldEnabled && idle); return; }
            if (GUI.Button(new Rect(540, 120, Math.Max(100, width - 560), 32), SortNames[SortMode], button)) { SortMode = (SortMode + 1) % SortNames.Length; SurvivalFeedback.Sound(EFT.UI.EUISoundType.MenuDropdownSelect); }
            var shown = catalog;
            int count = shown?.Offers.Count ?? 0;
            int Left(NativeTraderCatalogOffer candidate) => stock != null && stock.Remaining.TryGetValue(candidate.Id, out var remaining) ? remaining : 0;
            var ordered = shown == null ? new List<NativeTraderCatalogOffer>() :
                SortMode == 1 ? shown.Offers.OrderBy(NameOf, StringComparer.CurrentCultureIgnoreCase).ToList() :
                SortMode == 2 ? shown.Offers.OrderBy(candidate => candidate.UnitPrice).ToList() :
                SortMode == 3 ? shown.Offers.OrderBy(candidate => Left(candidate) > 0 ? 0 : 1).ThenBy(NameOf, StringComparer.CurrentCultureIgnoreCase).ToList() :
                shown.Offers.ToList();
            scroll = GUI.BeginScrollView(new Rect(12, 164, width - 24, height - 280), scroll, new Rect(0, 0, width - 48, Math.Max(1, count * 100)));
            try
            {
                if (shown != null)
                    for (int index = 0; index < ordered.Count; index++)
                    {
                        var offer = ordered[index]; float y = index * 100;
                        int available = Left(offer);
                        int maximum = Math.Min(16, Math.Min(offer.MaximumStock, available));
                        string key = contact.ShopTrader + "|" + offer.Id;
                        int quantity = quantities.TryGetValue(key, out var chosen) ? Math.Max(1, Math.Min(chosen, Math.Max(1, maximum))) : 1;
                        GUI.Box(new Rect(0, y - 4, width - 48, 90), GUIContent.none, SurvivalSkin.Row);
                        SurvivalIcons.Draw(new Rect(8, y + 2, 72, 72), offer.Template);
                        GUI.Label(new Rect(88, y, width - 360, 28), NameOf(offer), SurvivalSkin.Header);
                        GUI.Label(new Rect(width - 270, y, 210, 28), offer.UnitPrice.ToString("N0", CultureInfo.CurrentCulture) + " ₽ each", SurvivalSkin.Price);
                        string soldOut = stock?.NextRestockAt != null ? "Sold out - back in " + Wait(stock.NextRestockAt.Value - DateTimeOffset.UtcNow.ToUnixTimeSeconds()) : "Sold out";
                        GUI.Label(new Rect(width - 270, y + 40, 210, 28), available > 0 ? "In stock: " + available : soldOut, available > 0 ? SurvivalSkin.Hint : SurvivalSkin.BadText);
                        GUI.enabled = oldEnabled && idle && maximum > 0;
                        if (GUI.Button(new Rect(88, y + 36, 36, 34), "−", button)) quantity = Math.Max(1, quantity - 1);
                        GUI.Label(new Rect(130, y + 40, 44, 28), quantity.ToString(CultureInfo.CurrentCulture), text);
                        if (GUI.Button(new Rect(170, y + 36, 36, 34), "+", button)) quantity = Math.Min(Math.Max(1, maximum), quantity + 1);
                        quantities[key] = quantity;
                        bool validPrice = offer.UnitPrice <= long.MaxValue / quantity;
                        long due = validPrice ? offer.UnitPrice * quantity : long.MaxValue;
                        GUI.enabled = oldEnabled && idle && shown.SamePolicy(presented) && stock != null && quantity <= available && validPrice && rubles >= due;
                        if (GUI.Button(new Rect(214, y + 36, width - 498, 34), "Buy — " + due.ToString("N0", CultureInfo.CurrentCulture) + " ₽", button)) Purchase(shown, offer, quantity);
                        GUI.enabled = oldEnabled;
                    }
            }
            finally { GUI.enabled = oldEnabled; GUI.EndScrollView(); }
            if (status != null) GUI.Label(new Rect(20, height - 106, width - 40, 48), status, StatusStyle(status));
            if (GUI.Button(new Rect(width * .5f - 90, height - 48, 180, 32), "Back", button)) Close();
        }

        private List<Item> Sellables() => actor == null ? new List<Item>() :
            actor.InventoryController.Inventory.Equipment.GetAllItems().Where(item => NativeTraderSale.Sellable(actor, item)).ToList();

        private void DrawSell(float width, float height, bool idle)
        {
            var items = Sellables();
            float top = 164;
            if (wanted.Length > 0 && wantedMultiplier > 1.01f)
            {
                float left = wantedUntil - Time.realtimeSinceStartup;
                if (left <= 0 && !sellLoading) RefreshSellPrices();   // the board has changed: ask again
                GUI.Label(new Rect(20, 158, width - 40, 26), "Wanted now (pays x" + wantedMultiplier.ToString("0.#", CultureInfo.CurrentCulture) + "): " +
                    string.Join(", ", wanted.Select(NativeCrafting.ItemName)) + (left > 0 ? "  -  changes in " + Mathf.Max(1, Mathf.CeilToInt(left / 60f)) + " min" : ""), SurvivalSkin.GoodText);
                top = 190;
            }
            sellScroll = GUI.BeginScrollView(new Rect(12, top, width - 24, height - 116 - top), sellScroll, new Rect(0, 0, width - 48, Math.Max(1, items.Count * 48)));
            bool oldEnabled = GUI.enabled;
            try
            {
                if (items.Count == 0) GUI.Label(new Rect(8, 0, width - 72, 60), "Nothing to sell. Traders buy searched, loose items from your pockets, rig or bag - not weapons with parts or filled containers.", SurvivalSkin.Hint);
                for (int index = 0; index < items.Count; index++)
                {
                    var item = items[index]; float y = index * 48;
                    int count = Math.Max(1, item.StackObjectsCount);
                    long unit = sellPrices.TryGetValue(item.TemplateId.ToString(), out var quoted) ? quoted : -1;
                    bool isWanted = wantedMultiplier > 1.01f && Array.IndexOf(wanted, item.TemplateId.ToString()) >= 0;
                    string label = item.ShortName.Localized() + (count > 1 ? " ×" + count : "") + (isWanted ? "   - WANTED" : "");
                    GUI.Box(new Rect(0, y, width - 48, 42), GUIContent.none, SurvivalSkin.Row);
                    SurvivalIcons.Draw(new Rect(6, y + 3, 36, 36), item);
                    GUI.Label(new Rect(50, y + 7, width - 350, 28), label, isWanted ? SurvivalSkin.GoodText : text);
                    GUI.enabled = oldEnabled && idle && !sellLoading && unit > 0;
                    string price = unit < 0 ? "…" : unit == 0 ? "Not wanted" : "Sell — " + (unit * count).ToString("N0", CultureInfo.CurrentCulture) + " ₽";
                    if (GUI.Button(new Rect(width - 284, y + 4, 228, 34), price, button)) Sell(item, unit);
                    GUI.enabled = oldEnabled;
                }
            }
            finally { GUI.enabled = oldEnabled; GUI.EndScrollView(); }
            if (status != null) GUI.Label(new Rect(20, height - 106, width - 40, 48), status, StatusStyle(status));
            if (GUI.Button(new Rect(width * .5f - 90, height - 48, 180, 32), "Back", button)) Close();
        }

        private void DrawBarter(float width, float height, bool idle)
        {
            var offers = TraderBarters.For(NativeTraderRoster.NameOf(contact.ShopTrader), log);
            bool wood = offers.Any(offer => TraderBarters.WoodFor(offer) > 0); const float top = 0;
            if (Time.realtimeSinceStartup >= nextBarterCheck)
            {
                if (wood) { try { woodCarried = WoodStore(actor).LoadWood(); } catch (Exception) { woodCarried = 0; } }
                nextBarterCheck = Time.realtimeSinceStartup + .5f; barterMissing.Clear();
                foreach (var offer in offers) { try { barterMissing[offer] = StandingProblem(offer) ?? WoodProblem(offer) ?? NativeCrafting.Missing(actor, offer); } catch (Exception) { barterMissing[offer] = "Unavailable"; } }
            }
            GUI.Label(new Rect(20, 158, width - 40, 26), "Swap salvage and barter goods for supplies. No roubles needed.", SurvivalSkin.Hint);
            barterScroll = GUI.BeginScrollView(new Rect(12, 190, width - 24, height - 306), barterScroll, new Rect(0, 0, width - 48, Math.Max(1, top + offers.Count * 100)));
            bool oldEnabled = GUI.enabled;
            try
            {
                if (offers.Count == 0) GUI.Label(new Rect(8, 0, width - 72, 60), TraderBarters.LoadProblem ?? "This trader has nothing to swap right now.", SurvivalSkin.Hint);
                for (int index = 0; index < offers.Count; index++)
                {
                    var offer = offers[index]; float y = top + index * 100;
                    barterMissing.TryGetValue(offer, out string missing);
                    GUI.Box(new Rect(0, y - 4, width - 48, 90), GUIContent.none, SurvivalSkin.Row);
                    SurvivalIcons.Draw(new Rect(8, y + 2, 72, 72), offer.Product);
                    GUI.Label(new Rect(88, y, width - 360, 28), (offer.Count > 1 ? offer.Count + " x " : "") + NativeCrafting.ItemName(offer.Product) +
                        (TraderStanding.Enabled && TraderBarters.StandingFor(offer) > 0 ? "  -  " + TraderStanding.RankName(TraderBarters.StandingFor(offer)) + " offer" : ""), SurvivalSkin.Header);
                    GUI.Label(new Rect(88, y + 30, width - 360, 26), "Give: " + string.Join(", ", (TraderBarters.WoodFor(offer) > 0 ? new[] { TraderBarters.WoodFor(offer) + " wood" } : new string[0]).Concat(offer.Ingredients.Select(part => part.Count + " x " + NativeCrafting.ItemName(part.Template)))), text);
                    GUI.Label(new Rect(88, y + 56, width - 360, 26), missing == null ? "You have everything for this." : missing, missing == null ? SurvivalSkin.GoodText : SurvivalSkin.Hint);
                    GUI.enabled = oldEnabled && idle && !barterBusy && missing == null;
                    if (GUI.Button(new Rect(width - 264, y + 22, 200, 40), "Trade", button)) _ = Barter(offer);
                    GUI.enabled = oldEnabled;
                }
            }
            finally { GUI.enabled = oldEnabled; GUI.EndScrollView(); }
            if (status != null) GUI.Label(new Rect(20, height - 106, width - 40, 48), status, StatusStyle(status));
            if (GUI.Button(new Rect(width * .5f - 90, height - 48, 180, 32), "Back", button)) Close();
        }

        private int woodCarried;
        private static TarkovSurvival.BaseMarkerStore WoodStore(Player player) =>
            new TarkovSurvival.BaseMarkerStore(System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "base-markers"), player.ProfileId);

        // Firewood barters: an offer may also take carried wood (a counter, not an item).
        private string WoodProblem(NativeCrafting.Recipe offer)
        {
            int need = TraderBarters.WoodFor(offer);
            return need <= 0 || woodCarried >= need ? null : "Needs " + need + " wood (you carry " + woodCarried + ").";
        }

        // Offers marked with a standing rank are only for players this trader knows well enough (standing off = open to all).
        private string StandingProblem(NativeCrafting.Recipe offer)
        {
            int need = TraderBarters.StandingFor(offer);
            if (need <= 0 || !TraderStanding.Enabled || actor == null) return null;
            int have = TraderStanding.Rank(actor.ProfileId, contact.ShopTrader);
            return have >= need ? null : "Needs " + TraderStanding.RankName(need) + " standing (yours: " + TraderStanding.RankName(have) + ").";
        }

        internal async System.Threading.Tasks.Task<string> Barter(NativeCrafting.Recipe offer)
        {
            if (!IsOpen || barterBusy || loading || coordinator.IsBusy) return null;
            string locked = StandingProblem(offer);
            if (locked != null) { status = locked; SurvivalFeedback.Sound(EFT.UI.EUISoundType.ErrorMessage); return locked; }
            barterBusy = true; int request = generation; var buyer = actor;
            int woodCost = TraderBarters.WoodFor(offer); bool woodTaken = false, done = false; var woodStore = woodCost > 0 ? WoodStore(buyer) : null;
            try
            {
                // Wood is taken first, all or nothing, and given back in the finally block if the swap does not go through.
                if (woodCost > 0)
                {
                    string short1 = NativeCrafting.Missing(buyer, offer);
                    if (short1 != null) { status = short1; SurvivalFeedback.Sound(EFT.UI.EUISoundType.ErrorMessage); return short1; }
                    if (!woodStore.TrySpendWood(woodCost, out int left))
                    {
                        woodCarried = left; string shortWood = "Needs " + woodCost + " wood (you carry " + left + ").";
                        status = shortWood; SurvivalFeedback.Sound(EFT.UI.EUISoundType.ErrorMessage); return shortWood;
                    }
                    woodTaken = true;
                }
                var result = await NativeCrafting.Craft(world, buyer, checkpoint, offer, () => IsOpen && generation == request && actor == buyer, log);
                done = result.ok;
                string name = (offer.Count > 1 ? offer.Count + " x " : "") + NativeCrafting.ItemName(offer.Product);
                string said = result.ok ? "Traded for " + name + "." : result.message.Replace("crafted", "traded").Replace("Crafting", "Trading");
                if (result.ok)
                {
                    Barters++;
                    string rank = TraderStanding.Earn(buyer.ProfileId, contact.ShopTrader, 0, true);
                    if (rank != null) said += "  " + NativeTraderRoster.NameOf(contact.ShopTrader) + " now sees you as: " + rank + ".";
                }
                if (IsOpen && generation == request) { status = said; nextBarterCheck = 0; }
                SurvivalFeedback.Sound(result.ok ? EFT.UI.EUISoundType.TradeOperationComplete : EFT.UI.EUISoundType.ErrorMessage);
                return said;
            }
            finally
            {
                if (woodTaken && !done) { try { woodStore.GrantWood(woodCost); } catch (Exception error) { log?.LogError("Barter: could not give " + woodCost + " wood back: " + error.Message); } }
                barterBusy = false;
            }
        }

        private async void RefreshSellPrices()
        {
            if (!IsOpen || sellLoading) return;
            int request = generation; sellLoading = true;
            try
            {
                var templates = Sellables().Select(item => item.TemplateId.ToString()).Distinct().Take(128).ToArray();
                if (templates.Length == 0) sellPrices.Clear();
                string body = new Newtonsoft.Json.Linq.JObject { ["TraderId"] = contact.ShopTrader, ["Templates"] = new Newtonsoft.Json.Linq.JArray(templates), ["Standing"] = TraderStanding.Rank(actor.ProfileId, contact.ShopTrader) }.ToString(Newtonsoft.Json.Formatting.None);
                var reply = Newtonsoft.Json.Linq.JObject.Parse(await SPT.Common.Http.RequestHandler.PostJsonAsync("/survival/trader/sellquote", body));
                if (!IsOpen || generation != request) return;
                if (reply["Available"]?.Type != Newtonsoft.Json.Linq.JTokenType.Boolean || !(bool)reply["Available"]) { status = "Selling is unavailable right now."; return; }
                var prices = new Dictionary<string, long>(StringComparer.Ordinal);
                foreach (var pair in (Newtonsoft.Json.Linq.JObject)reply["Prices"]) prices[pair.Key] = Math.Max(0, (long)pair.Value);
                sellPrices = prices;
                wanted = reply["Wanted"] is Newtonsoft.Json.Linq.JArray list ? list.Select(entry => (string)entry).Where(entry => !string.IsNullOrEmpty(entry)).ToArray() : new string[0];
                standingBonus = reply["StandingBonusPerLevel"] != null ? (float)reply["StandingBonusPerLevel"] : 0f;
                wantedMultiplier = reply["WantedMultiplier"] != null ? (float)reply["WantedMultiplier"] : 1f;
                wantedUntil = Time.realtimeSinceStartup + (reply["WantedSecondsLeft"] != null ? (long)reply["WantedSecondsLeft"] : 0L);
            }
            catch (Exception error) { if (IsOpen && generation == request) { status = "Selling is unavailable right now."; log?.LogWarning("Sell quote failed: " + error.Message); } }
            finally { if (generation == request) sellLoading = false; }
        }

        private void Sell(Item item, long unitPrice)
        {
            if (!IsOpen || loading || sellLoading || coordinator.IsBusy) return;
            long total = unitPrice * Math.Max(1, item.StackObjectsCount); string seller = actor.ProfileId, buyer = contact.ShopTrader;
            status = NativeTraderSale.Execute(world, actor, checkpoint, item, unitPrice, contact, log);
            if (status != null && status.StartsWith("Sold", StringComparison.Ordinal))
            {
                string rank = TraderStanding.Earn(seller, buyer, total, false);
                if (rank != null) status += "  " + NativeTraderRoster.NameOf(buyer) + " now sees you as: " + rank + ".";
            }
            SurvivalFeedback.Sound(status != null && status.StartsWith("Sold", StringComparison.Ordinal) ? EFT.UI.EUISoundType.TradeOperationComplete : EFT.UI.EUISoundType.ErrorMessage);
            RefreshSellPrices();
        }

        // Quoted sale for private QA: sells the first sellable item of a template at the server price.
        internal string SellForQa(string template)
        {
            var item = Sellables().FirstOrDefault(candidate => candidate.TemplateId.ToString() == template);
            if (item == null || !sellPrices.TryGetValue(template, out long unit) || unit <= 0) return "no sellable " + template + " (prices " + sellPrices.Count + ")";
            Sell(item, unit); return status;
        }

        private async void Purchase(NativeTraderCatalogSnapshot displayed, NativeTraderCatalogOffer offer, int quantity)
        {
            if (!IsOpen || loading || coordinator.IsBusy || catalog == null || openedEpoch != Interlocked.Read(ref settingsEpoch)) return;
            int request = generation; var current = coordinator;
            status = "Completing purchase…";
            try
            {
                var outcome = await current.BuyQuoted(displayed, offer.Id, quantity);
                if (!(outcome.Published && outcome.EventsCompleted)) log?.LogWarning("Supply purchase of " + offer.Id + " failed: " + outcome.Error);
                if (!IsOpen || generation != request) return;
                if (outcome.RequiresRestart) status = "Your save needs to recover. Quit the game, start it again and press Continue Survival.";
                else if (outcome.Published && outcome.EventsCompleted) { status = "Purchased " + NameOf(offer) + " ×" + quantity + "."; SurvivalFeedback.Sound(EFT.UI.EUISoundType.TradeOperationComplete); }
                else if (outcome.Error?.StartsWith("The field quote changed", StringComparison.Ordinal) == true) status = "Offers changed. Review the refreshed list before buying.";
                else if (outcome.Error?.StartsWith("Not enough carried currency", StringComparison.Ordinal) == true)
                    status = "Not enough money for that. Sell something first, or bring money from your storage box.";
                else if (outcome.Error?.IndexOf("known carried currency", StringComparison.Ordinal) >= 0)
                    status = "Not enough money you have searched. Money inside a bag you haven't searched yet doesn't count - search it, then buy again.";
                else if (outcome.RollbackVerified) status = "Purchase failed and your items were restored. Check space and try again.";
                else status = "Purchase could not be prepared. Check supplies and try again.";
                if (!(outcome.Published && outcome.EventsCompleted)) SurvivalFeedback.Sound(EFT.UI.EUISoundType.ErrorMessage);
                if (!outcome.RequiresRestart) Refresh(true);
            }
            catch (Exception error)
            { if (IsOpen && generation == request) { status = "Purchase unavailable. Close and try again."; log?.LogWarning("Supply purchase failed: " + error.Message); } }
        }

        internal void Close()
        {
            generation++;
            lifetime?.Cancel(); lifetime?.Dispose(); lifetime = null;
            coordinator?.Dispose(); coordinator = null;
            if (!ReferenceEquals(input, null)) ReleaseInput();
            input = null; tree = null; world = null; actor = null; catalog = null; presented = null; stock = null; loading = false;
            selling = false; bartering = false; sellLoading = false; sellPrices.Clear();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void ReleaseInput()
        {
            if (input == null) return;
            input.Blocking = false;
            if (tree != null) tree.Remove(input);
            UnityEngine.Object.Destroy(input.gameObject);
        }

        public void Dispose() { if (disposed) return; disposed = true; enabled.SettingChanged -= OnSettingChanged; Close(); }
    }

    internal sealed class NativeTraderShopInput : InputNode
    {
        internal bool Blocking;
        public override ECursorResult ShouldLockCursor() => Blocking ? ECursorResult.ShowCursor : ECursorResult.Ignore;
        public override ETranslateResult TranslateCommand(ECommand command) => Blocking ? ETranslateResult.BlockAll : ETranslateResult.Ignore;
        public override void TranslateAxes(ref float[] axes) { if (Blocking && axes != null) Array.Clear(axes, 0, axes.Length); }
    }
}
