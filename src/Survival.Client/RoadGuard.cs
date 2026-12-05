using System;
using System.Collections.Generic;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Dec 3: nothing may be built on a road or across the BTR's route (Woods), so a base can never block the BTR.
    // Compiled into both plugins; the settings live in the building plugin's config ("Building" section) and the world
    // plugin reads them from there, so there is one switch for the whole mod.
    internal static class RoadGuard
    {
        private const string BuildingPlugin = "com.shmees.tarkovsurvival.building";
        private const float Cell = 32f;

        private struct Segment { public Vector3 A, B; public float Clearance; public bool Btr; }

        private static GameWorld builtFor;
        private static readonly Dictionary<long, List<Segment>> cells = new Dictionary<long, List<Segment>>();
        internal static int BtrSegments, RoadSegments, Roads;   // QA
        internal static string LastProblem;                       // QA

        // Building plugin only: bind the settings (the world plugin finds them through the chainloader).
        public static void Bind(ConfigFile config)
        {
            config.Bind("Building", "KeepRoadsClear", true,
                "Refuse foundations, bedrolls, storage boxes, workbenches and other placed pieces on a road or on the BTR's route, so a base can never block the BTR.");
            config.Bind("Building", "RoadsOnlyOnBtrMaps", false,
                "When true, roads only have to stay clear on maps where a BTR drives (Woods, Streets); on the other maps you may build on roads. Needs Shmees.");
            config.Bind("Building", "BtrRouteClearance", 5f,
                "How far from the middle of the BTR's route nothing may be built, in metres (2-20). Needs Shmees.");
            config.Bind("Building", "RoadMargin", 1f,
                "Extra space kept clear beside every road's edge, in metres (0-10). Needs Shmees.");
        }

        private static T Setting<T>(string key, T fallback)
        {
            try
            {
                if (Chainloader.PluginInfos.TryGetValue(BuildingPlugin, out var info) && info.Instance != null &&
                    info.Instance.Config.TryGetEntry<T>("Building", key, out var entry) && entry != null) return entry.Value;
            }
            catch { }
            return fallback;
        }

        public static bool Enabled => Setting("KeepRoadsClear", true);

        // Why nothing can be built in a circle of this radius around this point, or null when it is clear.
        public static string Problem(Vector3 center, float radius)
        {
            LastProblem = null;
            if (!Enabled) return null;
            try { Build(); } catch (Exception error) { Debug.LogWarning("[TarkovSurvival] road guard unavailable: " + error.Message); return null; }
            if (!cells.TryGetValue(Key(center.x, center.z), out var list)) return null;
            bool road = false;
            foreach (var segment in list)
            {
                if (Mathf.Abs(Mathf.Min(segment.A.y, segment.B.y) - center.y) > 8f && Mathf.Abs(Mathf.Max(segment.A.y, segment.B.y) - center.y) > 8f) continue;
                if (Distance(center, segment.A, segment.B) >= segment.Clearance + radius) continue;
                if (segment.Btr) { LastProblem = "You can't build on the BTR's route - it drives through here."; return LastProblem; }
                road = true;
            }
            if (road && BtrSegments == 0 && Setting("RoadsOnlyOnBtrMaps", false)) road = false;
            if (road) LastProblem = "You can't build on the road - keep it clear for traffic.";
            return LastProblem;
        }

        private static float Distance(Vector3 p, Vector3 a, Vector3 b)
        {
            var ab = new Vector2(b.x - a.x, b.z - a.z); var ap = new Vector2(p.x - a.x, p.z - a.z);
            float t = ab.sqrMagnitude < 1e-4f ? 0f : Mathf.Clamp01(Vector2.Dot(ap, ab) / ab.sqrMagnitude);
            return (ap - ab * t).magnitude;
        }

        private static long Key(float x, float z) => ((long)Mathf.FloorToInt(x / Cell) << 32) ^ (uint)Mathf.FloorToInt(z / Cell);

        private static void Add(Vector3 a, Vector3 b, float clearance, bool btr)
        {
            var segment = new Segment { A = a, B = b, Clearance = clearance, Btr = btr };
            float reach = clearance + 10f;   // covers the widest footprint asked about
            int x0 = Mathf.FloorToInt((Mathf.Min(a.x, b.x) - reach) / Cell), x1 = Mathf.FloorToInt((Mathf.Max(a.x, b.x) + reach) / Cell);
            int z0 = Mathf.FloorToInt((Mathf.Min(a.z, b.z) - reach) / Cell), z1 = Mathf.FloorToInt((Mathf.Max(a.z, b.z) + reach) / Cell);
            for (int x = x0; x <= x1; x++)
                for (int z = z0; z <= z1; z++)
                {
                    long key = ((long)x << 32) ^ (uint)z;
                    if (!cells.TryGetValue(key, out var list)) cells[key] = list = new List<Segment>();
                    list.Add(segment);
                }
            if (btr) BtrSegments++; else RoadSegments++;
        }

        private static void Build()
        {
            var world = Singleton<GameWorld>.Instance;
            if (world == null || ReferenceEquals(world, builtFor)) return;
            builtFor = world; cells.Clear(); BtrSegments = RoadSegments = Roads = 0;

            // The BTR's route: its path splines, sampled every couple of metres.
            float btrClear = Mathf.Clamp(Setting("BtrRouteClearance", 5f), 2f, 20f);
            foreach (var config in UnityEngine.Object.FindObjectsOfType<EFT.Vehicle.MapPathConfig>())
                foreach (var path in config.PathSplines ?? new List<EFT.Vehicle.PathSpline>())
                {
                    if (path == null || path.spline == null) continue;
                    int steps = 200;
                    try { steps = Mathf.Clamp(Mathf.CeilToInt(path.spline.GetLengthApproximately(0.01f) / 2f), 8, 2000); } catch { }
                    var previous = path.spline.GetPoint(0f);
                    for (int k = 1; k <= steps; k++) { var next = path.spline.GetPoint(k / (float)steps); Add(previous, next, btrClear, true); previous = next; }
                }

            // Every road on the map: the road mesh's own curve between its control points, half its width plus a margin.
            float margin = Mathf.Clamp(Setting("RoadMargin", 1f), 0f, 10f);
            foreach (var generator in UnityEngine.Object.FindObjectsOfType<RoadSplineGenerator>())
                foreach (var road in generator.Roads ?? new RoadSplineGenerator.Road[0])
                {
                    var points = road?.Positins;
                    if (points == null || points.Length < 2) continue;
                    Roads++;
                    float clear = road.Width * .5f + margin;
                    for (int i = 0; i + 1 < points.Length; i++)
                    {
                        Vector3[] curve = null;
                        int parts = Mathf.Clamp(Mathf.CeilToInt(Vector3.Distance(points[i], points[i + 1]) / 3f), 2, 64);
                        try
                        {
                            if (road.Normals != null && road.Normals.Length == points.Length)
                                curve = RoadSplineGenerator.GetPoints(points[i], points[i + 1], road.Normals[i], road.Normals[i + 1], parts);
                        }
                        catch { curve = null; }
                        if (curve == null || curve.Length < 2) curve = new[] { points[i], points[i + 1] };
                        var previous = generator.transform.TransformPoint(curve[0]);
                        for (int k = 1; k < curve.Length; k++) { var next = generator.transform.TransformPoint(curve[k]); Add(previous, next, clear, false); previous = next; }
                    }
                }
            Debug.Log("[TarkovSurvival] road guard for " + world.LocationId + ": " + BtrSegments + " BTR route segments, " + Roads + " roads (" + RoadSegments + " segments).");
        }
    }
}
