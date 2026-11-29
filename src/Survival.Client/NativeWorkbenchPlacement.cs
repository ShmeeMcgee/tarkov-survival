using System;
using EFT;
using UnityEngine;

namespace TarkovSurvival.Client
{
    internal static class NativeWorkbenchPlacement
    {
        internal static string LastFailure { get; private set; }
        internal static bool TryPosition(GameWorld world, Player actor, out WorldPosition position)
        {
            position = null;
            LastFailure="No reachable level surface.";
            var camera = RaidAim.CameraFor(actor);
            if (camera == null || !RaidAim.TryHit(RaidAim.CenterRay(camera), actor, 4f, out var hit) ||
                hit.normal.y < .8f || hit.rigidbody != null) return false;
            var terrain = RaidArrivalTerrain.WithSavedPlacements(world.LocationId, actor.ProfileId, actor.gameObject.transform);
            var candidate = new WorldPosition { Map = world.LocationId, X = hit.point.x, Y = hit.point.y + .02f, Z = hit.point.z };
            float low=float.PositiveInfinity, high=float.NegativeInfinity;
            foreach (float x in new[] { -.54f, 0, .54f }) foreach (float z in new[] { -.27f, 0, .27f })
            {
                if (!terrain.TryGetFeetHeight(candidate.X+x, candidate.Y, candidate.Z+z, out float ground))
                { LastFailure="Workbench footprint lacks support."; return false; }
                low=Mathf.Min(low,ground); high=Mathf.Max(high,ground);
            }
            if(high-low>.18f) { LastFailure="Workbench ground varies too much across its footprint."; return false; }
            candidate.Y=high+.02f;
            if (!terrain.CanStandAt(candidate)) { LastFailure=terrain.LastRejection; return false; }
            var center = new Vector3(candidate.X, candidate.Y + BaseMarkerStore.WorkbenchHeight/2, candidate.Z);
            var half = new Vector3(BaseMarkerStore.WorkbenchWidth/2-.015f, BaseMarkerStore.WorkbenchHeight/2-.04f,
                BaseMarkerStore.WorkbenchDepth/2-.015f);
            var blocked=System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Where(Physics.OverlapBox(center, half, Quaternion.identity, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore), c => !RaidAim.IsWater(c)));
            if (blocked.Length != 0) { LastFailure="Workbench volume intersects "+blocked[0].name; return false; }
            LastFailure=null; position = candidate; return true;
        }

        internal static GameObject Create(WorldPosition point, bool active)
        {
            var root = new GameObject("Survival wood workbench");
            root.SetActive(false);
            root.transform.position = new Vector3(point.X, point.Y, point.Z);
            try
            {
                Part(root, "Work surface", new Vector3(0,.84f,0), new Vector3(1.2f,.12f,.65f));
                foreach(float x in new[]{-.49f,.49f}) foreach(float z in new[]{-.22f,.22f})
                    Part(root, "Leg", new Vector3(x,.4f,z), new Vector3(.12f,.8f,.12f));
                Part(root, "Shelf", new Vector3(0,.18f,0), new Vector3(1.08f,.08f,.5f));
                var body=root.AddComponent<BoxCollider>(); body.center=new Vector3(0,.45f,0); body.size=new Vector3(1.2f,.9f,.65f);
                // Real tools on the work surface (the game's own item models; decoration only, never items you can take).
                foreach (var (x, template) in new[] { (-.36f, "590c2e1186f77425357b6124"), (.08f, "590c2d8786f774245b1f03f3"), (.34f, "590c2b4386f77425357b6123") })
                {
                    var spot = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    spot.name = "Tool spot"; spot.transform.SetParent(root.transform, false);
                    spot.transform.localPosition = new Vector3(x, .905f, .04f); spot.transform.localScale = new Vector3(.22f, .01f, .18f);
                    spot.GetComponent<Collider>().enabled = false;
                    SurvivalMaterials.Apply(spot.GetComponent<Renderer>(), SurfaceKind.Planks);
                    CampGoods.AddExact(spot, template);
                }
                root.SetActive(active);
                CampGoods.ReplaceAll(null);
                return root;
            }
            catch { UnityEngine.Object.Destroy(root); throw; }
        }

        private static void Part(GameObject root, string name, Vector3 position, Vector3 scale)
        {
            var part=GameObject.CreatePrimitive(PrimitiveType.Cube);
            part.name=name; part.transform.SetParent(root.transform,false); part.transform.localPosition=position; part.transform.localScale=scale;
            part.GetComponent<Collider>().enabled=false;
            SurvivalMaterials.Apply(part.GetComponent<Renderer>(),SurfaceKind.Planks);
        }
    }
}
