using System;
using System.Collections.Generic;
using System.Linq;

namespace TarkovSurvival
{
    // Wooden base deployables (Claude, Nov 24): furniture, lights, signs and barricades placed on the ground, a
    // foundation, floor or roof. Each is a Building (Kind = deployable kind, Position with a quarter-turn Yaw, Name for
    // signs) built from axis-aligned parts so a quarter turn keeps every part a box.
    public static class Deployable
    {
        public static readonly string[] Kinds = { "table", "chair", "shelf", "lantern", "campfire", "rug", "sign", "barricade", "pillar", "wall-lantern", "palisade", "palisade-gate" };
        // High walls and gates line up with each other.
        public static bool HighWall(string kind) => kind == "palisade" || kind == "palisade-gate";
        // Pieces mounted on a wall: their position is the point on the wall face, their yaw faces out of the wall.
        public static bool WallMounted(string kind) => kind == "wall-lantern";

        public static readonly IReadOnlyDictionary<string, int> DefaultCosts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["table"] = 6, ["chair"] = 3, ["shelf"] = 5, ["lantern"] = 3, ["campfire"] = 4, ["rug"] = 2, ["sign"] = 3,
            ["barricade"] = 6, ["pillar"] = 3, ["halfwall"] = 4, ["pitched-roof"] = 10, ["wall-lantern"] = 2, ["hatch"] = 8, ["triangle-roof"] = 4, ["window-bars"] = 3, ["steps"] = 4, ["palisade"] = 20, ["palisade-gate"] = 30
        };

        public static string Title(string kind)
        {
            switch (kind)
            {
                case "table": return "Wooden table";
                case "chair": return "Wooden chair";
                case "shelf": return "Wooden shelves";
                case "lantern": return "Standing lantern";
                case "campfire": return "Campfire";
                case "rug": return "Rug";
                case "sign": return "Hanging sign";
                case "barricade": return "Wooden barricade";
                case "pillar": return "Log pillar";
                case "wall-lantern": return "Wall lantern";
                case "palisade": return "High wooden wall";
                case "palisade-gate": return "High wooden gate";
                default: return kind;
            }
        }

        public const int MaximumSignLength = 24;
        public static bool ValidSignText(string text) => !string.IsNullOrWhiteSpace(text) && text.Length <= MaximumSignLength && text.All(c => !char.IsControl(c));

        public struct Part
        {
            public EdgePiecePart Box;
            public string Material;   // planks | logs | canvas | stone | crate | glass | ember
            public bool Solid;
            public string Name;
        }

        // Footprint (width along local X, depth along local Z) used for overlap checks and previews.
        public static (float Width, float Height, float Depth) Footprint(string kind)
        {
            switch (kind)
            {
                case "table": return (1.2f, .78f, .7f);
                case "chair": return (.46f, .95f, .46f);
                case "shelf": return (1.0f, 1.6f, .36f);
                case "lantern": return (.3f, 1.62f, .3f);
                case "campfire": return (1.1f, .45f, 1.1f);
                case "rug": return (1.6f, .02f, 1.0f);
                case "sign": return (1.1f, 1.9f, .12f);
                case "barricade": return (1.8f, 1.1f, .3f);
                case "pillar": return (.2f, 2.25f, .2f);
                case "wall-lantern": return (.18f, .35f, .22f);
                case "palisade": case "palisade-gate": return (3.0f, 3.2f, .5f);
                default: throw new ArgumentException("Unknown deployable.", nameof(kind));
            }
        }

        public static IEnumerable<Part> Parts(string kind, WorldPosition at) => Parts(kind, at, false);

