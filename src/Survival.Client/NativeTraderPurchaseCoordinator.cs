using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BepInEx.Logging;
using Comfort.Common;
using Diz.Jobs;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Preparing native models/resources never debits
    // money. The final native mutation remains one synchronous, reversible batch.
    internal sealed class NativeTraderPurchaseCoordinator : IDisposable
    {
        private readonly GameWorld world;
        private readonly Player actor;
        private readonly NativeCheckpointProbe checkpoint;
        private readonly NativeWorldTraderTasks contact;
        private readonly ManualLogSource log;
        private readonly CancellationTokenSource lifetime;
        private bool disposed, running;
        internal bool IsBusy => running;

        internal NativeTraderPurchaseCoordinator(GameWorld world, Player actor, NativeCheckpointProbe checkpoint,
            NativeWorldTraderTasks contact, ManualLogSource log)
        {
            NativeTraderPurchasePrototype.RequireCurrent(world, actor, contact, () => true);
            if (checkpoint == null) throw new ArgumentNullException(nameof(checkpoint));
            if (log == null) throw new ArgumentNullException(nameof(log));
            this.world = world; this.actor = actor; this.checkpoint = checkpoint; this.contact = contact; this.log = log;
            lifetime = new CancellationTokenSource();
        }

        internal Task<NativeTraderPurchasePrototype.Outcome> Buy(string offerId, int quantity) => BuyCore(offerId, quantity, null);

        internal Task<NativeTraderPurchasePrototype.Outcome> BuyQuoted(NativeTraderCatalogSnapshot displayed, string offerId, int quantity) =>
            displayed == null ? Task.FromResult(Failure("Review the current field offer before buying.")) : BuyCore(offerId, quantity, displayed);

        private async Task<NativeTraderPurchasePrototype.Outcome> BuyCore(string offerId, int quantity, NativeTraderCatalogSnapshot displayed)
        {
            if (disposed || running) return Failure("The field purchase is closed or already preparing.");
            if (quantity < 1 || quantity > 16) return Failure("Choose a supported purchase quantity.");
            running = true;
            var cancellation = lifetime.Token;
            try
            {
                var quoted = await NativeTraderCatalogClient.Fetch(world, actor, contact, cancellation);
                if (displayed != null && !displayed.SamePolicy(quoted))
                    return Failure("The field quote changed. Review the current offer before buying.");
                var selection = quoted.Offers.SingleOrDefault(offer => offer.Id == offerId);
                if (selection == null || quantity > selection.MaximumStock) return Failure("The selected field quantity is unavailable.");
                var offer = quoted.Quote(offerId);
                var campaign = NativeCheckpointProbe.OpenStore(actor.ProfileId).Load();
                if (campaign == null) return Failure("Wait for the living-world checkpoint before buying.");
                var available = campaign.PreviewTraderStock(quoted.TraderId, quoted.StockLimits,
                    quoted.RestockSeconds, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                if (available.Remaining[offerId] < quantity) return Failure("The selected field stock is unavailable.");
                // This advisory read does not reserve stock or publish a restock.
                // Execute checks the durable ledger again after preparation.
                var factory = Singleton<ItemFactory>.Instance;
                var preset = await FetchPreset(offer.ProductTemplate);
                var products = new Item[quantity];
                for (int index = 0; index < products.Length; index++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    products[index] = (preset != null ? FromPreset(factory, preset, offer.ProductTemplate) : null)
                        ?? factory.CreateItem(factory.NextId, offer.ProductTemplate, null);
                }
                var resources = products.SelectMany(item => new[] { item.Prefab, item.UsePrefab })
                    .Where(key => key != null && key != ResourceKey.EmptyResourceKey).Distinct().ToArray();
                await Singleton<ObjectsFactory>.Instance.LoadBundlesAndCreatePools(ObjectsFactory.PoolsCategory.Raid,
                    ObjectsFactory.AssemblyType.Local, resources, JobYieldPriority.General, null, ObjectsFactory.DefaultCancellationToken);
                cancellation.ThrowIfCancellationRequested();
                // Fetch through the same scoped session after resource preparation.
                // Changed effective quotes require a new deliberate purchase.
                var refreshed = await NativeTraderCatalogClient.Fetch(world, actor, contact, cancellation);
                if (!quoted.SamePolicy(refreshed)) return Failure("The field quote changed. Review the current offer before buying.");
                cancellation.ThrowIfCancellationRequested();
                int frame = Time.frameCount;
                return NativeTraderPurchasePrototype.Execute(world, actor, checkpoint, offer, quantity,
                    refreshed.StockLimits, refreshed.RestockSeconds, products, contact,
                    () => !cancellation.IsCancellationRequested && quoted.SamePolicy(refreshed) && Time.frameCount == frame, log);
            }
            catch (OperationCanceledException) { return Failure("The field purchase was cancelled before submission."); }
            catch (Exception error)
            {
                log.LogWarning("Field purchase preparation rejected: " + error.GetBaseException().Message);
                return Failure("The field purchase could not be prepared.");
            }
            finally { running = false; }
        }

        private static NativeTraderPurchasePrototype.Outcome Failure(string reason) =>
            new NativeTraderPurchasePrototype.Outcome { Error = reason, RequiresRestart = NativeTraderPurchasePrototype.RequiresRecovery };

        internal void CancelPending()
        {
            try { lifetime.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            // Existing SPT/asset requests may finish; their continuations check
            // this captured token and scope before any native money/item effects.
            CancelPending(); lifetime.Dispose();
        }

        // Gear sold at camps must arrive complete (armour with native inserts, guns with parts): the server returns
        // the game's default preset for the template; the tree is rebuilt with fresh IDs (not found-in-raid).
        internal static async System.Threading.Tasks.Task<Newtonsoft.Json.Linq.JArray> FetchPreset(string template)
        {
            try
            {
                string reply = await SPT.Common.Http.RequestHandler.PostJsonAsync("/survival/trader/presets", "{\"Templates\":[\"" + template + "\"]}");
                var root = Newtonsoft.Json.Linq.JObject.Parse(reply);
                return (bool?)root["Available"] == true ? root["Presets"]?[template] as Newtonsoft.Json.Linq.JArray : null;
            }
            catch { return null; }
        }

        internal static Item FromPreset(ItemFactory factory, Newtonsoft.Json.Linq.JArray preset, string template)
        {
            var copy = (Newtonsoft.Json.Linq.JArray)preset.DeepClone();
            var ids = new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Newtonsoft.Json.Linq.JObject row in copy) ids[(string)row["_id"]] = MongoID.Generate(false).ToString();
            string rootId = null;
            foreach (Newtonsoft.Json.Linq.JObject row in copy)
            {
                row["_id"] = ids[(string)row["_id"]];
                string parent = (string)row["parentId"];
                if (parent != null && ids.TryGetValue(parent, out var mapped)) row["parentId"] = mapped;
                else { rootId = (string)row["_id"]; row.Remove("parentId"); row.Remove("slotId"); row.Remove("location"); }
                (row["upd"] as Newtonsoft.Json.Linq.JObject)?.Remove("SpawnedInSession");
            }
            if (rootId == null) return null;
            var flat = Newtonsoft.Json.JsonConvert.DeserializeObject<JsonType.FlatItem[]>(copy.ToString(Newtonsoft.Json.Formatting.None), EftJsonConverters.SerializerSettings);
            var restored = factory.FlatItemsToTree(flat, true);
            return restored.Items.TryGetValue(rootId, out var item) && item != null && item.TemplateId.ToString() == template ? item : null;
        }
    }
}
