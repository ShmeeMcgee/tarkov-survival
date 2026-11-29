using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Trader camps (Claude, 2026-11-23, user: "make their whole little trading area a bit more advanced"). Around the
    // plank desk: a canvas awning over the trader, stacked supply crates, a banner in the trader's colour and either
    // a campfire (outdoors) or a lantern (under a roof). Built from the same runtime materials as player bases, no
    // external assets. Every prop group is snapped to the ground and skipped if it would clip into the world, so a
    // tight spot simply gets a plainer camp. Visual only, except crates/posts which are solid like real props.
    internal static class CampDressing
    {
        internal static void Dress(GameObject desk, TraderSpot spot, Player actor, ManualLogSource log)
        {
            try
            {
                var root = new GameObject("Camp dressing");
                root.transform.SetParent(desk.transform, false);
                int mask = LayersMaskController.PlayerCollisionsMask;
                float ground = desk.transform.position.y - .4f;
                bool roofed = Physics.Raycast(desk.transform.position + Vector3.up * 1.2f, Vector3.up, 12f, mask, QueryTriggerInteraction.Ignore);
                var placed = new List<string>();

                // Awning over the trader (the trader stands at local z -0.85).
                if (!roofed && Clear(desk, new Vector3(0, 1.1f, -.95f), new Vector3(2.3f, 2.2f, 1.6f), mask, actor))
                {
                    var awning = Group(root, "Awning");
                    foreach (var post in new[] { new Vector3(-1.05f, 0, -.25f), new Vector3(1.05f, 0, -.25f), new Vector3(-1.05f, 0, -1.65f), new Vector3(1.05f, 0, -1.65f) })
                    {
                        float height = post.z > -1 ? 2.35f : 2.05f;
                        Part(awning, "Post", post + new Vector3(0, height * .5f - .4f, 0), new Vector3(.09f, height, .09f), SurfaceKind.Logs, true);
                    }
                    var roof = Part(awning, "Canvas roof", new Vector3(0, 1.82f, -.95f), new Vector3(2.4f, .03f, 1.65f), SurfaceKind.Canvas, false, spot.Accent, .45f);
                    roof.transform.localRotation = Quaternion.Euler(-11f, 0, 0);
                    Part(awning, "Ridge pole", new Vector3(0, 1.93f, -.25f), new Vector3(2.25f, .07f, .07f), SurfaceKind.Logs, false);
                    placed.Add("awning");
                }

                // Supply crates behind and beside the trader.
                if (Clear(desk, new Vector3(1.45f, .0f, -1.0f), new Vector3(.75f, .9f, .75f), mask, actor))
                {
                    var crates = Group(root, "Crates");
                    Part(crates, "Crate", Snap(desk, new Vector3(1.45f, 0, -1.0f), .3f, ground), new Vector3(.62f, .6f, .62f), SurfaceKind.Crate, true);
                    var top = Part(crates, "Crate small", Snap(desk, new Vector3(1.42f, 0, -1.0f), .83f, ground), new Vector3(.44f, .44f, .44f), SurfaceKind.Crate, true);
                    top.transform.localRotation = Quaternion.Euler(0, 17f, 0);
                    placed.Add("crates");
                }
                if (Clear(desk, new Vector3(-1.5f, .0f, -1.25f), new Vector3(.6f, .6f, .9f), mask, actor))
                {
                    var crate = Part(Group(root, "Long crate"), "Crate long", Snap(desk, new Vector3(-1.5f, 0, -1.25f), .22f, ground), new Vector3(.5f, .44f, .85f), SurfaceKind.Crate, true);
                    crate.transform.localRotation = Quaternion.Euler(0, -8f, 0);
                    placed.Add("long crate");
                }

                // Banner pole in the trader's colour, beside the desk on the visitor side.
                if (Clear(desk, new Vector3(-1.35f, 1.2f, .45f), new Vector3(.3f, 2.2f, .3f), mask, actor))
                {
                    var banner = Group(root, "Banner");
                    Part(banner, "Banner pole", Snap(desk, new Vector3(-1.35f, 0, .45f), 1.25f, ground), new Vector3(.07f, 2.5f, .07f), SurfaceKind.Logs, true);
                    Part(banner, "Banner cloth", Snap(desk, new Vector3(-1.35f, 0, .45f) + new Vector3(.32f, 0, 0), 1.95f, ground), new Vector3(.6f, .85f, .02f), SurfaceKind.Canvas, false, spot.Accent, .85f);
                    if (spot.Name == "Therapist")
                    {
                        // White medical cross on Therapist's red banner (both faces).
                        var at = Snap(desk, new Vector3(-1.35f, 0, .45f) + new Vector3(.32f, 0, 0), 1.95f, ground);
                        foreach (float face in new[] { .012f, -.012f })
                        {
                            Part(banner, "Banner cross", at + new Vector3(0, 0, face), new Vector3(.34f, .1f, .004f), SurfaceKind.Logs, false, new Color(.95f, .95f, .93f), 1f);
                            Part(banner, "Banner cross", at + new Vector3(0, 0, face), new Vector3(.1f, .34f, .004f), SurfaceKind.Logs, false, new Color(.95f, .95f, .93f), 1f);
                        }
                    }
                    placed.Add("banner");
                }

                // Light: a campfire in front-right when outdoors, otherwise a lantern on the desk.
                if (!roofed && Clear(desk, new Vector3(2.0f, .3f, 1.5f), new Vector3(1.3f, .7f, 1.3f), mask, actor))
                {
                    var fire = Group(root, "Campfire");
                    var center = new Vector3(2.0f, 0, 1.5f);
                    float floor = Snap(desk, center, 0, ground).y;
                    for (int i = 0; i < 9; i++)
                    {
                        var at = center + Quaternion.Euler(0, i * 40f, 0) * Vector3.forward * .52f;
                        var stone = Part(fire, "Stone", new Vector3(at.x, floor + .07f, at.z), new Vector3(.2f, .14f, .17f), SurfaceKind.Stone, false, new Color(.42f, .42f, .4f), 1f);
                        stone.transform.localRotation = Quaternion.Euler(0, i * 40f + 13f, 0);
                        // Rounded like river stones rather than boxes (Unity's built-in sphere mesh, flattened by the scale).
                        var stoneMesh = stone.GetComponent<MeshFilter>();
                        if (stoneMesh != null && SphereMesh != null) stoneMesh.sharedMesh = SphereMesh;
                    }
                    for (int i = 0; i < 3; i++)
                    {
                        var log1 = Part(fire, "Firewood", new Vector3(center.x, floor + .12f, center.z), new Vector3(.1f, .1f, .7f), SurfaceKind.Logs, false);
                        log1.transform.localRotation = Quaternion.Euler(14f, i * 60f, 0);
                    }
                    Part(fire, "Embers", new Vector3(center.x, floor + .06f, center.z), new Vector3(.32f, .05f, .32f), SurfaceKind.Logs, false, new Color(1f, .42f, .08f), 1f);
                    var blocker = fire.gameObject.AddComponent<BoxCollider>();
                    blocker.center = new Vector3(center.x, floor + .2f, center.z); blocker.size = new Vector3(1.1f, .4f, 1.1f);
                    AddLight(fire, new Vector3(center.x, floor + .55f, center.z), new Color(1f, .55f, .2f), 7.5f, 1.7f);
                    placed.Add("campfire");
                }
                else
                {
                    // A hurricane lantern: dark metal base, four corner rods, a warm glowing glass core, a cap and a wire handle.
                    var lantern = Group(root, "Lantern");
                    var metal = new Color(.12f, .12f, .11f);
                    Part(lantern, "Lantern base", new Vector3(-.42f, .39f, .08f), new Vector3(.13f, .025f, .13f), SurfaceKind.Logs, false, metal, 1f);
                    foreach (var corner in new[] { new Vector2(-.055f, -.055f), new Vector2(.055f, -.055f), new Vector2(-.055f, .055f), new Vector2(.055f, .055f) })
                        Part(lantern, "Lantern rod", new Vector3(-.42f + corner.x, .47f, .08f + corner.y), new Vector3(.012f, .15f, .012f), SurfaceKind.Logs, false, metal, 1f);
                    Part(lantern, "Lantern glass", new Vector3(-.42f, .47f, .08f), new Vector3(.085f, .13f, .085f), SurfaceKind.Logs, false, new Color(1f, .82f, .45f), 1f);
                    Part(lantern, "Lantern cap", new Vector3(-.42f, .555f, .08f), new Vector3(.1f, .03f, .1f), SurfaceKind.Logs, false, metal, 1f);
                    Part(lantern, "Lantern chimney", new Vector3(-.42f, .585f, .08f), new Vector3(.05f, .03f, .05f), SurfaceKind.Logs, false, metal, 1f);
                    Part(lantern, "Lantern handle", new Vector3(-.42f, .63f, .08f), new Vector3(.11f, .01f, .01f), SurfaceKind.Logs, false, metal, 1f);
                    foreach (float side in new[] { -.055f, .055f })
                        Part(lantern, "Lantern handle side", new Vector3(-.42f + side, .605f, .08f), new Vector3(.01f, .05f, .01f), SurfaceKind.Logs, false, metal, 1f);
                    AddLight(lantern, new Vector3(-.42f, .62f, .08f), new Color(1f, .75f, .4f), 5f, 1.1f);
                    placed.Add("lantern");
                }
                Outpost(root, desk, spot, actor, mask, ground, roofed, placed);
                // Make the colliders above visible to aim/placement checks done later this frame.
                Physics.SyncTransforms();
                log.LogInfo(spot.Name + "'s camp dressed: " + (placed.Count == 0 ? "desk only (tight spot)" : string.Join(", ", placed)) + (roofed ? " (under a roof)" : "") + ".");
            }
            catch (Exception error) { log.LogWarning(spot.Name + "'s camp dressing failed; the desk still works: " + error.Message); }
        }

        private static Transform Group(GameObject root, string name)
        {
            var group = new GameObject(name);
            group.transform.SetParent(root.transform, false);
            return group.transform;
        }

        // Desk-local point on the ground under (x, z), raised by `lift`; falls back to the desk's floor.
        private static Vector3 Snap(GameObject desk, Vector3 local, float lift, float ground)
        {
            var world = desk.transform.TransformPoint(new Vector3(local.x, 0, local.z));
            float y = ground;
            if (GroundBelow(desk, world, out float found)) y = found;
            var back = desk.transform.InverseTransformPoint(new Vector3(world.x, y, world.z));
            return new Vector3(local.x, back.y + lift, local.z);
        }

        // Empty space (other than this camp and the player) for a prop group, and ground within reach below it.
        private static bool Clear(GameObject desk, Vector3 local, Vector3 size, int mask, Player actor)
        {
            var center = desk.transform.TransformPoint(local + new Vector3(0, .25f, 0));
            var hits = Physics.OverlapBox(center, size * .5f, desk.transform.rotation, mask, QueryTriggerInteraction.Ignore)
                .Where(c => c != null && !c.transform.IsChildOf(desk.transform) && (actor == null || !c.transform.IsChildOf(actor.gameObject.transform))).ToArray();
            if (hits.Length != 0) return false;
            var foot = desk.transform.TransformPoint(new Vector3(local.x, 0, local.z));
            return GroundBelow(desk, foot, out float y) && Mathf.Abs(y - (desk.transform.position.y - .4f)) < .7f;
        }

        // First world surface below a point, ignoring the camp itself (desk, trader, earlier props).
        private static bool GroundBelow(GameObject desk, Vector3 point, out float y)
        {
            y = 0;
            foreach (var hit in Physics.RaycastAll(point + Vector3.up * 1.2f, Vector3.down, 2.6f, LayersMaskController.PlayerCollisionsMask, QueryTriggerInteraction.Ignore).OrderBy(h => h.distance))
            {
                if (hit.collider == null || hit.transform.IsChildOf(desk.transform)) continue;
                y = hit.point.y; return true;
            }
            return false;
        }

        private static GameObject Part(Transform parent, string name, Vector3 local, Vector3 size, SurfaceKind kind, bool solid, Color? tint = null, float tintAmount = 0)
        {
            var part = GameObject.CreatePrimitive(PrimitiveType.Cube);
            part.name = name;
            if (!solid) UnityEngine.Object.Destroy(part.GetComponent<Collider>());
            part.transform.SetParent(parent, false);
            part.transform.localPosition = local; part.transform.localScale = size;
            var renderer = part.GetComponent<Renderer>();
            // The construction shader ignores _Color, so colour comes from a small solid texture (cached per colour).
            if (!tint.HasValue) SurvivalMaterials.Apply(renderer, kind);
            else
            {
                var colour = Color.Lerp(new Color(.78f, .74f, .66f), tint.Value, tintAmount);
                // Cloth in the trader's colour keeps a native tarp weave; stones, embers and lantern parts are plain colour.
                if (kind == SurfaceKind.Canvas) SurvivalMaterials.ApplyTinted(renderer, kind, Color.Lerp(Color.white, colour, .8f), Solid(colour));
                // Fire-pit stones: the map's own rock surface, slightly darkened; plain grey until one is found.
                else if (kind == SurfaceKind.Stone) SurvivalMaterials.ApplyTinted(renderer, kind, new Color(.85f, .85f, .82f), Solid(colour));
                // Painted cases/crates keep their boards and take the paint colour.
                else if (kind == SurfaceKind.Crate) SurvivalMaterials.ApplyTinted(renderer, kind, colour, Solid(colour));
                else SurvivalMaterials.ApplySolid(renderer, Solid(colour));
            }
            return part;
        }


        // ---- Outpost dressing (Claude, Nov 24): makes each camp read as a built trading post, themed per trader. ----
        private static void Outpost(GameObject root, GameObject desk, TraderSpot spot, Player actor, int mask, float ground, bool roofed, List<string> placed)
        {
            string name = spot.Name ?? "";
            // Name board on two short posts at the front-left (front-right if the left is blocked), facing visitors.
            float signX = Clear(desk, new Vector3(-2.2f, 1.0f, .9f), new Vector3(1.4f, 2.0f, .3f), mask, actor) ? -2.2f
                : Clear(desk, new Vector3(2.2f, 1.0f, .9f), new Vector3(1.4f, 2.0f, .3f), mask, actor) ? 2.2f
                : Clear(desk, new Vector3(-1.6f, 1.0f, 1.25f), new Vector3(1.4f, 2.0f, .3f), mask, actor) ? -1.6f : 0f;
            if (signX != 0f)
            {
                float signZ = signX == -1.6f ? 1.25f : .9f;
                var sign = Group(root.transform.gameObject, "Name sign");
                foreach (float x in new[] { signX - .55f, signX + .55f })
                    Part(sign, "Sign post", Snap(desk, new Vector3(x, 0, signZ), .8f, ground), new Vector3(.08f, 1.65f, .08f), SurfaceKind.Logs, true);
                var board = Part(sign, "Sign board", Snap(desk, new Vector3(signX, 0, signZ), 1.38f, ground), new Vector3(1.3f, .34f, .04f), SurfaceKind.Planks, false);
                AddText(board.transform, name.ToUpperInvariant(), new Color(.16f, .12f, .08f));
                // A small hooded lamp over the board so the name reads at night (warm, short range, flickers like the lantern).
                Part(sign, "Sign lamp", Snap(desk, new Vector3(signX, 0, signZ + .12f), 1.66f, ground), new Vector3(.1f, .06f, .1f), SurfaceKind.Logs, false, new Color(.18f, .18f, .18f), 1f);
                AddLight(sign, Snap(desk, new Vector3(signX, 0, signZ + .45f), 1.62f, ground), new Color(1f, .78f, .45f), 2.6f, .9f);
                placed.Add("name sign");
            }
            // Shelf unit with goods along the back of the stall (between the awning's back posts).
            if (Clear(desk, new Vector3(0, .8f, -1.75f), new Vector3(1.4f, 1.6f, .45f), mask, actor))
            {
                var shelf = Group(root.transform.gameObject, "Shelves");
                foreach (float x in new[] { -.64f, .64f })
                    Part(shelf, "Shelf side", Snap(desk, new Vector3(x, 0, -1.78f), .72f, ground), new Vector3(.04f, 1.5f, .36f), SurfaceKind.Planks, true);
                for (int level = 0; level < 3; level++)
                {
                    float y = .12f + level * .5f;
                    Part(shelf, "Shelf", Snap(desk, new Vector3(0, 0, -1.78f), y, ground), new Vector3(1.24f, .03f, .34f), SurfaceKind.Planks, false);
                    Goods(shelf, desk, ground, name, level, y + .015f, spot.Accent);
                }
                placed.Add("shelves");
            }
            // Sandbag walls at the front corners for the military-minded traders.
            bool military = name == "Prapor" || name == "Peacekeeper" || name == "Skier" || name == "Fence";
            if (military)
                foreach (float side in new[] { -1f, 1f })
                {
                    var at = new Vector3(side * 2.4f, 0, .2f);
                    if (!Clear(desk, at + new Vector3(0, .35f, 0), new Vector3(.7f, .7f, 1.4f), mask, actor)) continue;
                    var bags = Group(root.transform.gameObject, "Sandbags");
                    for (int row = 0; row < 3; row++)
                        for (int i = 0; i < 3 - (row == 2 ? 1 : 0); i++)
                        {
                            var bag = Part(bags, "Sandbag", Snap(desk, at + new Vector3(0, 0, -.42f + i * .42f + (row % 2) * .21f), .1f + row * .19f, ground), new Vector3(.36f, .2f, .44f), SurfaceKind.Logs, row == 0, new Color(.55f, .48f, .34f), 1f);   // plain burlap colour (map tarps can be green vinyl)
                            bag.transform.localRotation = Quaternion.Euler(0, 90f + (i * 7 - 7), 0);
                            Round(bag);
                        }
                    placed.Add("sandbags");
                }
            // One themed piece per trader.
            // Themed piece: the first clear spot of six around the stall (back corners, front corners, sides), with a footprint
            // sized to the piece (Therapist's stacked cases are small; the rack and generator need more room).
            var footprint = name == "Therapist" ? new Vector3(.65f, .75f, .5f) : name == "Storyteller" ? new Vector3(.95f, .8f, .65f) : new Vector3(1.0f, 1.0f, 1.0f);
            var spots = new[] { new Vector3(2.35f, 0, -.9f), new Vector3(-2.35f, 0, -.9f), new Vector3(1.9f, 0, .95f), new Vector3(-1.9f, 0, .95f),
                new Vector3(2.7f, 0, 0), new Vector3(-2.7f, 0, 0) };
            var theme = Vector3.zero; bool found = false;
            foreach (var place in spots)
                if (Clear(desk, place + new Vector3(0, footprint.y * .5f + .02f, 0), footprint, mask, actor)) { theme = place; found = true; break; }
            if (!found)
            {
                // No ground spot (sloped or crowded camps): a trader whose theme fits on a crate puts it on top of the supply crates.
                if (name == "Therapist" && placed.Contains("crates"))
                {
                    var onCrates = Group(root.transform.gameObject, "Theme");
                    var at = Snap(desk, new Vector3(1.42f, 0, -1.0f), 1.16f, ground);
                    var kit = Part(onCrates, "Medical case", at, new Vector3(.4f, .22f, .3f), SurfaceKind.Crate, false, new Color(.92f, .92f, .9f), .9f);
                    kit.transform.localRotation = Quaternion.Euler(0, -12f, 0);
                    Part(onCrates, "Red cross bar", at + kit.transform.localRotation * new Vector3(0, 0, .155f), new Vector3(.14f, .04f, .01f), SurfaceKind.Logs, false, new Color(.8f, .1f, .1f), 1f).transform.localRotation = kit.transform.localRotation;
                    Part(onCrates, "Red cross bar", at + kit.transform.localRotation * new Vector3(0, 0, .155f), new Vector3(.04f, .14f, .01f), SurfaceKind.Logs, false, new Color(.8f, .1f, .1f), 1f).transform.localRotation = kit.transform.localRotation;
                    CampGoods.AddExact(Part(onCrates, "Medicine case spot", at + new Vector3(.05f, .12f, -.05f), new Vector3(.2f, .01f, .15f), SurfaceKind.Crate, false, new Color(.9f, .9f, .88f), 1f), "5aafbcd986f7745e590fff23");
                    placed.Add("medical case (on crates)");
                }
                return;
            }
            var extra = Group(root.transform.gameObject, "Theme");
            switch (name)
            {
                case "Therapist":
                    for (int i = 0; i < 2; i++)
                    {
                        var box = Part(extra, "Medical case", Snap(desk, theme + new Vector3(0, 0, i * .02f), .17f + i * .34f, ground), new Vector3(.55f - i * .1f, .34f, .4f), SurfaceKind.Crate, true, new Color(.92f, .92f, .9f), .9f);
                        Part(extra, "Red cross bar", box.transform.localPosition + new Vector3(0, 0, .205f), new Vector3(.18f, .05f, .01f), SurfaceKind.Logs, false, new Color(.8f, .1f, .1f), 1f);
                        Part(extra, "Red cross bar", box.transform.localPosition + new Vector3(0, 0, .205f), new Vector3(.05f, .18f, .01f), SurfaceKind.Logs, false, new Color(.8f, .1f, .1f), 1f);
                    }
                    CampGoods.AddExact(Part(extra, "Medicine case spot", Snap(desk, theme + new Vector3(0, 0, .02f), .69f, ground), new Vector3(.25f, .01f, .2f), SurfaceKind.Crate, false, new Color(.9f, .9f, .88f), 1f), "5aafbcd986f7745e590fff23");
                    placed.Add("medical cases"); break;
                case "Jaeger":
                    for (int row = 0; row < 3; row++)
                        for (int i = 0; i < 4 - row; i++)
                        {
                            // Built-in cylinder: axis Y, 2 units tall -> lay it along Z.
                            var log = Part(extra, "Firewood log", Snap(desk, theme + new Vector3(-.3f + i * .2f + row * .1f, 0, 0), .09f + row * .17f, ground), new Vector3(.17f, .45f, .17f), SurfaceKind.Logs, row == 0);
                            log.transform.localRotation = Quaternion.Euler(90f, 0, 0);
                            Round(log, true);
                        }
                    CampGoods.AddExact(Part(extra, "Axe spot", Snap(desk, theme + new Vector3(.05f, 0, 0), .52f, ground), new Vector3(.3f, .01f, .15f), SurfaceKind.Logs, false, new Color(.3f, .25f, .2f), 1f), "5bc9c1e2d4351e00367fbcf0");
                    placed.Add("firewood"); break;
                case "Mechanic":
                    Part(extra, "Generator", Snap(desk, theme, .3f, ground), new Vector3(.75f, .5f, .5f), SurfaceKind.Logs, true, new Color(.22f, .3f, .2f), 1f);
                    Part(extra, "Generator frame", Snap(desk, theme, .58f, ground), new Vector3(.8f, .05f, .55f), SurfaceKind.Logs, false, new Color(.1f, .1f, .1f), 1f);
                    CampGoods.AddExact(Part(extra, "Fuel can", Snap(desk, theme + new Vector3(.55f, 0, .1f), .2f, ground), new Vector3(.18f, .4f, .3f), SurfaceKind.Logs, true, new Color(.55f, .1f, .08f), 1f), "5d1b371186f774253763a656");
                    CampGoods.AddExact(Part(extra, "Battery spot", Snap(desk, theme + new Vector3(-.6f, 0, .15f), .1f, ground), new Vector3(.3f, .2f, .2f), SurfaceKind.Logs, false, new Color(.2f, .2f, .2f), 1f), "5733279d245977289b77ec24");
                    CampGoods.AddExact(Part(extra, "Motor spot", Snap(desk, theme + new Vector3(-.15f, 0, 0), .61f, ground), new Vector3(.3f, .01f, .25f), SurfaceKind.Logs, false, new Color(.15f, .15f, .15f), 1f), "5d1b2fa286f77425227d1674");
                    CampGoods.AddExact(Part(extra, "Cord spot", Snap(desk, theme + new Vector3(.25f, 0, .05f), .61f, ground), new Vector3(.2f, .01f, .2f), SurfaceKind.Logs, false, new Color(.15f, .15f, .15f), 1f), "59e36c6f86f774176c10a2a7");
                    placed.Add("generator"); break;
                case "Ragman":
                    foreach (float x in new[] { -.45f, .45f })
                        Part(extra, "Rack post", Snap(desk, theme + new Vector3(x, 0, 0), .8f, ground), new Vector3(.05f, 1.6f, .05f), SurfaceKind.Logs, true);
                    Part(extra, "Rack rail", Snap(desk, theme, 1.58f, ground), new Vector3(.95f, .04f, .04f), SurfaceKind.Logs, false);
                    var colours = new[] { new Color(.2f, .25f, .15f), new Color(.35f, .2f, .15f), new Color(.15f, .2f, .3f), new Color(.5f, .45f, .35f) };
                    for (int i = 0; i < 4; i++)
                        Part(extra, "Hanging coat", Snap(desk, theme + new Vector3(-.33f + i * .22f, 0, 0), 1.2f, ground), new Vector3(.05f, .7f, .42f), SurfaceKind.Canvas, false, colours[i], .9f);
                    // Real gear for sale at the foot of the rack: two bags and a chest rig on the ground, a beanie and shemagh on a crate.
                    foreach (var (offset, template) in new[] { (new Vector3(-.75f, 0, .1f), "56e335e4d2720b6c058b456d"), (new Vector3(.75f, 0, .05f), "56e33680d2720be2748b4576"), (new Vector3(.1f, 0, .45f), "5648a69d4bdc2ded0b8b457b") })
                        CampGoods.AddExact(Part(extra, "Gear spot", Snap(desk, theme + offset, .01f, ground), new Vector3(.3f, .02f, .3f), SurfaceKind.Canvas, false, new Color(.3f, .3f, .25f), 1f), template);
                    Part(extra, "Gear crate", Snap(desk, theme + new Vector3(-.45f, 0, .55f), .18f, ground), new Vector3(.4f, .36f, .3f), SurfaceKind.Crate, true);
                    CampGoods.AddExact(Part(extra, "Beanie spot", Snap(desk, theme + new Vector3(-.55f, 0, .55f), .37f, ground), new Vector3(.12f, .01f, .12f), SurfaceKind.Canvas, false, new Color(.3f, .3f, .25f), 1f), "5bd073c986f7747f627e796c");
                    CampGoods.AddExact(Part(extra, "Shemagh spot", Snap(desk, theme + new Vector3(-.35f, 0, .55f), .37f, ground), new Vector3(.12f, .01f, .12f), SurfaceKind.Canvas, false, new Color(.3f, .3f, .25f), 1f), "5ab8f85d86f7745cd93a1cf5");
                    placed.Add("clothing rack"); break;
                case "Peacekeeper":
                    Part(extra, "Radio", Snap(desk, theme, .2f, ground), new Vector3(.45f, .4f, .3f), SurfaceKind.Logs, true, new Color(.25f, .28f, .22f), 1f);
                    CampGoods.AddExact(Part(extra, "Radio repeater spot", Snap(desk, theme + new Vector3(0, 0, 0), .44f, ground), new Vector3(.2f, .06f, .15f), SurfaceKind.Logs, false, new Color(.2f, .2f, .2f), 1f), "63a0b2eabea67a6d93009e52");
                    Part(extra, "Radio antenna", Snap(desk, theme + new Vector3(.15f, 0, 0), .9f, ground), new Vector3(.015f, 1.0f, .015f), SurfaceKind.Logs, false, new Color(.1f, .1f, .1f), 1f);
                    placed.Add("radio"); break;
                case "Fence":
                    // A tarp-covered heap with real junk on and around it (the things Fence buys and sells).
                    var heap = Part(extra, "Junk heap", Snap(desk, theme, .17f, ground), new Vector3(.8f, .34f, .7f), SurfaceKind.Canvas, true, new Color(.3f, .3f, .28f), .9f);
                    Round(heap);
                    var junk = new[] { (new Vector3(-.62f, 0, .1f), .01f, "5733279d245977289b77ec24"), (new Vector3(.6f, 0, -.05f), .01f, "5d1b2fa286f77425227d1674"),
                        (new Vector3(.1f, 0, .5f), .01f, "59e35cbb86f7741778269d83"), (new Vector3(-.25f, 0, .45f), .01f, "590a3efd86f77437d351a25b"),
                        (new Vector3(.4f, 0, .4f), .01f, "5d1b327086f7742525194449"), (new Vector3(0, 0, 0), .34f, "590a3b0486f7743954552bdb"),
                        (new Vector3(-.15f, 0, -.1f), .3f, "56742c324bdc2d150f8b456d"), (new Vector3(.2f, 0, .05f), .3f, "590a3c0a86f774385a33c450") };
                    foreach (var (offset, height, template) in junk)
                        CampGoods.AddExact(Part(extra, "Junk spot", Snap(desk, theme + offset, height, ground), new Vector3(.2f, .01f, .2f), SurfaceKind.Canvas, false, new Color(.3f, .3f, .28f), 1f), template);
                    placed.Add("junk heap"); break;
                case "Storyteller":
                    // A reading table: plank top on a crate, stacked books, a rolled map and a candle jar.
                    Part(extra, "Table crate", Snap(desk, theme, .3f, ground), new Vector3(.7f, .6f, .45f), SurfaceKind.Crate, true);
                    Part(extra, "Table top", Snap(desk, theme, .62f, ground), new Vector3(.9f, .04f, .6f), SurfaceKind.Planks, false);
                    var bookColours = new[] { new Color(.45f, .12f, .1f), new Color(.15f, .22f, .35f), new Color(.2f, .3f, .15f), new Color(.5f, .4f, .2f) };
                    for (int i = 0; i < 4; i++)
                    {
                        var book = Part(extra, "Book", Snap(desk, theme + new Vector3(-.25f, 0, -.05f), .66f + i * .045f, ground), new Vector3(.26f - i * .02f, .04f, .2f - i * .01f), SurfaceKind.Logs, false, bookColours[i], 1f);
                        book.transform.localRotation = Quaternion.Euler(0, i * 11f - 10f, 0);
                    }
                    // Real diaries on top of the stack.
                    CampGoods.AddExact(Part(extra, "Diary spot", Snap(desk, theme + new Vector3(.02f, 0, -.12f), .66f, ground), new Vector3(.18f, .02f, .14f), SurfaceKind.Logs, false, new Color(.3f, .2f, .1f), 1f), "590c645c86f77412b01304d9");
                    CampGoods.AddExact(Part(extra, "Slim diary spot", Snap(desk, theme + new Vector3(.32f, 0, .12f), .66f, ground), new Vector3(.14f, .02f, .1f), SurfaceKind.Logs, false, new Color(.3f, .2f, .1f), 1f), "590c651286f7741e566b6461");
                    CampGoods.AddExact(Part(extra, "Map spot", Snap(desk, theme + new Vector3(.12f, 0, .12f), .66f, ground), new Vector3(.2f, .02f, .15f), SurfaceKind.Canvas, false, new Color(.85f, .78f, .6f), 1f), "5a8036fb86f77407252ddc02");
                    Part(extra, "Candle jar", Snap(desk, theme + new Vector3(.3f, 0, -.15f), .7f, ground), new Vector3(.07f, .1f, .07f), SurfaceKind.Logs, false, new Color(.95f, .9f, .75f), 1f);
                    placed.Add("reading table"); break;
                default:   // Prapor, Skier and any other: stacked ammo/supply crates
                    for (int i = 0; i < 3; i++)
                    {
                        var crate = Part(extra, "Ammo crate", Snap(desk, theme + new Vector3(0, 0, i < 2 ? -.2f + i * .4f : 0), .14f + (i == 2 ? .28f : 0), ground), new Vector3(.6f, .28f, .36f), SurfaceKind.Crate, true, new Color(.32f, .38f, .24f), .9f);
                        crate.transform.localRotation = Quaternion.Euler(0, i * 4f, 0);
                    }
                    // Real cases: Prapor's ammunition case on top and a grenade case in front; Skier's money case on top and a
                    // weapon case in front.
                    CampGoods.AddExact(Part(extra, "Case spot", Snap(desk, theme, .565f, ground), new Vector3(.3f, .01f, .2f), SurfaceKind.Crate, false, new Color(.3f, .3f, .25f), 1f),
                        name == "Skier" ? "59fb016586f7746d0d4b423a" : "5aafbde786f774389d0cbc0f");
                    CampGoods.AddExact(Part(extra, "Case spot", Snap(desk, theme + new Vector3(.55f, 0, .35f), .01f, ground), new Vector3(.3f, .01f, .2f), SurfaceKind.Crate, false, new Color(.3f, .3f, .25f), 1f),
                        name == "Skier" ? "59fb023c86f7746d0d4b423c" : "5e2af55f86f7746d4159f07c");
                    placed.Add("supply crates"); break;
            }
        }

        // Small goods on a shelf level, by theme: cases/boxes, sacks, jars.
        private static void Goods(Transform shelf, GameObject desk, float ground, string trader, int level, float y, Color accent)
        {
            var random = new System.Random(trader.GetHashCode() * 31 + level);
            float x = -.52f;
            while (x < .5f)
            {
                double roll = random.NextDouble();
                float w;
                if (roll < .45)
                {
                    w = .14f + (float)random.NextDouble() * .12f;
                    var colour = trader == "Therapist" ? new Color(.9f, .9f, .88f) : Color.Lerp(new Color(.45f, .4f, .3f), accent, .4f);
                    var box = Part(shelf, "Goods box", Snap(desk, new Vector3(x + w / 2, 0, -1.78f), y + .06f, ground), new Vector3(w, .12f + (float)random.NextDouble() * .08f, .2f), SurfaceKind.Crate, false, colour, .8f);
                    box.transform.localRotation = Quaternion.Euler(0, (float)random.NextDouble() * 20f - 10f, 0);
                    CampGoods.Add(box, trader);
                }
                else if (roll < .8)
                {
                    w = .16f;
                    var sack = Part(shelf, "Goods sack", Snap(desk, new Vector3(x + w / 2, 0, -1.78f), y + .08f, ground), new Vector3(.16f, .17f, .16f), SurfaceKind.Logs, false, new Color(.58f, .5f, .36f), 1f);
                    Round(sack);
                    CampGoods.Add(sack, trader);
                }
                else
                {
                    w = .1f;
                    var jar = Part(shelf, "Goods jar", Snap(desk, new Vector3(x + w / 2, 0, -1.78f), y + .07f, ground), new Vector3(.08f, .14f, .08f), SurfaceKind.Stone, false, new Color(.4f, .5f, .35f), .9f);
                    Round(jar, true);
                    CampGoods.Add(jar, trader);
                }
                x += w + .03f;
            }
        }

        // Rounded props: flattened sphere (sacks, sandbags) or an upright cylinder-ish sphere for logs/jars.
        private static void Round(GameObject part, bool cylinder = false)
        {
            var filter = part.GetComponent<MeshFilter>();
            if (filter == null) return;
            if (cylinder) { if (CylinderMesh != null) filter.sharedMesh = CylinderMesh; }
            else if (SphereMesh != null) filter.sharedMesh = SphereMesh;
        }

        private static Mesh cylinderMesh;
        private static Mesh CylinderMesh
        {
            get
            {
                if (cylinderMesh != null) return cylinderMesh;
                var probe = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                cylinderMesh = probe.GetComponent<MeshFilter>().sharedMesh;
                UnityEngine.Object.Destroy(probe);
                return cylinderMesh;
            }
        }

        // Carved/painted name on a sign board, using Tarkov's own UI font when loaded.
        private static Font signFont;
        private static void AddText(Transform board, string text, Color colour)
        {
            if (signFont == null)
                signFont = Resources.FindObjectsOfTypeAll<Font>().FirstOrDefault(f => f != null && f.name.IndexOf("Bender", StringComparison.OrdinalIgnoreCase) >= 0 && f.name.IndexOf("Bold", StringComparison.OrdinalIgnoreCase) >= 0)
                    ?? Resources.FindObjectsOfTypeAll<Font>().FirstOrDefault(f => f != null && f.name.IndexOf("Bender", StringComparison.OrdinalIgnoreCase) >= 0);
            if (signFont == null) return;
            var holder = new GameObject("Sign text");
            // Undo the board's non-uniform scale so the letters keep their proportions.
            holder.transform.SetParent(board, false);
            var scale = board.lossyScale;
            holder.transform.localScale = new Vector3(1f / Mathf.Max(scale.x, 1e-3f), 1f / Mathf.Max(scale.y, 1e-3f), 1f / Mathf.Max(scale.z, 1e-3f));
            holder.transform.localPosition = new Vector3(0, 0, .5f + .02f / Mathf.Max(scale.z, 1e-3f));
            holder.transform.localRotation = Quaternion.Euler(0, 180f, 0);
            var mesh = holder.AddComponent<TextMesh>();
            mesh.font = signFont; mesh.text = text; mesh.fontSize = 96;
            // About 7.5 capitals fit the 1.3 m board at full size; longer names (THERAPIST, PEACEKEEPER) shrink to fit.
            mesh.characterSize = .022f * Mathf.Min(1f, 7.5f / Mathf.Max(1, text.Length));
            mesh.anchor = TextAnchor.MiddleCenter; mesh.alignment = TextAlignment.Center; mesh.color = colour;
            var renderer = holder.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = signFont.material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        private static Mesh sphereMesh;
        private static Mesh SphereMesh
        {
            get
            {
                if (sphereMesh != null) return sphereMesh;
                var probe = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                sphereMesh = probe.GetComponent<MeshFilter>().sharedMesh;
                UnityEngine.Object.Destroy(probe);
                return sphereMesh;
            }
        }

        private static readonly Dictionary<Color, Texture2D> solids = new Dictionary<Color, Texture2D>();
        private static Texture2D Solid(Color color)
        {
            if (solids.TryGetValue(color, out var cached) && cached != null) return cached;
            var texture = new Texture2D(16, 16, TextureFormat.RGBA32, true) { name = "Camp colour", wrapMode = TextureWrapMode.Repeat };
            var random = new System.Random(color.GetHashCode());
            var pixels = new Color[256];
            for (int i = 0; i < pixels.Length; i++) { float n = .9f + (float)random.NextDouble() * .12f; pixels[i] = new Color(color.r * n, color.g * n, color.b * n, 1f); }
            texture.SetPixels(pixels); texture.Apply(true, true);
            solids[color] = texture;
            return texture;
        }

        private static void AddLight(Transform parent, Vector3 local, Color color, float range, float intensity)
        {
            var holder = new GameObject("Light");
            holder.transform.SetParent(parent, false);
            holder.transform.localPosition = local;
            var light = holder.AddComponent<Light>();
            light.type = LightType.Point; light.color = color; light.range = range; light.intensity = intensity; light.shadows = LightShadows.None;
            holder.AddComponent<CampLightFlicker>().Base = intensity;
        }
    }

    internal sealed class CampLightFlicker : MonoBehaviour
    {
        internal float Base = 1f;
        private Light lamp;
        private float seed;
        private void Awake() { lamp = GetComponent<Light>(); seed = UnityEngine.Random.value * 100f; }
        private void Update()
        {
            if (lamp == null) return;
            float t = Time.time * 7f + seed;
            lamp.intensity = Base * (.82f + .18f * Mathf.PerlinNoise(t, seed));
        }
    }

    // Simple life for the camp traders: breathing, idle glances around the camp, and turning the head (and a little
    // of the upper body) toward the player when they come close on the visitor side. Applied on top of the native
    // idle in LateUpdate, rotations clamped to natural limits; works with native and custom trader bodies alike
    // (both drive the native skeleton bones).
    internal sealed class TraderIdle : MonoBehaviour
    {
        private Transform head, neck, spine, rUpper, rFore, pelvis;
        private float seed, nextGlance, nextSearch;
        // Greeting (wave + nod) when the player walks up; idle "check the counter" moments; slow weight shift.
        private bool playerNear;
        private float waveStart = -100f, nextIdleAction, idleActionUntil;
        internal static int Greetings;   // QA counter
        // The desk whose trade window is open: that trader faces and follows the player and nods now and then.
        internal static GameObject TradingDesk;
        // QA: per-trader count of each idle action started ("counter", "theme", "horizon", "stretch", "nod").
        internal static readonly Dictionary<string, Dictionary<string, int>> Actions = new Dictionary<string, Dictionary<string, int>>();
        internal static readonly Dictionary<string, float> LookError = new Dictionary<string, float>();
        private string trader = "";
        private string action = "";
        private float nextNod, nodStart = -100f;
        private Transform themeTarget; private bool themeSearched;
        private Vector3 glance;
        private Quaternion look = Quaternion.identity;

        internal static void Attach(Transform stand, int seed) => Attach(stand, seed, "");

        internal static void Attach(Transform stand, int seed, string name)
        {
            if (stand == null || stand.GetComponent<TraderIdle>() != null) return;
            var idle = stand.gameObject.AddComponent<TraderIdle>();
            idle.seed = (seed & 1023) / 37f;
            idle.trader = name ?? "";
        }

        private void Count(string kind)
        {
            action = kind;
            if (!Actions.TryGetValue(trader, out var counts)) Actions[trader] = counts = new Dictionary<string, int>();
            counts[kind] = counts.TryGetValue(kind, out int n) ? n + 1 : 1;
        }

        // The trader's own camp piece to look at now and then (Mechanic's generator, Jaeger's fire, Therapist's medical
        // case, Storyteller's reading table...), found once near the desk.
        private Transform ThemeTarget()
        {
            if (themeSearched) return themeTarget;
            themeSearched = true;
            var desk = transform.parent;
            if (desk == null) return null;
            var top = desk.parent != null ? desk.parent : desk;
            foreach (var child in top.GetComponentsInChildren<Transform>(true))
                if ((child.name == "Campfire" || child.name == "Theme") && Vector3.Distance(child.position, desk.position) < 9f)
                {
                    var renderer = child.GetComponentInChildren<Renderer>();
                    if (renderer == null) continue;
                    themeTarget = renderer.transform;
                    if (child.name == "Campfire") break;   // Jaeger: the fire wins over the firewood stack
                }
            return themeTarget;
        }

        private void LateUpdate()
        {
            if (head == null)
            {
                if (Time.time < nextSearch) return;
                nextSearch = Time.time + 1f;
                foreach (var bone in GetComponentsInChildren<Transform>(true))
                {
                    if (bone.name == "Base HumanHead") head = bone;
                    else if (bone.name == "Base HumanNeck") neck = bone;
                    else if (bone.name == "Base HumanSpine3") spine = bone;
                    else if (bone.name == "Base HumanRUpperarm") rUpper = bone;
                    else if (bone.name == "Base HumanRForearm1") rFore = bone;
                    else if (bone.name == "Base HumanPelvis") pelvis = bone;
                }
                if (head == null) return;
            }
            var desk = transform.parent;
            var forward = Vector3.ProjectOnPlane(desk != null ? desk.forward : transform.forward, Vector3.up).normalized;
            if (forward.sqrMagnitude < .5f) return;
            var frame = Quaternion.LookRotation(forward, Vector3.up);

            Vector3 dir = Vector3.zero; float weight = 0;
            var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            var player = world?.MainPlayer;
            bool trading = TradingDesk != null && desk != null && desk.gameObject == TradingDesk;
            if (player != null && player.HealthController?.IsAlive == true)
            {
                var to = player.Position + Vector3.up * 1.55f - head.position;
                float distance = to.magnitude;
                if (distance > .3f && distance < 9f && (trading || Vector3.Angle(Vector3.ProjectOnPlane(to, Vector3.up), forward) < 105f)) { dir = to / distance; weight = 1f; }
                if (trading && weight > 0)
                {
                    // An acknowledging nod every few seconds while the player is browsing.
                    if (Time.time >= nextNod) { nextNod = Time.time + 5f + Mathf.PerlinNoise(seed, Time.time * .2f) * 5f; nodStart = Time.time; Count("nod"); }
                }
                bool near = distance < 4.5f && weight > 0;
                if (near && !playerNear && Time.time - waveStart > 20f) { waveStart = Time.time; Greetings++; }
                if (distance > 6.5f || weight == 0) playerNear = false; else if (near) playerNear = true;
            }
            float roll = 0;
            if (weight == 0)
            {
                if (Time.time >= nextGlance)
                {
                    nextGlance = Time.time + 2.5f + Mathf.PerlinNoise(seed, Time.time * .1f) * 6f;
                    glance = Quaternion.Euler(UnityEngine.Random.Range(-6f, 12f), UnityEngine.Random.Range(-50f, 50f), 0) * forward;
                }
                dir = glance; weight = .7f;
                // Every 7-17 s one of several idle actions: check the goods on the counter, look over at their own camp
                // piece, slowly scan the horizon, or roll the neck.
                if (Time.time >= nextIdleAction)
                {
                    nextIdleAction = Time.time + 7f + Mathf.PerlinNoise(seed * 3f, Time.time * .05f) * 10f;
                    var options = new List<string> { "counter", "horizon", "stretch" };
                    if (ThemeTarget() != null) { options.Add("theme"); options.Add("theme"); }
                    Count(options[UnityEngine.Random.Range(0, options.Count)]);
                    idleActionUntil = Time.time + (action == "horizon" ? 5.5f : action == "stretch" ? 2.6f : 3.4f);
                }
                if (Time.time < idleActionUntil)
                {
                    float phase = 1f - (idleActionUntil - Time.time) / (action == "horizon" ? 5.5f : action == "stretch" ? 2.6f : 3.4f);
                    switch (action)
                    {
                        case "counter": dir = Quaternion.Euler(38f, Mathf.Sin(seed * 7f) * 25f, 0) * forward; weight = 1f; break;
                        case "theme":
                            var target = ThemeTarget();
                            if (target != null) { var to = target.position + Vector3.up * .2f - head.position; if (to.sqrMagnitude > .01f) { dir = to.normalized; weight = 1f; } }
                            break;
                        case "horizon": dir = Quaternion.Euler(-4f, Mathf.Lerp(-60f, 60f, Mathf.SmoothStep(0, 1, phase)) * (seed % 2 < 1 ? 1 : -1), 0) * forward; weight = 1f; break;
                        case "stretch": dir = Quaternion.Euler(-10f + Mathf.Sin(phase * Mathf.PI) * 14f, 0, 0) * forward; weight = .9f; roll = Mathf.Sin(phase * Mathf.PI * 2f) * 14f; break;
                    }
                }
            }
            float yawLimit = trading ? 85f : 70f;
            float yaw = Mathf.Clamp(Vector3.SignedAngle(forward, Vector3.ProjectOnPlane(dir, Vector3.up), Vector3.up), -yawLimit, yawLimit);
            float pitch = Mathf.Clamp(-Mathf.Asin(Mathf.Clamp(dir.y, -1f, 1f)) * Mathf.Rad2Deg, -25f, 30f);
            var want = Quaternion.Euler(pitch * weight, yaw * weight, roll);
            look = Quaternion.Slerp(look, want, 1f - Mathf.Exp(-Time.deltaTime * 2.6f));
            // QA: how far the turned head (spine .38 + neck .3 + head .5 of the look) is from pointing at the player.
            if (trading && weight > 0 && player != null)
            {
                float wanted = Vector3.SignedAngle(forward, Vector3.ProjectOnPlane(player.Position - head.position, Vector3.up), Vector3.up);
                LookError[trader] = Mathf.Abs(wanted - Mathf.DeltaAngle(0, look.eulerAngles.y) * 1.18f);
            }

            float breath = Mathf.Sin(Time.time * 1.55f + seed) * 1.1f;
            // While trading the upper body turns further toward the player (the trader faces the customer).
            Turn(spine, frame, Quaternion.Slerp(Quaternion.identity, look, trading ? .38f : .2f) * Quaternion.Euler(breath, 0, 0));
            Turn(neck, frame, Quaternion.Slerp(Quaternion.identity, look, .3f));
            Turn(head, frame, Quaternion.Slerp(Quaternion.identity, look, .5f));
            if (pelvis != null) Turn(pelvis, frame, Quaternion.Euler(0, Mathf.Sin(Time.time * .37f + seed) * 2.5f, Mathf.Sin(Time.time * .41f + seed * 2f) * 1.6f));

            // Acknowledging nod (trade): a short dip of the head.
            float nodT = Time.time - nodStart;
            if (nodT >= 0 && nodT < .7f) Turn(head, frame, Quaternion.Euler(Mathf.Sin(nodT / .7f * Mathf.PI) * 11f, 0, 0));
            // Wave: raise the right arm out and up, forearm upright, hand swinging; with a small nod.
            float t = Time.time - waveStart, w = t < 0 || t > 2.4f ? 0f : Mathf.Clamp01(t / .35f) * Mathf.Clamp01((2.4f - t) / .45f);
            if (w > 0f && rUpper != null && rFore != null)
            {
                var upperDir = (rFore.position - rUpper.position).normalized;
                var wantUpper = (frame * new Vector3(.55f, .55f, .35f)).normalized;
                rUpper.rotation = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(upperDir, wantUpper), w) * rUpper.rotation;
                var hand = rFore.childCount > 0 ? rFore.GetChild(0) : null;
                var tip = hand != null ? hand.position : rFore.position + (rFore.position - rUpper.position);
                var foreDir = (tip - rFore.position).normalized;
                float swing = Mathf.Sin(t * 9f) * 22f;
                var wantFore = (frame * (Quaternion.Euler(0, 0, -swing) * new Vector3(.05f, 1f, .15f))).normalized;
                rFore.rotation = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(foreDir, wantFore), w) * rFore.rotation;
                Turn(head, frame, Quaternion.Euler(Mathf.Sin(Mathf.Clamp01(t / .8f) * Mathf.PI) * 9f * w, 0, 0));
            }
        }

        // Applies a rotation expressed in the trader's facing frame as a world-space delta on the bone.
        private static void Turn(Transform bone, Quaternion frame, Quaternion local)
        {
            if (bone == null) return;
            bone.rotation = frame * local * Quaternion.Inverse(frame) * bone.rotation;
        }
    }
}
