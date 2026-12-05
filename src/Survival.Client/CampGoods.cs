using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using Comfort.Common;
using Diz.Jobs;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Real Tarkov item models on the trader camps' shelves (Nov 24). The camp is first dressed with simple
    // placeholder boxes/sacks/jars; then, per trader theme, native items are created (never placed in any inventory),
    // their bundles loaded and the game's own clean loot model (ObjectsFactory.CreateCleanLootPrefab: no pickup, no
    // physics after we strip it) set on the shelf where the placeholder stood. Anything that fails keeps its placeholder.
    internal static class CampGoods
    {
        private static readonly Dictionary<string, string[]> Theme = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["Therapist"] = new[] { "590c661e86f7741e566b646a", "544fb25a4bdc2dfb738b4567", "544fb45d4bdc2dee738b4568", "5755356824597772cb798962", "5e831507ea0a7c419c2f9bd9", "5448fee04bdc2dbc018b4567", "544fb3f34bdc2d03748b456a" },
            ["Jaeger"] = new[] { "57347d7224597744596b4e72", "5e2af2bc86f7746d3f3c33fc", "5bc9c29cd4351e003562b8a3", "59e3577886f774176a362503", "57347b8b24597737dd42e192", "5448fee04bdc2dbc018b4567", "5c12688486f77426843c7d32" },
            ["Prapor"] = new[] { "5448be9a4bdc2dfd2f8b456a", "5710c24ad2720bc3458b45a3", "590c5f0d86f77413997acfab", "57347d7224597744596b4e72", "573476f124597737e04bf328" },
            ["Mechanic"] = new[] { "590c2e1186f77425357b6124", "57347c5b245977448d35f6e1", "590c2d8786f774245b1f03f3", "5c06779c86f77426e00dd782", "590c2b4386f77425357b6123", "57347c1124597737fb1379e3" },
            ["Ragman"] = new[] { "5bd073c986f7747f627e796c", "5c12688486f77426843c7d32", "5ab8f85d86f7745cd93a1cf5", "57347c1124597737fb1379e3", "5ab8f20c86f7745cdb629fb2", "5e2af47786f7746d404f3aaa" },
            ["Fence"] = new[] { "573476d324597737da2adc13", "56742c2e4bdc2d95058b456d", "5734770f24597738025ee254", "57347c1124597737fb1379e3", "5bc9c29cd4351e003562b8a3" },
            ["Peacekeeper"] = new[] { "590c5f0d86f77413997acfab", "5448fee04bdc2dbc018b4567", "573476d324597737da2adc13", "5734773724597737fd047c14" },
            ["Skier"] = new[] { "573476f124597737e04bf328", "5734773724597737fd047c14", "57347d90245977448f7b7f65", "56742c284bdc2d98058b456d", "5bc9c29cd4351e003562b8a3" },
            ["Storyteller"] = new[] { "590c645c86f77412b01304d9", "590c651286f7741e566b6461", "57347b8b24597737dd42e192", "5448fee04bdc2dbc018b4567" },
        };

        private static readonly List<(GameObject Placeholder, string Trader, string Template)> pending = new List<(GameObject, string, string)>();
        private static readonly HashSet<GameObject> exact = new HashSet<GameObject>();
        internal static int Replaced, Kept;   // QA
        internal static string LastError;
        private static MethodInfo createClean;
        private const int PerSlot = 3;
        // Per placeholder: how far along its slot the row of items has reached (world x/z along the shelf).
        private static readonly Dictionary<GameObject, float> filled = new Dictionary<GameObject, float>();

        internal static void Add(GameObject placeholder, string trader)
        {
            if (placeholder != null && Theme.ContainsKey(trader)) pending.Add((placeholder, trader, null));
        }

        // One specific item in place of one prop (fuel can, radio, books...), at the item's real size on the prop's spot.
        internal static void AddExact(GameObject placeholder, string template)
        {
            if (placeholder != null && !string.IsNullOrEmpty(template)) pending.Add((placeholder, "", template));
        }

        internal static async void ReplaceAll(ManualLogSource log)
        {
            var batch = pending.ToList();
            pending.Clear();
            // Placeholders destroyed mid-way (a map change while shelf items loaded) never reached Finish: drop their entries.
            exact.RemoveWhere(placeholder => placeholder == null);
            foreach (var gone in filled.Keys.Where(placeholder => placeholder == null).ToList()) filled.Remove(gone);
            if (batch.Count == 0) return;
            try
            {
                var factory = Singleton<ItemFactory>.Instance;
                var objects = Singleton<ObjectsFactory>.Instance;
                if (factory == null || objects == null) { Kept += batch.Count; return; }
                createClean = createClean ?? typeof(ObjectsFactory).GetMethod("CreateCleanLootPrefab", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (createClean == null) { Kept += batch.Count; LastError = "No clean loot prefab creator."; return; }
                var counters = new Dictionary<string, int>(StringComparer.Ordinal);
                var chosen = new List<(GameObject Placeholder, Item Item)>();
                foreach (var (placeholder, trader, exactTemplate) in batch)
                {
                    if (exactTemplate != null)
                    {
                        try { chosen.Add((placeholder, factory.CreateItem(factory.NextId, exactTemplate, null))); exact.Add(placeholder); }
                        catch { Kept++; }
                        continue;
                    }
                    var theme = Theme[trader];
                    counters.TryGetValue(trader, out int index);
                    counters[trader] = index + 1;
                    // A stable but varied pick per slot.
                    for (int copy = 0; copy < PerSlot; copy++)
                    {
                        var template = theme[(index * 3 + copy * 2 + trader.Length) % theme.Length];
                        try { chosen.Add((placeholder, factory.CreateItem(factory.NextId, template, null))); }
                        catch { }
                    }
                }
                var resources = chosen.Select(entry => entry.Item.Prefab).Where(key => key != null && key != ResourceKey.EmptyResourceKey).Distinct().ToArray();
                await objects.LoadBundlesAndCreatePools(ObjectsFactory.PoolsCategory.Raid, ObjectsFactory.AssemblyType.Local, resources,
                    JobYieldPriority.General, null, ObjectsFactory.DefaultCancellationToken);
                var camera = createClean.GetParameters()[1].ParameterType;
                var remaining = chosen.GroupBy(entry => entry.Placeholder).ToDictionary(group => group.Key, group => group.Count());
                var placedAny = new HashSet<GameObject>();
                var slots = new Dictionary<GameObject, Bounds>();
                foreach (var (placeholder, item) in chosen)
                {
                    if (placeholder == null) continue;
                    if (!slots.ContainsKey(placeholder)) slots[placeholder] = placeholder.GetComponent<Renderer>()?.bounds ?? new Bounds(placeholder.transform.position, Vector3.one * .15f);
                    remaining[placeholder]--;   // the placeholder is settled after its last item (Finish)
                    GameObject model = null;
                    try
                    {
                        model = createClean.Invoke(objects, new object[] { item, Activator.CreateInstance(camera), null }) as GameObject;
                        if (model == null) { Finish(placeholder, placedAny, remaining); continue; }
                        foreach (var body in model.GetComponentsInChildren<Rigidbody>(true)) UnityEngine.Object.Destroy(body);
                        foreach (var collider in model.GetComponentsInChildren<Collider>(true)) collider.enabled = false;
                        var renderers = model.GetComponentsInChildren<Renderer>(true);
                        if (renderers.Length == 0) { UnityEngine.Object.Destroy(model); Finish(placeholder, placedAny, remaining); continue; }
                        var slot = slots[placeholder];
                        model.SetActive(true);
                        model.transform.SetParent(placeholder.transform.parent, true);
                        model.transform.rotation = placeholder.transform.rotation * Quaternion.Euler(0, (item.Id.GetHashCode() & 31) - 15f, 0);
                        model.transform.position = new Vector3(slot.center.x, slot.min.y, slot.center.z);
                        var size = Encapsulate(renderers);
                        if (exact.Contains(placeholder))
                        {
                            exact.Remove(placeholder);
                            if (size.size.y > 1.5f || size.size.magnitude < .02f) { UnityEngine.Object.Destroy(model); Finish(placeholder, placedAny, remaining); continue; }
                            model.transform.position += new Vector3(slot.center.x - size.center.x, slot.min.y - size.min.y + .002f, slot.center.z - size.center.z);
                            placedAny.Add(placeholder); Replaced++;
                            Finish(placeholder, placedAny, remaining);
                            continue;
                        }
                        // The slot's long axis along the shelf; items stand in a row from one end, while they fit.
                        bool alongX = slot.size.x >= slot.size.z;
                        float width = alongX ? size.size.x : size.size.z, slotLength = Mathf.Max(alongX ? slot.size.x : slot.size.z, .2f) + .06f;
                        filled.TryGetValue(placeholder, out float used);
                        if (size.size.y > .45f || used + width > slotLength)
                        { UnityEngine.Object.Destroy(model); Finish(placeholder, placedAny, remaining); continue; }
                        float start = (alongX ? slot.min.x : slot.min.z) - .03f + used + width * .5f;
                        var target = alongX ? new Vector3(start, slot.min.y, slot.center.z) : new Vector3(slot.center.x, slot.min.y, start);
                        model.transform.position += new Vector3(target.x - size.center.x, slot.min.y - size.min.y + .002f, target.z - size.center.z);
                        filled[placeholder] = used + width + .015f;
                        placedAny.Add(placeholder);
                        Replaced++;
                        Finish(placeholder, placedAny, remaining);
                    }
                    catch (Exception error)
                    {
                        if (model != null) UnityEngine.Object.Destroy(model);
                        LastError = error.GetBaseException().Message;
                        Finish(placeholder, placedAny, remaining);
                    }
                }
                log?.LogInfo($"Camp shelves: {Replaced} real item models placed, {Kept} placeholders kept.");
            }
            catch (Exception error)
            {
                Kept += batch.Count; LastError = error.GetBaseException().Message;
                log?.LogWarning("Camp shelf items could not be loaded; simple goods stay. " + LastError);
            }
        }

        // After a placeholder's last item: remove the placeholder if at least one real item stands in its slot.
        private static void Finish(GameObject placeholder, HashSet<GameObject> placedAny, Dictionary<GameObject, int> remaining)
        {
            if (placeholder == null || remaining[placeholder] > 0) return;
            filled.Remove(placeholder);
            if (placedAny.Contains(placeholder)) UnityEngine.Object.Destroy(placeholder); else Kept++;
        }

        private static Bounds Encapsulate(Renderer[] renderers)
        {
            var bounds = renderers[0].bounds;
            foreach (var renderer in renderers) bounds.Encapsulate(renderer.bounds);
            return bounds;
        }
    }
}
