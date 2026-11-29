using System;
using System.Globalization;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;

namespace TarkovSurvival.Client
{
    internal static class TreeHarvestProbe
    {
        private static Action<Player, Collider, Vector3> strike;

        public static void AttachMelee(Harmony harmony, Action<Player, Collider, Vector3> onStrike)
        {
            var controller = typeof(Player.BaseKnifeController);
            var target = AccessTools.DeclaredMethod(controller, nameof(Player.BaseKnifeController.ProcessOverlap),
                new[] { typeof(Player.KnifeRaycastHit) });
            if (target == null)
                throw new MissingMethodException(controller.FullName, nameof(Player.BaseKnifeController.ProcessOverlap));
            harmony.Patch(target, postfix: new HarmonyMethod(typeof(TreeHarvestProbe), nameof(AfterKnifeContact)));
            strike = onStrike;
        }

        public static void DetachMelee() => strike = null;

        private static void AfterKnifeContact(Player.BaseKnifeController __instance, Player.KnifeRaycastHit __0)
        {
            // The native handler removes its hit subscription on the first contact of the swing.
            var player = __instance._player;
            if (player != null && player.IsYourPlayer && __instance._item is Knife && __0.collider != null &&
                ReferenceEquals(player.HandsController, __instance))
            {
                var point = __0.point;
                if (point.sqrMagnitude < .1f && !(__0.collider is TerrainCollider))
                    point = __0.collider.transform.position;
                strike?.Invoke(player, __0.collider, point);
            }
        }

        public static string FindContactTree(Collider collider, Vector3 contact)
        {
            if (collider == null || collider.attachedRigidbody != null)
                return null;
            Transform namedPart = null;
            for (var node = collider.transform; node != null; node = node.parent)
            {
                if (!TreeHarvestGeometry.IsTree(node.name) || (node.position - contact).sqrMagnitude >= 25f)
                    continue;
                if (node.GetComponent<LODGroup>() != null)
                    return Id(node.position);
                if (namedPart == null)
                    namedPart = node;
            }
            if (namedPart != null)
                return Id(namedPart.position);
            if (!(collider is TerrainCollider terrainCollider))
                return null;
            var terrain = terrainCollider.GetComponent<Terrain>();
            if (terrain == null || terrain.terrainData == null || !terrain.drawTreesAndFoliage)
                return null;
            var data = terrain.terrainData;
            var prototypes = data.treePrototypes;
            var origin = terrain.transform.position;
            float nearest = float.PositiveInfinity;
            string target = null;
            foreach (var instance in data.treeInstances)
            {
                if (instance.prototypeIndex < 0 || instance.prototypeIndex >= prototypes.Length ||
                    prototypes[instance.prototypeIndex].prefab == null ||
                    !TreeHarvestGeometry.IsTree(prototypes[instance.prototypeIndex].prefab.name))
                    continue;
                var feet = origin + Vector3.Scale(instance.position, data.size);
                var offset = contact - feet;
                float radius = Mathf.Clamp(.4f * instance.widthScale, .3f, .55f);
                float height = Mathf.Clamp(2.2f * instance.heightScale, 1.35f, 3.2f);
                float distance = offset.x * offset.x + offset.z * offset.z;
                // A hit on the ground next to a terrain tree is not a trunk hit.
                if (offset.y < .15f || offset.y > height || distance > radius * radius || distance >= nearest)
                    continue;
                target = Id(feet);
                nearest = distance;
            }
            return target;
        }

        private static string Id(Vector3 position)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1}:{2}",
                Mathf.RoundToInt(position.x * 4), Mathf.RoundToInt(position.y * 4), Mathf.RoundToInt(position.z * 4));
        }
    }
}
