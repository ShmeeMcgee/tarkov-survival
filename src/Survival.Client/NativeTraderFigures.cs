using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using JsonType;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Each campaign trader lives on ONE map (user 2026-11-23: Peacekeeper Customs, Prapor Reserve, Skier Shoreline, Fence Streets), so travelling there has a purpose (two share Woods, the starting map;
    // nobody on Labs). Outfits use native body customizations and native headwear; nothing ships from outside the game. Outfits use native body customizations and native
    // headwear; nothing is shipped from outside the installed game.
    internal sealed class TraderSpot
    {
        public string Id, Name;
        public string Map;                 // the ONE map this trader lives on (split traders across maps, never Labs)
        public string[] Anchors;           // preferred native exfil names, first match wins
        public string[] Zones;             // preferred native quest zones (TriggerWithId) that suit the trader; tried before exfils
        public Color Accent = new Color(.55f, .5f, .4f);   // camp banner colour
        public string Head, Body, Feet, Hands, Hat;
        public EPlayerSide Side;
    }

    internal static class NativeTraderRoster
    {
        internal const string Therapist = "54cb57776803fa99248b456e";

        internal static readonly TraderSpot[] All =
        {
            new TraderSpot { Id = Therapist, Name = "Therapist", Map = "Woods", Zones = new[] { "ter_015_area_1" }, Accent = new Color(.75f, .15f, .15f), Anchors = new[] { "UN Roadblock" }, Side = EPlayerSide.Savage,
                Head = "5e99767c86f7741ac7399393", Body = "5e9975c486f774382b6320cb", Feet = "5e99762586f77466320ff9a9", Hands = "5cc2e68f14c02e28b47de290" },
            new TraderSpot { Id = "54cb50c76803fa8b248b4571", Name = "Prapor", Map = "RezervBase", Zones = new[] { "tadeush_t90_area_check_1", "tadeush_bmp2_area_check_2", "tadeush_stryker_area_check_3" }, Accent = new Color(.35f, .42f, .22f), Anchors = new[] { "Cliff Descent", "Scav Lands", "Sewer manhole", "Hole in the Wall by the Mountains" }, Side = EPlayerSide.Bear,
                Head = "5fdb50bb2b730a787b3f78cf", Body = "5d1f564b86f7744bcb0acd16", Feet = "5d1f58a086f7743f8362bcd9", Hands = "5d1f5aca86f7744bce0ee9f1", Hat = "59e7708286f7742cbd762753" },
            new TraderSpot { Id = "579dc571d53a0658a154fbec", Name = "Fence", Map = "TarkovStreets", Zones = new[] { "quest_zone_c16_koll_1", "quest_zone_keeper99" }, Accent = new Color(.3f, .3f, .32f), Anchors = new[] { "Courtyard", "Evacuation Zone", "Collapsed Crane", "Klimov Street" }, Side = EPlayerSide.Savage,
                Head = "5d28b01486f77429242fc898", Body = "5d28adcb86f77429242fc893", Feet = "5d28b3a186f7747f7e69ab8c", Hands = "5cde9fff7d6c8b647a3769b1" },
            new TraderSpot { Id = "58330581ace78e27b8b10cee", Name = "Skier", Map = "Shoreline", Zones = new[] { "ter_023_area_3_1", "place_peacemaker_001" }, Accent = new Color(.15f, .3f, .6f), Anchors = new[] { "Road to Customs", "Shorl_V-Ex", "Tunnel" }, Side = EPlayerSide.Savage,
                Head = "65749bcce32c4e3f7907bf44", Body = "65749b8fe32c4e3f7907bf42", Feet = "65749c05e0423b9ebe0c79c7", Hands = "5cc2e68f14c02e28b47de290", Hat = "65749cb8e0423b9ebe0c79c9" },
            new TraderSpot { Id = "5935c25fb3acc3127c3d8cd9", Name = "Peacekeeper", Map = "bigmap", Zones = new[] { "place_SADOVOD_03", "gazel" }, Accent = new Color(.25f, .5f, .85f), Anchors = new[] { "Crossroads", "ZB-1011", "RUAF Roadblock", "Trailer Park" }, Side = EPlayerSide.Usec,
                Head = "6764194e4dec6d46f106f9f6", Body = "5fd3e9f71b735718c25cd9f8", Feet = "5e9dcadd86f7743e20652f23", Hands = "5fd78519a8c881276c55eae6", Hat = "5aa7d03ae5b5b00016327db5" },
            new TraderSpot { Id = "5a7c2eca46aef81a7ca2145d", Name = "Mechanic", Map = "factory4_day", Zones = new[] { "nf2024_2_1", "nf2024_2_2", "nf2024_2_3", "nf2024_2_4" }, Accent = new Color(.85f, .55f, .1f), Anchors = new[] { "Gate 3", "Gate 0", "Cellars" }, Side = EPlayerSide.Usec,
                Head = "6574aabee0423b9ebe0c79cf", Body = "5e9da17386f774054b6f79a3", Feet = "5d1f590486f7744bcd13459e", Hands = "5e9da2a786f774054c19ac94", Hat = "5aa2ba46e5b5b000137b758d" },
            new TraderSpot { Id = "5ac3b934156ae10c4430e83c", Name = "Ragman", Map = "Interchange", Zones = new[] { "place_SALE_03_DINO", "place_SALE_03_TOPBRAND", "place_SALE_03_TREND", "place_SALE_03_KOSTIN" }, Accent = new Color(.6f, .2f, .55f), Anchors = new[] { "Emercom Checkpoint", "Railway Exfil", "Scav Camp" }, Side = EPlayerSide.Savage,
                Head = "5f68c4c217d579077152a252", Body = "618d1af10a5a59657e5f56f3", Feet = "61922589bb2cea6f7a22d964", Hands = "6197aca964ae5436d76c1f98", Hat = "5aa2b9ede5b5b000137b758b" },
            new TraderSpot { Id = "5c0647fdd443bc2504c2d371", Name = "Jaeger", Map = "Woods", Zones = new[] { "huntsman_001" }, Accent = new Color(.25f, .4f, .2f), Anchors = new[] { "Scav House", "ZB-016", "Outskirts" }, Side = EPlayerSide.Savage,
                Head = "66aa5ca23d22c9416c010be0", Body = "66aa5d36f641b13ad238f8c3", Feet = "66aa5bba10d2d4006a3c4a84", Hands = "64ac23c449d74fd5ec0a124e" },
            // Storyteller removed (Nov 25: every camp trader uses a real Tarkov body model).
            // new TraderSpot { Id = "6864e812f9fe664cb8b8e152", Name = "Storyteller", Map = "Lighthouse", Zones = new[] { "qlight_hunt_fr_find", "qlight_find_scav_group1" }, Accent = new Color(.55f, .4f, .2f), Anchors = new[] { "Coastal_South_Road", "EXFIL_Train", "tunnel_shared" }, Side = EPlayerSide.Savage,
            //    Head = "5f68c4a7c174a17c0f4c8945", Body = "64a2edba08d26f8d62049c06", Feet = "64a2e970a74bb33d140e6dc5", Hands = "64ac23c449d74fd5ec0a124e", Hat = "5bd073c986f7747f627e796c" },
        };

        internal static TraderSpot Find(string id) => All.FirstOrDefault(spot => spot.Id == id);
        internal static string NameOf(string id) => Find(id)?.Name ?? "Trader";
        internal static bool HasCamp(string map) => All.Any(spot => string.Equals(spot.Map, map, StringComparison.OrdinalIgnoreCase));
        internal static string MapName(string map)
        {
            switch ((map ?? "").ToLowerInvariant())
            {
                case "bigmap": return "Customs"; case "factory4_day": return "Factory"; case "rezervbase": return "Reserve";
                case "tarkovstreets": return "Streets of Tarkov"; case "sandbox": case "sandbox_high": return "Ground Zero";
                case "factory4_night": return "Factory (night)"; case "laboratory": return "The Lab"; default: return map;
            }
        }
    }

    // Spawns the native animated menu character (menuplayer.bundle + MenuPlayerPoser, the same loader the
    // character screen uses) wearing the trader's outfit, parented to the camp. Purely visual: no AI,
    // no inventory, no profile. Clear() releases its bundles and destroys the body.
    internal sealed class NativeTraderFigure
    {
        private PlayerModelLoader loader;

        internal static async Task<NativeTraderFigure> Spawn(TraderSpot spot, Transform parent, ManualLogSource log)
        {
            var figure = new NativeTraderFigure { loader = new PlayerModelLoader() };
            try
            {
                var customization = new BodyCustomization
                {
                    [EBodyModelPart.Head] = new MongoID(spot.Head), [EBodyModelPart.Body] = new MongoID(spot.Body),
                    [EBodyModelPart.Feet] = new MongoID(spot.Feet), [EBodyModelPart.Hands] = new MongoID(spot.Hands),
                };
                var factory = Singleton<ItemFactory>.Instance;
                var equipment = (InventoryEquipment)factory.CreateItem(factory.NextId, "55d7217a4bdc2d86028b456d", null);
                if (spot.Hat != null)
                {
                    var hat = factory.CreateItem(factory.NextId, spot.Hat, null);
                    if (equipment.GetSlot(EquipmentSlot.Headwear).AddWithoutRestrictions(hat).Failed)
                        log.LogWarning(spot.Name + " figure: headwear did not fit; shown bareheaded.");
                }
                var visual = new PlayerVisualRepresentation(new PlayerInfo { Nickname = spot.Name, Side = spot.Side }, customization, equipment);
                var solver = Singleton<CustomizationSolver>.Instantiated ? Singleton<CustomizationSolver>.Instance : null;
                var bundles = await PlayerModelLoader.LoadBundles(visual, null, customization, solver);
                // Keep the token in the loader so its own Clear() releases the bundles.
                typeof(PlayerModelLoader).GetField("_bundles", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(figure.loader, bundles);
                if (parent == null) { figure.Clear(); return null; }
                int layer = LayerMask.NameToLayer("Player");
                await figure.loader.CreatePlayerBody(visual, customization, null, parent, Vector3.zero, layer < 0 ? 0 : layer, null, false);
                var poser = figure.loader.ModelPlayerPoser;
                if (poser == null) throw new InvalidOperationException("native body did not spawn");
                // Native empty-hands idle: WEAPON_TYPE -1 and no weapon rig (otherwise the menu rig keeps its
                // default two-handed pose and the trader grips an invisible rifle).
                try { figure.loader.CreateWeapon(1f / 30f, false, null, layer < 0 ? 0 : layer); }
                catch (Exception error) { log.LogWarning(spot.Name + " figure kept its default pose: " + error.Message); }
                // The menu rig is built for a UI scene; keep only the body and its animator in the world.
                foreach (var camera in poser.GetComponentsInChildren<Camera>(true)) camera.enabled = false;
                foreach (var light in poser.GetComponentsInChildren<Light>(true)) light.enabled = false;
                foreach (var body in poser.GetComponentsInChildren<Rigidbody>(true)) body.isKinematic = true;
                poser.gameObject.SetActive(true);
                CustomTraderModels.TryApply(spot, poser.transform, log);
                return figure;
            }
            catch (Exception error)
            {
                log.LogWarning(spot.Name + " figure could not be created; the camp desk still works: " + error.Message);
                figure.Clear();
                return null;
            }
        }

        internal void Clear()
        {
            try { loader?.Clear(); } catch { }
            loader = null;
        }
    }
}