        // open: a gate's two leaves stand turned 90 degrees outward (Name "open" on the saved gate).
        public static IEnumerable<Part> Parts(string kind, WorldPosition at, bool open)
        {
            var parts = new List<Part>();
            void Add(string name, float x, float bottom, float z, float w, float h, float d, string material, bool solid)
            {
                int quarter = Quarter(at.Yaw);
                float wx = x, wz = z, ww = w, wd = d;
                for (int turn = 0; turn < quarter; turn++) { float t = wx; wx = wz; wz = -t; float s = ww; ww = wd; wd = s; }
                parts.Add(new Part { Name = name, Material = material, Solid = solid,
                    Box = new EdgePiecePart { X = at.X + wx, Y = at.Y + bottom + h * .5f, Z = at.Z + wz, Width = ww, Height = h, Depth = wd } });
            }
            switch (kind)
            {
                case "table":
                    Add("Table top", 0, .72f, 0, 1.2f, .06f, .7f, "planks", true);
                    foreach (float x in new[] { -.53f, .53f }) foreach (float z in new[] { -.28f, .28f }) Add("Table leg", x, 0, z, .07f, .72f, .07f, "logs", true);
                    Add("Table rail", 0, .58f, 0, 1.0f, .06f, .04f, "logs", false);
                    break;
                case "chair":
                    Add("Chair seat", 0, .43f, 0, .46f, .05f, .46f, "planks", true);
                    foreach (float x in new[] { -.19f, .19f }) foreach (float z in new[] { -.19f, .19f }) Add("Chair leg", x, 0, z, .05f, .43f, .05f, "logs", true);
                    Add("Chair back", 0, .48f, -.21f, .46f, .47f, .04f, "planks", true);
                    break;
                case "shelf":
                    foreach (float x in new[] { -.48f, .48f }) Add("Shelf side", x, 0, 0, .04f, 1.6f, .36f, "planks", true);
                    for (int level = 0; level < 4; level++) Add("Shelf board", 0, .08f + level * .48f, 0, .92f, .03f, .34f, "planks", true);
                    Add("Shelf back", 0, .05f, -.16f, .92f, 1.5f, .02f, "planks", false);
                    break;
                case "lantern":
                    Add("Lantern post", 0, 0, 0, .07f, 1.42f, .07f, "logs", true);
                    Add("Lantern foot", 0, 0, 0, .3f, .05f, .3f, "logs", true);
                    Add("Lantern glass", 0, 1.42f, 0, .13f, .17f, .13f, "glass", false);
                    Add("Lantern cap", 0, 1.59f, 0, .17f, .03f, .17f, "logs", false);
                    break;
                case "campfire":
                    for (int i = 0; i < 8; i++)
                    {
                        double a = i * Math.PI / 4;
                        Add("Stone", (float)Math.Sin(a) * .45f, 0, (float)Math.Cos(a) * .45f, .2f, .16f, .2f, "stone", false);
                    }
                    Add("Fire log", 0, .04f, 0, .7f, .1f, .1f, "logs", false);
                    Add("Fire log", 0, .1f, 0, .1f, .1f, .7f, "logs", false);
                    Add("Embers", 0, 0, 0, .45f, .04f, .45f, "ember", false);
                    Add("Fire ring", 0, 0, 0, 1.1f, .35f, 1.1f, "none", true);   // invisible blocker so nobody walks into the fire
                    break;
                case "rug":
                    Add("Rug", 0, 0, 0, 1.6f, .015f, 1.0f, "canvas", false);
                    break;
                case "sign":
                    foreach (float x in new[] { -.5f, .5f }) Add("Sign post", x, 0, 0, .08f, 1.9f, .08f, "logs", true);
                    Add("Sign beam", 0, 1.82f, 0, 1.1f, .08f, .08f, "logs", false);
                    Add("Sign board", 0, 1.3f, 0, .9f, .34f, .04f, "planks", false);
                    break;
                case "palisade-gate":
                    // Two log posts, a top beam and two plank leaves (1.35 m each) that swing outward on the posts.
                    foreach (float x in new[] { -1.42f, 1.42f }) Add("Gate post", x, 0, .04f, .16f, 3.3f, .3f, "logs", true);
                    Add("Gate beam", 0, 2.72f, .04f, 3.0f, .18f, .26f, "logs", true);
                    foreach (float side in new[] { -1f, 1f })
                    {
                        string leaf = side < 0 ? "Gate leaf L" : "Gate leaf R";
                        if (!open) Add(leaf, side * .69f, .05f, .04f, 1.36f, 2.6f, .12f, "logs", true);
                        else Add(leaf, side * 1.28f, .05f, .04f + .74f, .12f, 2.6f, 1.36f, "logs", true);
                    }
                    break;
                case "palisade":
                    // Rust's high external wooden wall: ten sharpened-looking upright logs (uneven tops) braced at the back.
                    for (int log = 0; log < 10; log++)
                        Add("Palisade log", -1.35f + log * .3f, 0, .04f, .29f, 3.2f + (log % 3 == 1 ? .12f : log % 3 == 2 ? -.08f : 0f), .3f, "logs", true);
                    foreach (float y in new[] { .9f, 2.2f }) Add("Palisade brace", 0, y, -.18f, 2.9f, .14f, .1f, "logs", false);
                    break;
                case "barricade":
                    foreach (float x in new[] { -.75f, .75f }) Add("Barricade post", x, 0, 0, .14f, 1.1f, .14f, "logs", true);
                    for (int row = 0; row < 3; row++) Add("Barricade log", 0, .18f + row * .32f, .08f, 1.8f, .16f, .14f, "logs", true);
                    break;
                case "pillar":
                    Add("Log pillar", 0, 0, 0, .2f, 2.25f, .2f, "logs", true);
                    break;
                case "wall-lantern":
                    // Hangs from a bracket on the wall: Position is the mounting point on the wall face, +Z points out.
                    Add("Lantern plate", 0, -.12f, .01f, .12f, .2f, .02f, "logs", false);
                    Add("Lantern bracket", 0, .02f, .1f, .03f, .03f, .18f, "logs", false);
                    Add("Lantern glass", 0, -.2f, .18f, .12f, .16f, .12f, "glass", false);
                    Add("Lantern cap", 0, -.04f, .18f, .15f, .03f, .15f, "logs", false);
                    break;
                default: throw new ArgumentException("Unknown deployable.", nameof(kind));
            }
            return parts;
        }

