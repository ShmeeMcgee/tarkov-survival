using System;
using System.IO;
using BepInEx.Logging;
using EFT;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Soft start: on the first spawn on Woods a Soft character gets a small cabin - two foundations, walls, a door, roofs,
    // a bedroll and a storage box - built from the ordinary pieces near the spawn, paid for with granted wood, and the
    // character is moved inside. Done once per character (marker file), never again even if the cabin is demolished.
    internal static class StarterBase
    {
        private const int WoodGrant = 115;   // 2 foundations 24, 5 walls 40, doorway 8, door 5, 2 roofs 16, bedroll 4, storage 8 = 105, a little spare

        private static string MarkerPath(string profileId) =>
            Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "starter-base-" + profileId + ".txt");

        internal static bool Wanted(Player player, GameWorld world, BaseMarkerStore store) =>
            SurvivalProfile.IsSoft && player != null && world != null && world.LocationId == "Woods" &&
            !File.Exists(MarkerPath(player.ProfileId)) && (store.LoadFoundations("Woods").Count == 0 || SurvivalProfile.QaSoftOverride);

        // Nothing already saved on this spot: no foundation on the same grid cell and no solid deployable within the footprint.
        private static bool SavedClear(BaseMarkerStore store, string map, WorldPosition at)
        {
            foreach (var foundation in store.LoadFoundations(map))
                if (Mathf.Abs(foundation.Position.X - at.X) < 1.9f && Mathf.Abs(foundation.Position.Z - at.Z) < 1.9f && Mathf.Abs(foundation.Position.Y - at.Y) < 3f) return false;
            foreach (var piece in store.LoadSolidPlacements(map))
                if (Mathf.Abs(piece.Position.X - at.X) < 2.2f && Mathf.Abs(piece.Position.Z - at.Z) < 2.2f && Mathf.Abs(piece.Position.Y - at.Y) < 3f) return false;
            return true;
        }

        internal static void Place(Player player, GameWorld world, BaseMarkerStore store, Rules rules, ManualLogSource log)
        {
            string map = world.LocationId;
            try { File.WriteAllText(MarkerPath(player.ProfileId), DateTime.UtcNow.ToString("O")); }
            catch (Exception error) { log.LogWarning("Starter base marker not written: " + error.Message); }
            var terrain = new RaidArrivalTerrain(map);
            var placement = new FoundationPlacement();
            var feet = player.Position;
            WorldPosition a = null, b = null; string why = "no level spot near the spawn";
            foreach (float radius in new[] { 7f, 10f, 13f, 16f, 20f, 25f })
            {
                for (int step = 0; step < 12 && a == null; step++)
                {
                    float angle = step * 30f * Mathf.Deg2Rad;
                    float x = feet.x + Mathf.Sin(angle) * radius, z = feet.z + Mathf.Cos(angle) * radius;
                    if (!placement.TryLevelSpot(terrain, x, feet.y, z, out var first, out why)) continue;
                    var second = FoundationEdgePiece.AdjacentFoundation(first, FoundationEdge.East);
                    if (!placement.TryLevelSpot(terrain, second.X, first.Y, second.Z, out var next, out why) || Mathf.Abs(next.Y - first.Y) > .12f)
                    { why = "second half " + why; continue; }
                    if (!SavedClear(store, map, first) || !SavedClear(store, map, next)) { why = "saved pieces in the way"; continue; }
                    a = first; b = new WorldPosition { Map = map, X = next.X, Y = first.Y, Z = next.Z };
                }
                if (a != null) break;
            }
            if (a == null) { log.LogWarning("Starter base: " + why + "; the character keeps the kit and builds by hand."); return; }

            store.GrantWood(WoodGrant);
            if (!store.TryPlaceFoundation(a, rules, out var west, out _) || !store.TryPlaceFoundation(b, rules, out var east, out _))
            { log.LogWarning("Starter base: foundations refused at " + a.X.ToString("F1") + ", " + a.Z.ToString("F1")); return; }
            int walls = 0;
            foreach (var edge in new[] { FoundationEdge.North, FoundationEdge.West })
                if (store.TryPlaceEdgePiece(west.Id, edge, map, "wall", rules, out _, out _)) walls++;
            foreach (var edge in new[] { FoundationEdge.North, FoundationEdge.East, FoundationEdge.South })
                if (store.TryPlaceEdgePiece(east.Id, edge, map, "wall", rules, out _, out _)) walls++;
            bool door = store.TryPlaceEdgePiece(west.Id, FoundationEdge.South, map, "doorway", rules, out var doorway, out _) &&
                        store.TryFitDoor(doorway.Id, map, rules, out _, out _);
            bool roofWest = store.TryPlaceRoof(west.Id, map, rules, out _);
            bool roofEast = store.TryPlaceRoof(east.Id, map, rules, out _);
            float deck = a.Y + BaseMarkerStore.FoundationHeight;
            bool bed = store.TryCraftBedroll(new WorldPosition { Map = map, X = b.X, Y = deck, Z = b.Z, Yaw = 0 }, rules, out _, out string bedWhy);
            bool box = false;
            try { box = store.TryPlaceStorage(Guid.NewGuid().ToString("N").Substring(0, 24), new WorldPosition { Map = map, X = a.X, Y = deck, Z = a.Z + .55f, Yaw = 180 }, rules, out _); }
            catch (Exception error) { log.LogWarning("Starter base: storage box not placed: " + error.Message); }
            log.LogInfo("Starter cabin built on " + map + " at (" + a.X.ToString("F1") + ", " + a.Y.ToString("F1") + ", " + a.Z.ToString("F1") + "): walls " + walls +
                        "/5, door " + door + ", roofs " + roofWest + "/" + roofEast + ", bedroll " + bed + (bed ? "" : " (" + bedWhy + ")") + ", storage " + box + ".");
            try { player.Teleport(new Vector3(a.X, deck + .05f, a.Z - .4f), false); }
            catch (Exception error) { log.LogWarning("Starter base: could not move the character inside: " + error.Message); }
        }
    }
}
