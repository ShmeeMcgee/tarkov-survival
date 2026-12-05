using System;
using System.Collections.Generic;
using System.Linq;

namespace TarkovSurvival
{
    // Wooden base deployables (Nov 24): furniture, lights, signs and barricades placed on the ground, a
    // foundation, floor or roof. Each is a Building (Kind = deployable kind, Position with a quarter-turn Yaw, Name for
    // signs) built from axis-aligned parts so a quarter turn keeps every part a box.
    public static class Deployable
    {
        public static readonly string[] Kinds = { "table", "chair", "shelf", "lantern", "campfire", "rug", "sign", "barricade", "pillar", "wall-lantern", "palisade", "palisade-gate",
            "bench", "crate", "fence", "torch", "canopy", "target", "stool", "rack", "woodpile", "banner", "spikes", "barrel", "chopblock", "generator", "lamp" };
        // High walls and gates line up with each other.
        public static bool HighWall(string kind) => kind == "palisade" || kind == "palisade-gate";
        // Pieces mounted on a wall: their position is the point on the wall face, their yaw faces out of the wall.
        public static bool WallMounted(string kind) => kind == "wall-lantern";

        public static readonly IReadOnlyDictionary<string, int> DefaultCosts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["table"] = 6, ["chair"] = 3, ["shelf"] = 5, ["lantern"] = 3, ["campfire"] = 4, ["rug"] = 2, ["sign"] = 3,
            ["barricade"] = 6, ["pillar"] = 3, ["halfwall"] = 4, ["pitched-roof"] = 10, ["wall-lantern"] = 2, ["hatch"] = 8, ["triangle-roof"] = 4, ["window-bars"] = 3, ["steps"] = 4, ["palisade"] = 20, ["palisade-gate"] = 30,
            ["bench"] = 4, ["crate"] = 4, ["fence"] = 4, ["torch"] = 2, ["canopy"] = 8, ["target"] = 3, ["reinforce"] = 6,
            ["stool"] = 2, ["rack"] = 4, ["woodpile"] = 6, ["banner"] = 4, ["spikes"] = 8, ["barrel"] = 5, ["chopblock"] = 3, ["generator"] = 12, ["lamp"] = 3
        };

        // Placement previews only (never saved as deployables): the storage box and the weapon workbench are built by the
        // world plugin; in build mode they borrow the furniture ghost so they can be aimed like everything else.
        public const string GhostStorage = "ghost-storage", GhostWorkbench = "ghost-workbench";
        public static bool IsGhost(string kind) => kind == GhostStorage || kind == GhostWorkbench;
        public static string GhostRecipe(string kind) => kind == GhostStorage ? "storage" : kind == GhostWorkbench ? "workbench" : kind;

