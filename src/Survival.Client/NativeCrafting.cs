using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BepInEx.Logging;
using Comfort.Common;
using Diz.Jobs;
using EFT;
using EFT.InventoryLogic;
using Newtonsoft.Json;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Workbench crafting (Dec 3, feature idea 3 - recipes need Shmees): at your base workbench, turn carried parts into
    // something else. Recipes are the game's own hideout ones (workbench, medstation, lavatory), chosen for survival and
    // kept in BepInEx/config/TarkovSurvival/recipes.json, which is written once with the defaults below and can then be
    // edited (or emptied) freely. Ingredients come from your carried bags, rig and pockets only - never from a worn
    // slot, the gun in your hands, or a container that still holds something - and must be known (searched). Meds and
    // food must be unused. Tools are needed but kept. A craft is one native batch on the main thread: staging, removals
    // and placement are all reversible until the count check passes; then the change is published and saved. A save is
    // taken before the batch, so a crash at any point can only bring back the ingredients, never duplicate anything.
#pragma warning disable 0649 // recipe fields are filled by JSON
    internal static class NativeCrafting
    {
        internal sealed class Part { public string Template; public int Count = 1; public string Note; }
        internal sealed class Recipe
        {
            public string Name; public string Product; public int Count = 1;
            public List<Part> Ingredients = new List<Part>(); public List<Part> Tools = new List<Part>();
            public bool Power;   // needs a running generator within its range of you (recipes-powered.json)
            public bool Complete;   // gear arrives assembled from the game's default preset (guns with parts, armour with inserts): barters
        }

        // Powered recipes (Dec 3, generator and power - need Shmees): kept in their own file, recipes-powered.json, so
        // an edited recipes.json is never touched. Each needs a running generator in reach as well as its parts.
        private const string PoweredDefaults = @"[
            {""Name"": ""7.62x39mm BP gzh"", ""Product"": ""59e0d99486f7744a32234762"", ""Count"": 60, ""Power"": true, ""Ingredients"": [{""Template"": ""5d6fc87386f77449db3db94e"", ""Count"": 1, ""Note"": ""Hawk""}, {""Template"": ""5d6fc78386f77449d825f9dc"", ""Count"": 1, ""Note"": ""Eagle""}], ""Tools"": []},
            {""Name"": ""5.45x39mm BT gs"", ""Product"": ""56dff061d2720bb5668b4567"", ""Count"": 120, ""Power"": true, ""Ingredients"": [{""Template"": ""590c5a7286f7747884343aea"", ""Count"": 2, ""Note"": ""Kite""}], ""Tools"": []},
            {""Name"": ""Rechargeable battery"", ""Product"": ""590a358486f77429692b2790"", ""Count"": 1, ""Power"": true, ""Ingredients"": [{""Template"": ""5672cb304bdc2dc2088b456a"", ""Count"": 2, ""Note"": ""D Size battery""}, {""Template"": ""5c06779c86f77426e00dd782"", ""Count"": 1, ""Note"": ""Wires""}], ""Tools"": []},
            {""Name"": ""Canister with purified water"", ""Product"": ""5d1b33a686f7742523398398"", ""Count"": 1, ""Power"": true, ""Ingredients"": [{""Template"": ""5d1b385e86f774252167b98a"", ""Count"": 1, ""Note"": ""Water filter""}, {""Template"": ""5448fee04bdc2dbc018b4567"", ""Count"": 2, ""Note"": ""Water""}], ""Tools"": []}
]";
        private static string PoweredPath => Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "recipes-powered.json");

        private const string Defaults = @"[
            {""Name"": ""Aseptic bandage"", ""Product"": ""544fb25a4bdc2dfb738b4567"", ""Count"": 6, ""Ingredients"": [{""Template"": ""5e2af47786f7746d404f3aaa"", ""Count"": 1, ""Note"": ""Fleece""}], ""Tools"": []},
            {""Name"": ""Salewa first aid kit"", ""Product"": ""544fb45d4bdc2dee738b4568"", ""Count"": 1, ""Ingredients"": [{""Template"": ""590c661e86f7741e566b646a"", ""Count"": 2, ""Note"": ""Car""}, {""Template"": ""5e831507ea0a7c419c2f9bd9"", ""Count"": 2, ""Note"": ""Esmarch""}], ""Tools"": []},
            {""Name"": ""IFAK individual first aid kit"", ""Product"": ""590c678286f77426c9660122"", ""Count"": 2, ""Ingredients"": [{""Template"": ""5d1b3a5d86f774252167ba22"", ""Count"": 2, ""Note"": ""Meds""}, {""Template"": ""5751a25924597722c463c472"", ""Count"": 2, ""Note"": ""Bandage""}, {""Template"": ""5e831507ea0a7c419c2f9bd9"", ""Count"": 1, ""Note"": ""Esmarch""}], ""Tools"": []},
            {""Name"": ""Morphine injector"", ""Product"": ""544fb3f34bdc2d03748b456a"", ""Count"": 1, ""Ingredients"": [{""Template"": ""5d1b3a5d86f774252167ba22"", ""Count"": 1, ""Note"": ""Meds""}, {""Template"": ""544fb37f4bdc2dee738b4567"", ""Count"": 1, ""Note"": ""Analgin""}, {""Template"": ""5d1b3f2d86f774253763b735"", ""Count"": 1, ""Note"": ""Syringe""}], ""Tools"": []},
            {""Name"": ""AI-2 medkit"", ""Product"": ""5755356824597772cb798962"", ""Count"": 3, ""Ingredients"": [{""Template"": ""5d1b3a5d86f774252167ba22"", ""Count"": 1, ""Note"": ""Meds""}], ""Tools"": []},
            {""Name"": ""Aluminum splint"", ""Product"": ""5af0454c86f7746bf20992e8"", ""Count"": 2, ""Ingredients"": [{""Template"": ""5ab8e4ed86f7742d8e50c7fa"", ""Count"": 1, ""Note"": ""MF-UN""}], ""Tools"": [{""Template"": ""5d40419286f774318526545f"", ""Note"": ""MScissors""}]},
            {""Name"": ""Gunpowder \""Hawk\"""", ""Product"": ""5d6fc87386f77449db3db94e"", ""Count"": 3, ""Ingredients"": [{""Template"": ""590c5a7286f7747884343aea"", ""Count"": 1, ""Note"": ""Kite""}, {""Template"": ""5d6fc78386f77449d825f9dc"", ""Count"": 1, ""Note"": ""Eagle""}, {""Template"": ""57347b8b24597737dd42e192"", ""Count"": 1, ""Note"": ""Matches""}], ""Tools"": []},
            {""Name"": ""Bundle of wires"", ""Product"": ""5c06779c86f77426e00dd782"", ""Count"": 8, ""Ingredients"": [{""Template"": ""59e36c6f86f774176c10a2a7"", ""Count"": 2, ""Note"": ""Cord""}], ""Tools"": []},
            {""Name"": ""Power cord"", ""Product"": ""59e36c6f86f774176c10a2a7"", ""Count"": 2, ""Ingredients"": [{""Template"": ""57347cd0245977445a2d6ff1"", ""Count"": 2, ""Note"": ""T-Plug""}, {""Template"": ""5c06779c86f77426e00dd782"", ""Count"": 2, ""Note"": ""Wires""}, {""Template"": ""5734795124597738002c6176"", ""Count"": 1, ""Note"": ""Tape""}], ""Tools"": []},
            {""Name"": ""T-Shaped plug"", ""Product"": ""57347cd0245977445a2d6ff1"", ""Count"": 1, ""Ingredients"": [{""Template"": ""590c31c586f774245e3141b2"", ""Count"": 1, ""Note"": ""Nails""}, {""Template"": ""59e36c6f86f774176c10a2a7"", ""Count"": 1, ""Note"": ""Cord""}], ""Tools"": []},
            {""Name"": ""Scav backpack"", ""Product"": ""56e335e4d2720b6c058b456d"", ""Count"": 1, ""Ingredients"": [{""Template"": ""5e2af41e86f774755a234b67"", ""Count"": 1, ""Note"": ""Cordura""}, {""Template"": ""5734795124597738002c6176"", ""Count"": 1, ""Note"": ""Tape""}], ""Tools"": []},
            {""Name"": ""Ripstop fabric"", ""Product"": ""5e2af4a786f7746d3f3c3400"", ""Count"": 2, ""Ingredients"": [{""Template"": ""572b7adb24597762ae139821"", ""Count"": 3, ""Note"": ""Scav Vest""}], ""Tools"": [{""Template"": ""61bf83814088ec1a363d7097"", ""Note"": ""Krasavch.""}]},
            {""Name"": ""Aramid fiber fabric"", ""Product"": ""5e2af4d286f7746d4159f07a"", ""Count"": 2, ""Ingredients"": [{""Template"": ""5648a7494bdc2d9d488b4583"", ""Count"": 1, ""Note"": ""PACA""}], ""Tools"": [{""Template"": ""544fb5454bdc2df8738b456a"", ""Note"": ""MultiTool""}]},
            {""Name"": ""Magnet"", ""Product"": ""590a391c86f774385a33c404"", ""Count"": 1, ""Ingredients"": [{""Template"": ""590a386e86f77429692b27ab"", ""Count"": 1, ""Note"": ""HDD""}], ""Tools"": [{""Template"": ""590c2d8786f774245b1f03f3"", ""Note"": ""Scdr.""}]},
            {""Name"": ""RGD-5 hand grenade"", ""Product"": ""5448be9a4bdc2dfd2f8b456a"", ""Count"": 6, ""Ingredients"": [{""Template"": ""60391b0fb847c71012789415"", ""Count"": 2, ""Note"": ""TP-200""}, {""Template"": ""5e2af51086f7746d3f3c3402"", ""Count"": 3, ""Note"": ""Fuze""}], ""Tools"": []},
            {""Name"": ""9x18mm PMM PstM gzh"", ""Product"": ""57371aab2459775a77142f22"", ""Count"": 140, ""Ingredients"": [{""Template"": ""590c5a7286f7747884343aea"", ""Count"": 1, ""Note"": ""Kite""}], ""Tools"": []}
]";

        private static List<Recipe> cached; private static DateTime cachedStamp, cachedPoweredStamp;
        internal static string LoadProblem;
        private static string RecipesPath => Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "recipes.json");

        internal static IReadOnlyList<Recipe> Recipes(ManualLogSource log)
        {
            try
            {
                foreach (var (path, defaults) in new[] { (RecipesPath, Defaults), (PoweredPath, PoweredDefaults) })
                    if (!File.Exists(path))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        File.WriteAllText(path, JsonConvert.SerializeObject(JsonConvert.DeserializeObject<List<Recipe>>(defaults), Formatting.Indented));
                    }
                var stamp = File.GetLastWriteTimeUtc(RecipesPath); var poweredStamp = File.GetLastWriteTimeUtc(PoweredPath);
                if (cached != null && stamp == cachedStamp && poweredStamp == cachedPoweredStamp) return cached;
                var loaded = JsonConvert.DeserializeObject<List<Recipe>>(File.ReadAllText(RecipesPath)) ?? new List<Recipe>();
                foreach (var powered in JsonConvert.DeserializeObject<List<Recipe>>(File.ReadAllText(PoweredPath)) ?? new List<Recipe>())
                    if (powered != null) { powered.Power = true; loaded.Add(powered); }
                cached = loaded.Where(r => r != null && !string.IsNullOrEmpty(r.Product) && r.Count >= 1 && r.Count <= 500 &&
                    r.Ingredients != null && r.Ingredients.Count > 0 && r.Ingredients.All(i => i != null && !string.IsNullOrEmpty(i.Template) && i.Count >= 1 && i.Count <= 50))
                    .Select(r => { r.Tools = r.Tools ?? new List<Part>(); return r; }).ToList();
                cachedStamp = stamp; cachedPoweredStamp = poweredStamp; LoadProblem = null;
                return cached;
            }
            catch (Exception error)
            {
                LoadProblem = "recipes.json could not be read: " + error.GetBaseException().Message;
                log?.LogWarning("Crafting: " + LoadProblem);
                return cached ?? new List<Recipe>();
            }
        }

        internal static string ItemName(string template) => EFT.LocalizationExtensions.Localized(template + " Name", null);

        // Carried, known, loose items that may be used up: in a grid (bag, rig, pocket), not in the held item, not a
        // container with anything in it, meds and food unused.
        internal static IEnumerable<Item> Usable(Player actor, string template)
        {
            var controller = actor.InventoryController;
            var held = actor.HandsController?.Item;
            var heldTree = held == null ? new HashSet<Item>() : new HashSet<Item>(held.GetAllItems());
            foreach (var item in controller.Inventory.Equipment.GetAllItems())
            {
                if (item == null || item.TemplateId.ToString() != template || heldTree.Contains(item)) continue;
                if (!(item.CurrentAddress?.Container is Grid)) continue;
                if (!ReferenceEquals(item.Owner, controller)) continue;
                if (controller.SearchController.GetObserverItemState(item, item.CurrentAddress) != EObserverItemState.Known) continue;
                if (item is CompoundItem compound && compound.GetAllItems().Skip(1).Any()) continue;
                if (item is Meds meds && meds.MedKitComponent != null && meds.MedKitComponent.HpResource < meds.MedKitComponent.MaxHpResource) continue;
                if (item is FoodDrink food && food.FoodDrinkComponent != null && food.FoodDrinkComponent.HpPercent < food.FoodDrinkComponent.MaxResource) continue;
                yield return item;
            }
        }

        internal static int Units(Player actor, string template) => Usable(actor, template).Sum(item => Math.Max(1, item.StackObjectsCount));

        internal static bool HasTool(Player actor, string template)
        {
            var controller = actor.InventoryController;
            return controller.Inventory.Equipment.GetAllItems().Any(item => item != null && item.TemplateId.ToString() == template &&
                controller.SearchController.GetObserverItemState(item, item.CurrentAddress) == EObserverItemState.Known);
        }

        // null when it can be made now, otherwise what is missing.
        internal static string Missing(Player actor, Recipe recipe)
        {
            var lacking = new List<string>();
            foreach (var part in recipe.Ingredients)
            {
                int have = Units(actor, part.Template);
                if (have < part.Count) lacking.Add(ItemName(part.Template) + " (" + have + "/" + part.Count + ")");
            }
            foreach (var tool in recipe.Tools)
                if (!HasTool(actor, tool.Template)) lacking.Add(ItemName(tool.Template) + " (tool)");
            if (recipe.Power && !Generator.PoweredAt(actor.Position)) lacking.Add("power (a running generator within " + Mathf.RoundToInt(Generator.Current?.Range ?? 25f) + " m)");
            return lacking.Count == 0 ? null : "Needs " + string.Join(", ", lacking);
        }

        private static int CarriedUnits(Player actor, string template) => actor.InventoryController.Inventory.Equipment.GetAllItems()
            .Where(item => item != null && item.TemplateId.ToString() == template).Sum(item => Math.Max(1, item.StackObjectsCount));

        internal static bool Faulted { get; private set; }
        private static bool busy;

        // Prepares the product (async: native resources), then runs the synchronous batch. Returns a message for the
        // player; ok=true when the craft is published and saved (or its save is queued with the checkpoint).
        internal static async Task<(bool ok, string message)> Craft(GameWorld world, Player actor, NativeCheckpointProbe checkpoint,
            Recipe recipe, Func<bool> stillValid, ManualLogSource log)
        {
            if (busy || Faulted) return (false, Faulted ? "Crafting is paused until you restart the game." : "Already crafting.");
            busy = true;
            try
            {
                string missing = Missing(actor, recipe);
                if (missing != null) return (false, missing + ".");
                var factory = Singleton<ItemFactory>.Instance;
                var products = new List<Item>();
                int left = recipe.Count;
                Newtonsoft.Json.Linq.JArray preset = null; bool askedPreset = false;
                while (left > 0)
                {
                    var item = factory.CreateItem(factory.NextId, recipe.Product, null);
                    if (recipe.Complete && item.StackMaxSize <= 1)
                    {
                        if (!askedPreset) { askedPreset = true; preset = await NativeTraderPurchaseCoordinator.FetchPreset(recipe.Product); }
                        if (preset != null) item = NativeTraderPurchaseCoordinator.FromPreset(factory, preset, recipe.Product) ?? item;
                    }
                    int size = Math.Max(1, item.StackMaxSize);
                    int take = Math.Min(left, size);
                    if (size > 1) item.StackObjectsCount = take; else take = 1;
                    products.Add(item); left -= take;
                    if (products.Count > 40) throw new InvalidOperationException("Recipe output too large.");
                }
                var resources = products.SelectMany(item => item.GetAllItems()).SelectMany(item => new[] { item.Prefab, item.UsePrefab })
                    .Where(key => key != null && key != ResourceKey.EmptyResourceKey).Distinct().ToArray();
                await Singleton<ObjectsFactory>.Instance.LoadBundlesAndCreatePools(ObjectsFactory.PoolsCategory.Raid,
                    ObjectsFactory.AssemblyType.Local, resources, JobYieldPriority.General, null, ObjectsFactory.DefaultCancellationToken);
                if (!stillValid()) return (false, "Crafting cancelled.");
                return Execute(world, actor, checkpoint, recipe, products, stillValid, log);
            }
            catch (Exception error)
            {
                log.LogWarning("Crafting preparation failed: " + error.GetBaseException().Message);
                return (false, "That could not be crafted just now. Nothing was used.");
            }
            finally { busy = false; }
        }

        private static (bool ok, string message) Execute(GameWorld world, Player actor, NativeCheckpointProbe checkpoint,
            Recipe recipe, List<Item> products, Func<bool> stillValid, ManualLogSource log)
        {
            if (SynchronizationContext.Current?.GetType().FullName != "UnityEngine.UnitySynchronizationContext")
                return (false, "Crafting must run on the game thread.");
            var controller = actor.InventoryController;
            if (controller.IsInventoryBlocked() || controller.ActiveEvents.Count > 0) return (false, "Finish what you are doing with your inventory first.");
            if (!checkpoint.TryCaptureImportantChange(world, actor)) return (false, "Save unavailable. Try again in a moment.");
            var undo = new List<IRollable>(); var events = new List<IOperationResult>();
            IReadOnlyList<ItemRecord> before = null; bool published = false;
            var templates = recipe.Ingredients.Select(i => i.Template).Append(recipe.Product).Distinct().ToList();
            Dictionary<string, int> unitsBefore = null;
            try
            {
                if (!stillValid()) throw new InvalidOperationException("The bench is no longer in reach.");
                before = NativeCheckpointProbe.EquipmentOf(actor);
                unitsBefore = templates.ToDictionary(t => t, t => CarriedUnits(actor, t));

                // Pick what is used: smallest stacks first, so partial stacks get tidied up.
                var picks = new List<(Item Item, int Count)>();
                foreach (var part in recipe.Ingredients)
                {
                    int due = part.Count;
                    foreach (var item in Usable(actor, part.Template).Where(i => !picks.Any(p => ReferenceEquals(p.Item, i))).OrderBy(i => i.StackObjectsCount))
                    {
                        if (due == 0) break;
                        int take = Math.Min(due, Math.Max(1, item.StackObjectsCount));
                        picks.Add((item, take)); due -= take;
                    }
                    if (due > 0) throw new InvalidOperationException("Missing " + ItemName(part.Template) + ".");
                }

                var staging = Singleton<ItemFactory>.Instance.CreateFakeStash(MongoID.Generate(false));
                var grid = new Grid("Survival crafting staging", 20, 20, false, Array.Empty<ItemFilter>(), staging);
                staging.Grids[0] = grid;
                var stagingOwner = new ItemController(staging, controller.ID, "Survival crafting staging", false, (EOwnerType)0);
                foreach (var product in products)
                {
                    var added = grid.AddAnywhere(product, EErrorHandlingType.Ignore);
                    if (added.Failed) throw new InvalidOperationException("Crafting staging rejected: " + added.Error);
                    undo.Add(added.Value);
                }
                foreach (var pick in picks)
                {
                    if (pick.Count >= Math.Max(1, pick.Item.StackObjectsCount))
                    {
                        var removed = ItemManipulator.Remove(pick.Item, controller, false);
                        if (removed.Failed) throw new InvalidOperationException("Ingredient removal rejected: " + removed.Error);
                        undo.Add(removed.Value); events.Add(removed.Value);
                    }
                    else
                    {
                        var split = ItemManipulator.SplitToNowhere(pick.Item, pick.Count, controller, controller, false);
                        if (split.Failed) throw new InvalidOperationException("Ingredient split rejected: " + split.Error);
                        undo.Add(split.Value); events.Add(split.Value);
                    }
                }
                foreach (var product in products)
                {
                    var placed = ItemManipulator.QuickFindAppropriatePlace(product, controller,
                        new[] { controller.Inventory.Equipment }, ItemManipulator.EMoveItemOrder.IgnoreItemParent, false);
                    if (placed.Failed) throw new SpaceException();
                    undo.Add(placed.Value);
                    if (!(placed.Value is MoveResult move)) throw new InvalidOperationException("Crafting placement returned an unexpected operation kind.");
                    events.Add(move);
                }
                if (!stillValid()) throw new InvalidOperationException("The bench is no longer in reach.");
                // Count check: exactly the recipe's ingredients gone and its product arrived.
                foreach (var t in templates)
                {
                    int expected = unitsBefore[t] - recipe.Ingredients.Where(i => i.Template == t).Sum(i => i.Count) + (t == recipe.Product ? recipe.Count : 0);
                    int now = CarriedUnits(actor, t);
                    if (now != expected) throw new InvalidOperationException("Count check failed for " + ItemName(t) + ": " + now + " instead of " + expected + ".");
                }
                published = true;
                foreach (var operation in events) operation.RaiseEvents(controller, CommandStatus.Begin);
                foreach (var operation in events) operation.RaiseEvents(controller, CommandStatus.Succeed);
                GC.KeepAlive(stagingOwner);
                log.LogInfo("Crafted " + recipe.Count + " x " + ItemName(recipe.Product) + " from " +
                    string.Join(", ", recipe.Ingredients.Select(i => i.Count + " x " + ItemName(i.Template))) + ".");
                return (true, "Crafted " + (recipe.Count > 1 ? recipe.Count + " x " : "") + ItemName(recipe.Product) + ".");
            }
            catch (Exception error)
            {
                if (published)
                {
                    Faulted = true;
                    log.LogError("Crafting published; event completion failed. No rollback: " + error.GetBaseException().Message);
                    return (false, "Crafting hit a problem after finishing. Restart the game to be safe.");
                }
                bool rolledBack = true;
                for (int index = undo.Count - 1; index >= 0; index--)
                    try { undo[index].RollBack(); }
                    catch (Exception rollbackError) { rolledBack = false; log.LogError("Crafting rollback failed: " + rollbackError.Message); }
                try { if (before != null) NativeInventorySnapshot.VerifyMatch(before, NativeInventorySnapshot.Capture(controller.Inventory.Equipment)); }
                catch (Exception mismatch) { rolledBack = false; log.LogError("Crafting rollback mismatch: " + mismatch.Message); }
                if (!rolledBack) { Faulted = true; return (false, "Crafting failed and needs a restart; your last save is safe."); }
                if (error is SpaceException) return (false, "Not enough free space in your bags for " + ItemName(recipe.Product) + ". Nothing was used.");
                log.LogWarning("Crafting refused: " + error.GetBaseException().Message);
                return (false, "That could not be crafted. Nothing was used.");
            }
        }

        private sealed class SpaceException : Exception { }
    }
}