        // Point light of a lantern or campfire (world position, range, intensity, warm colour is the client's choice).
        public static bool Light(string kind, WorldPosition at, out float x, out float y, out float z, out float range, out float intensity)
        {
            x = at.X; z = at.Z;
            if (kind == "lantern") { y = at.Y + 1.5f; range = 6f; intensity = 1.2f; return true; }
            if (kind == "campfire") { y = at.Y + .5f; range = 8f; intensity = 1.8f; return true; }
            if (kind == "wall-lantern")
            {
                int quarter = Quarter(at.Yaw); float ox = 0, oz = .3f;
                for (int turn = 0; turn < quarter; turn++) { float t = ox; ox = oz; oz = -t; }
                x = at.X + ox; z = at.Z + oz; y = at.Y - .12f; range = 5f; intensity = 1.1f; return true;
            }
            y = at.Y; range = 0; intensity = 0; return false;
        }

        public static int Quarter(float yaw) => ((int)Math.Round(yaw / 90f) % 4 + 4) % 4;

        // Overlap of two deployables' footprints (axis-aligned after quarter turns), with a little tolerance.
        public static bool Overlaps(Building first, Building second)
        {
            if (first.Position.Map != second.Position.Map || Math.Abs(first.Position.Y - second.Position.Y) > 1.5f) return false;
            (float w, float d) Size(Building b) { var f = Footprint(b.Kind); return Quarter(b.Position.Yaw) % 2 == 0 ? (f.Width, f.Depth) : (f.Depth, f.Width); }
            var a = Size(first); var c = Size(second);
            return Math.Abs(first.Position.X - second.Position.X) < (a.w + c.w) * .5f - .03f &&
                   Math.Abs(first.Position.Z - second.Position.Z) < (a.d + c.d) * .5f - .03f;
        }
    }
}