        public static string Title(string kind)
        {
            switch (kind)
            {
                case GhostStorage: return "Storage box";
                case GhostWorkbench: return "Workbench";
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
                case "bench": return "Wooden bench";
                case "crate": return "Supply crate";
                case "fence": return "Picket fence";
                case "torch": return "Standing torch";
                case "canopy": return "Canvas canopy";
                case "target": return "Practice target";
                case "stool": return "Wooden stool";
                case "rack": return "Weapon rack";
                case "woodpile": return "Firewood pile";
                case "banner": return "Camp banner";
                case "spikes": return "Wooden spikes";
                case "barrel": return "Water barrel";
                case "chopblock": return "Chopping block";
                case "generator": return "Generator";
                case "lamp": return "Electric lamp";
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
                case GhostStorage: return (BaseMarkerStore.StorageWidth, BaseMarkerStore.StorageHeight, BaseMarkerStore.StorageDepth);
                case GhostWorkbench: return (BaseMarkerStore.WorkbenchWidth, BaseMarkerStore.WorkbenchHeight, BaseMarkerStore.WorkbenchDepth);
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
                case "bench": return (1.4f, .46f, .4f);
                case "crate": return (.8f, .62f, .6f);
                case "fence": return (2.0f, 1.0f, .12f);
                case "torch": return (.3f, 1.7f, .3f);
                case "canopy": return (2.2f, 2.3f, 1.8f);
                case "target": return (.8f, 1.7f, .3f);
                case "stool": return (.36f, .45f, .36f);
                case "rack": return (1.2f, 1.55f, .3f);
                case "woodpile": return (1.5f, .9f, .5f);
                case "banner": return (.95f, 2.85f, .3f);
                case "spikes": return (1.6f, .75f, 1.6f);
                case "barrel": return (.7f, .95f, .7f);
                case "chopblock": return (1.1f, .5f, .8f);
                case "generator": return (1.1f, .9f, .7f);
                case "lamp": return (.35f, 2.1f, .45f);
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
                case GhostStorage:
                    Add("Storage box", 0, .02f, 0, BaseMarkerStore.StorageWidth, BaseMarkerStore.StorageHeight, BaseMarkerStore.StorageDepth, "crate", true);
                    break;
                case GhostWorkbench:
                    Add("Workbench body", 0, .02f, 0, BaseMarkerStore.WorkbenchWidth, BaseMarkerStore.WorkbenchHeight, BaseMarkerStore.WorkbenchDepth, "planks", true);
                    Add("Tool board", 0, .97f, -.3f, 1.06f, .62f, .03f, "planks", false);
                    Add("Top shelf", 0, 1.64f, -.22f, 1.2f, .04f, .24f, "planks", false);
                    break;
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
                        // Ledger rails across the outside of each leaf (dressing only: they do not block or carve).
                        foreach (float y in new[] { .45f, 1.3f, 2.15f })
                        {
                            if (!open) Add(leaf + " rail", side * .69f, y, .04f + .08f, 1.3f, .13f, .05f, "planks", false);
                            else Add(leaf + " rail", side * (1.28f + .08f), y, .04f + .74f, .05f, .13f, 1.3f, "planks", false);
                        }
                    }
                    // A cover batten on the right leaf's free edge closes the slit of daylight between the two leaves.
                    if (!open) Add("Gate leaf R rail", -.02f, .05f, .04f + .08f, .16f, 2.55f, .04f, "planks", false);
                    else Add("Gate leaf R rail", 1.28f + .08f, .05f, .04f + .74f + .65f, .04f, 2.55f, .1f, "planks", false);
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
                    // A footing and a cap so it reads as a timber post, not a bare stick (no collision: walls still fit beside it).
                    Add("Pillar foot", 0, 0, 0, .28f, .1f, .28f, "logs", false);
                    Add("Pillar cap", 0, 2.17f, 0, .28f, .08f, .28f, "logs", false);
                    break;
                case "bench":
                    Add("Bench seat", 0, .4f, 0, 1.4f, .06f, .4f, "planks", true);
                    foreach (float x in new[] { -.6f, .6f }) Add("Bench leg", x, 0, 0, .08f, .4f, .28f, "logs", true);
                    Add("Bench rail", 0, .18f, 0, 1.12f, .06f, .05f, "logs", false);
                    break;
                case "crate":
                    Add("Crate", 0, 0, 0, .8f, .56f, .6f, "crate", true);
                    foreach (float x in new[] { -.26f, 0f, .26f }) Add("Crate slat", x, .56f, 0, .2f, .03f, .6f, "planks", false);
                    foreach (float z in new[] { -.31f, .31f }) Add("Crate brace", 0, .22f, z, .8f, .1f, .03f, "planks", false);
                    break;
                case "fence":
                    // A two-metre run of pickets: two posts, two rails, seven uneven pickets.
                    foreach (float x in new[] { -.94f, .94f }) Add("Fence post", x, 0, 0, .1f, 1.0f, .1f, "logs", true);
                    foreach (float y in new[] { .28f, .7f }) Add("Fence rail", 0, y, 0, 1.9f, .07f, .05f, "logs", true);
                    for (int picket = 0; picket < 7; picket++)
                        Add("Fence picket", -.72f + picket * .24f, .04f, .04f, .13f, .86f + (picket % 2 == 0 ? .06f : 0f), .03f, "planks", false);
                    break;
                case "torch":
                    Add("Torch post", 0, 0, 0, .07f, 1.5f, .07f, "logs", true);
                    Add("Torch foot", 0, 0, 0, .3f, .05f, .3f, "logs", true);
                    Add("Torch basket", 0, 1.5f, 0, .16f, .1f, .16f, "logs", false);
                    Add("Embers", 0, 1.6f, 0, .12f, .08f, .12f, "ember", false);
                    break;
                case "canopy":
                    // Four log posts and a canvas sheet, higher at the front: shade for a stall, a workbench or a campfire seat.
                    foreach (float x in new[] { -1.02f, 1.02f }) { Add("Canopy post", x, 0, .8f, .1f, 2.3f, .1f, "logs", true); Add("Canopy post", x, 0, -.8f, .1f, 2.0f, .1f, "logs", true); }
                    Add("Canopy beam", 0, 2.24f, .8f, 2.2f, .08f, .08f, "logs", false);
                    Add("Canopy beam", 0, 1.94f, -.8f, 2.2f, .08f, .08f, "logs", false);
                    Add("Canopy sheet", 0, 2.28f, .45f, 2.3f, .03f, .95f, "canvas", false);
                    Add("Canopy sheet", 0, 2.08f, -.45f, 2.3f, .03f, .95f, "canvas", false);
                    break;
                case "target":
                    foreach (float x in new[] { -.3f, .3f }) Add("Target post", x, 0, 0, .07f, 1.7f, .07f, "logs", true);
                    Add("Target board", 0, .9f, .04f, .76f, .76f, .04f, "planks", true);
                    // Painted face: a pale square, a dark ring, a pale inner square and the red centre (all centred 1.28 m up).
                    Add("Target face", 0, .98f, .062f, .6f, .6f, .008f, "chalk", false);
                    Add("Target ring", 0, 1.08f, .067f, .4f, .4f, .008f, "soot", false);
                    Add("Target inner", 0, 1.17f, .072f, .22f, .22f, .008f, "chalk", false);
                    Add("Target centre", 0, 1.22f, .077f, .12f, .12f, .008f, "ember", false);
                    Add("Target foot", 0, 0, 0, .8f, .06f, .3f, "logs", false);
                    break;
                case "stool":
                    Add("Stool seat", 0, .4f, 0, .36f, .05f, .36f, "planks", true);
                    foreach (float x in new[] { -.13f, .13f }) foreach (float z in new[] { -.13f, .13f }) Add("Stool leg", x, 0, z, .05f, .4f, .05f, "logs", true);
                    Add("Stool rung", 0, .16f, 0, .26f, .04f, .04f, "logs", false);
                    break;
                case "rack":
                    // A rifle rack to stand against a wall: two uprights on feet, a butt shelf with a lip, a notched top rail.
                    foreach (float x in new[] { -.56f, .56f }) { Add("Rack upright", x, 0, -.08f, .07f, 1.5f, .07f, "logs", true); Add("Rack foot", x, 0, 0, .07f, .06f, .3f, "logs", false); }
                    Add("Rack back", 0, .2f, -.12f, 1.12f, 1.25f, .02f, "planks", true);
                    Add("Rack shelf", 0, .22f, .02f, 1.12f, .04f, .22f, "planks", true);
                    Add("Rack lip", 0, .26f, .12f, 1.12f, .06f, .03f, "logs", false);
                    Add("Rack rail", 0, 1.2f, -.02f, 1.12f, .06f, .12f, "logs", false);
                    for (int notch = 0; notch < 5; notch++) Add("Rack peg", -.44f + notch * .22f, 1.2f, .07f, .04f, .06f, .08f, "logs", false);
                    break;
                case "woodpile":
                    // Split firewood stacked between four stakes: four rows of three, each row set a little differently.
                    foreach (float x in new[] { -.7f, .7f }) foreach (float z in new[] { -.2f, .2f }) Add("Pile stake", x, 0, z, .06f, .9f, .06f, "logs", false);
                    Add("Pile body", 0, 0, 0, 1.34f, .66f, .5f, "none", true);
                    for (int row = 0; row < 4; row++)
                        for (int log = 0; log < 3; log++)
                            Add("Firewood", ((row * 3 + log) % 4 - 1.5f) * .025f, .01f + row * .165f, -.16f + log * .16f + (row % 2 == 0 ? 0f : .012f),
                                1.2f + ((row + log) % 3) * .06f, .15f, .145f, "logs", false);
                    Add("Firewood", .1f, .67f, -.06f, .9f, .13f, .13f, "logs", false);
                    break;
                case "chopblock":
                    // A stump to split firewood on (pale cut top), two split lengths lying beside it, and a spot on top
                    // where the client lays a camp axe (the game's own model).
                    Add("Block stump", -.2f, 0, 0, .5f, .42f, .5f, "logs", true);
                    Add("Block top", -.2f, .42f, 0, .47f, .012f, .47f, "chalk", false);
                    Add("Block axe", -.2f, .432f, 0, .34f, .008f, .1f, "planks", false);
                    Add("Split log", .32f, 0, .12f, .11f, .11f, .46f, "logs", false);
                    Add("Split log", .44f, 0, -.1f, .42f, .1f, .1f, "logs", false);
                    break;
                case "barrel":
                    // A coopered rain barrel: staved body, three iron hoops, dark water just below the rim (drawn round).
                    Add("Barrel body", 0, 0, 0, .62f, .9f, .62f, "planks", true);
                    foreach (float y in new[] { .08f, .42f, .76f }) Add("Barrel hoop", 0, y, 0, .655f, .05f, .655f, "soot", false);
                    Add("Barrel water", 0, .895f, 0, .54f, .012f, .54f, "soot", false);
                    break;
                case "generator":
                    // Generator (Dec 3): a steel skid with an engine block, the game's own electric motor (alternator),
                    // metal fuel tank and car battery laid on it by the client (the "Generator ..." placeholders), and an
                    // exhaust stack. Only the skid and block are solid - that is what you aim at to refuel or switch it.
                    Add("Generator skid", 0, 0, 0, 1.1f, .08f, .7f, "soot", true);
                    Add("Generator block", -.2f, .08f, 0, .5f, .4f, .5f, "steel", true);
                    Add("Generator head", -.2f, .48f, 0, .36f, .1f, .3f, "soot", false);
                    Add("Generator motor", .3f, .08f, 0, .4f, .3f, .3f, "steel", false);
                    Add("Generator tank", -.2f, .58f, 0, .44f, .3f, .2f, "steel", false);
                    Add("Generator battery", .32f, .38f, .05f, .26f, .2f, .18f, "steel", false);
                    Add("Generator exhaust", -.48f, .08f, -.27f, .06f, .82f, .06f, "soot", false);
                    Add("Generator light", .08f, .3f, .26f, .06f, .06f, .02f, "glass", false);
                    break;
                case "lamp":
                    // Electric lamp (Dec 3): a pole with an arm, a steel shade and the game's own light bulb under it.
                    // Lit only while a running generator is in reach.
                    Add("Lamp post", 0, 0, 0, .08f, 2.0f, .08f, "logs", true);
                    Add("Lamp foot", 0, 0, 0, .32f, .05f, .32f, "logs", false);
                    Add("Lamp arm", 0, 1.94f, .12f, .04f, .04f, .3f, "soot", false);
                    Add("Lamp shade", 0, 1.86f, .3f, .22f, .08f, .22f, "soot", false);
                    Add("Lamp bulb", 0, 1.74f, .3f, .08f, .12f, .08f, "glass", false);
                    break;
                case "spikes":
                    // A square frame of four logs on the ground and nine sharpened stakes standing in it (uneven heights).
                    // Only the frame is solid (ankle high: you step over it, and it is what you aim at to take it down).
                    foreach (float z in new[] { -.7f, .7f }) Add("Spike rail", 0, 0, z, 1.6f, .1f, .1f, "logs", true);
                    foreach (float x in new[] { -.7f, .7f }) Add("Spike rail", x, 0, 0, .1f, .1f, 1.3f, "logs", true);
                    for (int row = 0; row < 3; row++) for (int column = 0; column < 3; column++)
                        Add("Spike", -.45f + column * .45f + (row == 1 ? .08f : 0f), 0, -.45f + row * .45f, .09f, .58f + ((row * 3 + column) % 3) * .08f, .09f, "logs", false);
                    break;
                case "banner":
                    // A tall pole with a cross arm and a canvas banner hanging from it.
                    Add("Banner pole", -.38f, 0, 0, .08f, 2.8f, .08f, "logs", true);
                    Add("Banner foot", -.38f, 0, 0, .3f, .06f, .3f, "logs", false);
                    Add("Banner arm", .04f, 2.62f, 0, .92f, .05f, .05f, "logs", false);
                    Add("Banner cloth", .1f, 1.42f, 0, .7f, 1.2f, .02f, "canvas", false);
                    Add("Banner hem", .1f, 1.38f, 0, .74f, .05f, .03f, "logs", false);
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
            if (kind == "torch") { y = at.Y + 1.72f; range = 7f; intensity = 1.5f; return true; }
            if (kind == "lamp")
            {
                int quarter = Quarter(at.Yaw); float ox = 0, oz = .3f;
                for (int turn = 0; turn < quarter; turn++) { float t = ox; ox = oz; oz = -t; }
                x = at.X + ox; z = at.Z + oz; y = at.Y + 1.68f; range = 14f; intensity = 2.2f; return true;
            }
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
