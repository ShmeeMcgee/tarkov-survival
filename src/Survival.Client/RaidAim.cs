using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.CameraControl;
using UnityEngine;

namespace TarkovSurvival.Client
{
    internal static class RaidAim
    {
        private static readonly RaycastHit[] hits = new RaycastHit[16];

        public static Camera CameraFor(Player player)
        {
            if (!Singleton<PlayerCameraController>.Instantiated ||
                Singleton<PlayerCameraController>.Instance.Player != player)
                return null;
            var camera = CameraManager.Instance?.Camera;
            return camera != null && camera.isActiveAndEnabled ? camera : null;
        }

        public static Ray CenterRay(Camera camera)
        {
            var center = camera.ViewportPointToRay(new Vector3(.5f, .5f, 0f));
            return new Ray(camera.transform.position, center.direction);
        }

        private static readonly int WaterLayer = LayerMask.NameToLayer("Water");

        // Water surfaces: the Water layer, and the maps' bullet-splash planes (e.g. "Shoreline_Stump_Water_01_BALLISTIC_water"),
        // which sit on other layers just above shallow water. Neither is something you build on, aim at or are blocked by.
        // Also the maps' grass terrain (Dec 2): Shoreline carries a second TerrainCollider on the Grass layer that floats
        // about 0.6 m above the ground you walk on. Aimed pieces (storage box, torch, furniture) landed on it, in mid-air.
        private static readonly int GrassLayer = LayerMask.NameToLayer("Grass");
        internal static bool IsGrassTerrain(Collider collider) =>
            collider != null && GrassLayer >= 0 && collider.gameObject.layer == GrassLayer && collider.GetType().Name == "TerrainCollider";
        internal static bool IsWater(Collider collider) =>
            collider != null && (collider.gameObject.layer == WaterLayer || IsGrassTerrain(collider) ||
                collider.name.EndsWith("_water", StringComparison.OrdinalIgnoreCase));

        public static bool TryHit(Ray ray, Player player, float range, out RaycastHit hit)
        {
            var body = player.gameObject.transform;
            int count = Physics.RaycastNonAlloc(ray, hits, range, Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore);
            var candidates = hits;
            if (count == hits.Length)
            {
                candidates = Physics.RaycastAll(ray, range, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                count = candidates.Length;
            }
            hit = default;
            float nearest = float.PositiveInfinity;
            for (int index = 0; index < count; index++)
            {
                var candidate = candidates[index];
                // Water surfaces (swamps, puddles) are not something you build on or aim at: look through them.
                if (IsWater(candidate.collider)) continue;
                // A base piece's ballistic shadow (BaseBallistics) overlaps the piece itself: aim at the piece.
                if (candidate.collider.name == "Ballistic shadow") continue;
                if (candidate.distance >= nearest || candidate.collider.transform.IsChildOf(body))
                    continue;
                hit = candidate;
                nearest = candidate.distance;
            }
            return hit.collider != null;
        }

        public static string Describe(Player player, Camera camera, float range)
        {
            if (camera == null)
                return "No active first-person camera is bound to the local player.";
            var ray = CenterRay(camera);
            var view = $"Camera={camera.name}, origin={ray.origin.ToString("F2")}, direction={ray.direction.ToString("F2")}";
            if (!TryHit(ray, player, range, out var hit))
                return $"{view}, no solid hit within {range:F1} m.";

            var path = new List<string>();
            for (var node = hit.collider.transform; node != null && path.Count < 8; node = node.parent)
                path.Add(node.name);
            return $"{view}, hit={string.Join(" <- ", path)}, layer={hit.collider.gameObject.layer}, " +
                $"distance={hit.distance:F2} m, normalY={hit.normal.y:F2}.";
        }
    }
}
