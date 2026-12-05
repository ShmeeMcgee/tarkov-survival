using System;
using System.Collections.Generic;
using System.Linq;
using EFT;
using UnityEngine;

namespace TarkovSurvival.Client
{
    internal sealed class EdgeConstruction
    {
        private readonly Dictionary<GameObject, PlacedDoorway> frames = new Dictionary<GameObject, PlacedDoorway>();
        private readonly Dictionary<string, GameObject> roofs = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private readonly Dictionary<string, GameObject> upperRoofs = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private readonly Dictionary<string, GameObject> ramps = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private readonly Dictionary<string, GameObject> floors = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        // Timber corner posts where walls/doorways/windows meet a foundation corner (each wall stops short of the corner).
        private readonly Dictionary<string, GameObject> cornerPosts = new Dictionary<string, GameObject>(StringComparer.Ordinal);

        private void RebuildCornerPosts()
        {
            var wanted = new Dictionary<string, Vector3>(StringComparer.Ordinal);
            foreach (var frame in frames.Values)
            {
                var state = frame.State;
                if (state.IsHalf) continue;   // half walls end on their own boards; no full-height post for them alone
                bool alongX = state.Edge == FoundationEdge.North || state.Edge == FoundationEdge.South;
                foreach (float side in new[] { -1f, 1f })
                {
                    float x = state.Position.X + (alongX ? side * BaseMarkerStore.FoundationWidth * .5f : 0f);
                    float z = state.Position.Z + (alongX ? 0f : side * BaseMarkerStore.FoundationWidth * .5f);
                    string key = Mathf.Round(x * 100f) + "|" + Mathf.Round(state.Position.Y * 100f) + "|" + Mathf.Round(z * 100f);
                    wanted[key] = new Vector3(x, state.Position.Y, z);
                }
            }
            foreach (var stale in cornerPosts.Keys.Where(key => !wanted.ContainsKey(key)).ToList())
            { if (cornerPosts[stale] != null) UnityEngine.Object.Destroy(cornerPosts[stale]); cornerPosts.Remove(stale); }
            foreach (var corner in wanted)
            {
                if (cornerPosts.TryGetValue(corner.Key, out var existing) && existing != null) continue;
                float height = FoundationEdgePiece.StoreyHeight - FoundationEdgePiece.RoofThickness;
                var post = CreatePart("Corner post", new EdgePiecePart { X = corner.Value.x, Y = corner.Value.y + height * .5f, Z = corner.Value.z,
                    Width = .15f, Height = height, Depth = .15f }, null, collision: false);
                SurvivalMaterials.Apply(post.GetComponent<Renderer>(), SurfaceKind.Logs);
                cornerPosts[corner.Key] = post;
            }
        }
        // Stairs (stairs id -> root of step blocks and treads) and triangle foundations (id -> deck).
        private readonly Dictionary<string, GameObject> stairsPieces = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private readonly Dictionary<string, FoundationStairs> stairsState = new Dictionary<string, FoundationStairs>(StringComparer.Ordinal);
        private readonly Dictionary<string, GameObject> triangles = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private readonly Dictionary<string, Building> triangleState = new Dictionary<string, Building>(StringComparer.Ordinal);
        private GameObject trianglePreview;
        // Walls on triangle edges (id -> root rotated onto the edge) and their ghost.
        private readonly Dictionary<string, GameObject> triangleWalls = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private GameObject triangleWallPreview; private bool triangleWallPreviewHalf;
        // Flat roofs on triangles (triangle id -> roof) and their ghost.
        private readonly Dictionary<string, GameObject> triangleRoofs = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private GameObject triangleRoofPreview;
        // Foundation steps (id -> root of treads).
        private readonly Dictionary<string, GameObject> stepPieces = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private readonly Dictionary<string, GameObject> deployables = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private readonly Dictionary<string, GameObject> pitchedRoofs = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        // Selected deployable kind (Deploy preview) and the text for the next hanging sign.
        internal static string DeployKind = "table";
        internal static string SignText = "Home";
        // Quarter turns applied to the stairs direction before placing (the Rotate key).
        internal static int Rotation;
        internal static string RotateKeyName = "Rotate";
        internal static string DoorKeyName = "the door key";
        public void Rotate() { Rotation = (Rotation + 1) % 4; nextPreview = 0; }
        private readonly GameObject[] preview = new GameObject[12];
        private float nextPreview;
        private PreviewPiece previewPiece;
        public bool PreviewEnabled => previewPiece != PreviewPiece.None;
        public bool Demolishing => previewPiece == PreviewPiece.Demolish;
        // Live placement hint shown under the crosshair while a preview is active (why it is red, or ready to build).
        internal string Hint { get; private set; }

        // The wood recipe of the selected piece (for the cost shown in the placement hint); null when it has none.
        private string fittingRecipe;   // a door or shutter being fitted into an empty frame this frame
        internal string CurrentRecipe => fittingRecipe ?? previewPiece switch
        {
            PreviewPiece.Wall => "wall", PreviewPiece.HalfWall => "halfwall", PreviewPiece.Doorway => "doorway", PreviewPiece.Window => "window",
            PreviewPiece.Hatch => "hatch", PreviewPiece.Roof => "roof", PreviewPiece.Ramp => "ramp", PreviewPiece.Floor => "floor",
            PreviewPiece.Stairs => "stairs", PreviewPiece.Triangle => "triangle", PreviewPiece.PitchedRoof => "pitched-roof",
            PreviewPiece.Bars => "window-bars", PreviewPiece.Steps => "steps", PreviewPiece.Deploy => Deployable.GhostRecipe(DeployKind), PreviewPiece.Reinforce => "reinforce",
            _ => null
        };
        internal bool HintValid { get; private set; }
        // Rust-style grace period: a piece demolished within this many seconds of being placed refunds all its wood.
        internal const float GraceSeconds = 60f;
        internal const float LateRefund = .5f;
        private static readonly Dictionary<string, float> placedAt = new Dictionary<string, float>(StringComparer.Ordinal);
        internal static void RecordPlaced(string id) { if (!string.IsNullOrEmpty(id)) placedAt[id] = Time.realtimeSinceStartup; }
        private static float RefundFor(string id) => id != null && placedAt.TryGetValue(id, out float at) && Time.realtimeSinceStartup - at <= GraceSeconds ? 1f : LateRefund;

        public void SelectPreview(string piece)
        {
            if (!Enum.TryParse(piece, out PreviewPiece selected) || selected == PreviewPiece.None ||
                !Enum.IsDefined(typeof(PreviewPiece), selected))
                throw new ArgumentException("Unknown construction piece.", nameof(piece));
            previewPiece = selected;
            HidePreview();
        }

        public string CyclePreview()
        {
            if (previewPiece == PreviewPiece.Floor || previewPiece == PreviewPiece.Window || previewPiece >= PreviewPiece.Demolish)
            {
                ClearPreview();
                return null;
            }
            previewPiece++;
            nextPreview = 0;
            return previewPiece.ToString();
        }

        public void ClearPreview()
        {
            previewPiece = PreviewPiece.None;
            HidePreview();
        }

        public void HidePreview()
        {
            Hint = null;
            if (pitchedPreview != null) { UnityEngine.Object.Destroy(pitchedPreview); pitchedPreview = null; }
            if (trianglePreview != null) trianglePreview.SetActive(false);
            if (triangleWallPreview != null) triangleWallPreview.SetActive(false);
            if (triangleRoofPreview != null) triangleRoofPreview.SetActive(false);
            if (stepsPreview != null) { UnityEngine.Object.Destroy(stepsPreview); stepsPreview = null; }
            foreach (var part in preview)
                if (part != null)
                    part.SetActive(false);
            nextPreview = 0;
        }

        public void Load(IReadOnlyList<FoundationEdgePiece> saved)
        {
            foreach (var doorway in saved)
                AddFrame(doorway, CreateFrame(doorway));
            RebuildCornerPosts();
            RefreshStairwellDoorways();
        }

        // Stairwell foundations (centre, deck height) by stairs id, for the wide stairwell doorways.
        private readonly Dictionary<string, WorldPosition> stairwells = new Dictionary<string, WorldPosition>(StringComparer.Ordinal);
        internal static int StairwellDoorways;   // QA: ground-floor doorways currently built wide

        // A ground-floor doorway whose own foundation, or the foundation across its edge, holds stairs is rebuilt wide
        // (FoundationEdgePiece.IntoStairwell); one that no longer leads into a stairwell goes back to normal width.
        private void RefreshStairwellDoorways()
        {
            int wide = 0;
            foreach (var frame in frames.Values.ToList())
            {
                var state = frame.State;
                if (state.IsWall || state.IsWindow || state.Level != 0) continue;
                var axis = state.Edge == FoundationEdge.North ? (X: 0f, Z: 1f) : state.Edge == FoundationEdge.East ? (X: 1f, Z: 0f) :
                    state.Edge == FoundationEdge.South ? (X: 0f, Z: -1f) : (X: -1f, Z: 0f);
                float half = BaseMarkerStore.FoundationWidth * .5f;
                bool into = stairwells.Values.Any(well => Math.Abs(well.Y + BaseMarkerStore.FoundationHeight - state.Position.Y) < .35f &&
                    ((Math.Abs(well.X - (state.Position.X + axis.X * half)) < .1f && Math.Abs(well.Z - (state.Position.Z + axis.Z * half)) < .1f) ||
                     (Math.Abs(well.X - (state.Position.X - axis.X * half)) < .1f && Math.Abs(well.Z - (state.Position.Z - axis.Z * half)) < .1f)));
                if (into) wide++;
                if (into == state.IntoStairwell) continue;
                frames.Remove(frame.Root);
                UnityEngine.Object.Destroy(frame.Root);
                state.IntoStairwell = into;
                AddFrame(state, CreateFrame(state));
            }
            StairwellDoorways = wide;
            Physics.SyncTransforms();
        }

        public void LoadRoofs(IReadOnlyList<Building> foundations, IReadOnlyList<string> supports)
        {
            var byId = foundations.ToDictionary(piece => piece.Id, StringComparer.Ordinal);
            foreach (string id in supports)
                roofs.Add(id, CreatePart("Wooden roof", FoundationEdgePiece.RoofBounds(byId[id].Position), null));
        }

        public void LoadUpperRoofs(IReadOnlyList<Building> foundations, IReadOnlyList<string> supports)
        {
            var byId = foundations.ToDictionary(piece => piece.Id, StringComparer.Ordinal);
            foreach (string id in supports)
                if (byId.TryGetValue(id, out var foundation))
                    upperRoofs.Add(id, CreatePart("Wooden roof", FoundationEdgePiece.RoofBounds(foundation.Position, 1), null));
        }

        public void LoadStairs(IReadOnlyList<Building> foundations, IReadOnlyList<FoundationStairs> saved)
        {
            var byId = foundations.ToDictionary(piece => piece.Id, StringComparer.Ordinal);
            foreach (var stairs in saved)
                if (byId.TryGetValue(stairs.FoundationId, out var foundation))
                { stairsPieces[stairs.Id] = CreateStairs(stairs, foundation.Position); stairsState[stairs.Id] = stairs; stairwells[stairs.Id] = foundation.Position; }
            RefreshStairwellDoorways();
        }

        internal static Func<string, bool> PlaceGhost;
        internal static Func<string, string> GhostProblem;
        private float nextGhostCheck; private string ghostProblem, ghostCheckedKind;
        private GameObject justPlaced; private string justPlacedKind; private Vector3 justPlacedAt;
        public void LoadDeployables(IReadOnlyList<Building> saved)
        {
            foreach (var item in saved) { SettleOffGrassTerrain(item); deployables[item.Id] = CreateDeployable(item); }
        }

        // Pieces placed before Dec 2 on a map with a floating grass terrain (Shoreline) were saved about 0.6 m in the air.
        // One that sits exactly on that grass surface with the real ground well below it is shown on the ground instead.
        internal static int GrassSettled;   // QA counter
        private static void SettleOffGrassTerrain(Building item)
        {
            try
            {
                var p = item.Position; var from = new Vector3(p.X, p.Y + .25f, p.Z);
                foreach (var hit in Physics.RaycastAll(from, Vector3.down, .5f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                {
                    if (!RaidAim.IsGrassTerrain(hit.collider) || Mathf.Abs(hit.point.y - p.Y) > .12f) continue;
                    if (Physics.Raycast(from, Vector3.down, out var ground, 1.8f, LayersMaskController.PlayerCollisionsMask, QueryTriggerInteraction.Ignore) && ground.point.y < p.Y - .2f)
                    { p.Y = ground.point.y + (p.Y - hit.point.y); GrassSettled++; }
                    return;
                }
            }
            catch (Exception) { }
        }

        public void LoadPitchedRoofs(IReadOnlyList<Building> foundations, IReadOnlyList<string> saved)
        {
            var byId = foundations.ToDictionary(piece => piece.Id, StringComparer.Ordinal);
            foreach (string key in saved)
            {
                var split = key.Split('|');
                if (byId.TryGetValue(split[0], out var foundation)) pitchedRoofs[key] = CreatePitchedRoof(foundation.Position, split[1] == "1" ? 1 : 0, false);
            }
        }

        private static SurfaceKind KindOf(string material) =>
            material == "logs" ? SurfaceKind.Logs : material == "canvas" ? SurfaceKind.Canvas : material == "stone" ? SurfaceKind.Stone :
            material == "crate" ? SurfaceKind.Crate : SurfaceKind.Planks;

        private static Font signFont;
        private static Mesh sphereMesh;
        private static Texture2D bannerRed;
        // The ghost of a round part is round too (same meshes the finished piece uses).
        private static Mesh GhostShape(string kind, string name, EdgePiecePart box)
        {
            if (name == "Palisade log") return RoundLog(.32f / Mathf.Max(1f, box.Height), .56f, 0);
            if (name == "Gate post") return RoundLog(.3f / Mathf.Max(1f, box.Height), .56f, 0);
            if (name == "Gate beam") return RoundLog(0f, .5f, box.Width >= box.Depth ? 1 : 2);
            if (name == "Spike") return RoundLog(.3f, .5f, 0);
            if (kind == "barrel" || name == "Block stump" || name == "Block top") return RoundLog(0f, .5f, 0);
            return null;
        }

        // The world plugin owns the code that lays one of the game's own item models on a spot (its camp goods); this
        // plugin reaches it by name, and simply goes without the prop if that plugin is not there.
        private static Type campGoods;
        private static bool CampItem(string method, params object[] arguments)
        {
            try
            {
                if (campGoods == null)
                    foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                    { campGoods = assembly.GetType("TarkovSurvival.Client.CampGoods", false); if (campGoods != null) break; }
                var call = campGoods?.GetMethod(method, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                if (call == null) return false;
                call.Invoke(null, arguments); return true;
            }
            catch (Exception) { return false; }
        }

        private static GameObject CreateDeployable(Building item)
        {
            var root = new GameObject("Survival deployable " + item.Kind);
            bool goods = false; Renderer generatorLight = null, lampBulb = null;
            foreach (var part in Deployable.Parts(item.Kind, item.Position, item.Kind == "palisade-gate" && item.Name == "open"))
            {
                var box = part.Box;
                // High walls and gates on a slope: every log and post reaches down to the ground under it (up to 1.5 m).
                if (part.Name == "Palisade log" || part.Name == "Gate post")
                {
                    float bottom = box.Y - box.Height * .5f;
                    if (Physics.Raycast(new Vector3(box.X, bottom + .3f, box.Z), Vector3.down, out var ground, 1.8f, LayersMaskController.PlayerCollisionsMask, QueryTriggerInteraction.Ignore) &&
                        ground.point.y < bottom - .02f)
                    {
                        float top = box.Y + box.Height * .5f, newBottom = ground.point.y - .05f;
                        box = new EdgePiecePart { X = box.X, Z = box.Z, Width = box.Width, Depth = box.Depth, Height = top - newBottom, Y = (top + newBottom) * .5f };
                    }
                }
                var piece = CreatePart(part.Name, box, root.transform, collision: part.Solid);
                var renderer = piece.GetComponent<Renderer>();
                if (part.Material == "none") { renderer.enabled = false; continue; }
                // Round timber (Dec 2): the high wall's logs are round with sharpened tips, and upright posts are round too.
                // Only the look changes - the mesh fills the same box, so the collider, ballistics and placement are untouched.
                if (part.Name == "Spike")
                {
                    // Spikes: a long hewn point, each stake leaning its own way.
                    piece.GetComponent<MeshFilter>().sharedMesh = RoundLog(.3f, .5f, 0);
                    float lean = (box.X * 53.3f + box.Z * 91.7f) % 1f;
                    piece.transform.rotation = Quaternion.Euler(Mathf.Sin(lean * 40f) * 14f, 0f, Mathf.Cos(lean * 23f) * 14f);
                    SurvivalMaterials.Apply(renderer, SurfaceKind.Logs);
                    continue;
                }
                if (part.Name == "Palisade log") piece.GetComponent<MeshFilter>().sharedMesh = RoundLog(.32f / Mathf.Max(1f, box.Height), .56f, 0);
                // The gate's posts are sharpened like the wall's logs (oval, they are deeper than wide); its beam is a round log.
                else if (part.Name == "Gate post") piece.GetComponent<MeshFilter>().sharedMesh = RoundLog(.3f / Mathf.Max(1f, box.Height), .56f, 0);
                else if (part.Name == "Gate beam") piece.GetComponent<MeshFilter>().sharedMesh = RoundLog(0f, .5f, box.Width >= box.Depth ? 1 : 2);
                else if (part.Material == "logs" && part.Name != "Fire log")
                {
                    // Any log-like part - at least three times as long as it is thick, with a roughly square section -
                    // becomes a round log along its length: legs, posts, poles, rails, beams, barricade logs, firewood.
                    float w = box.Width, h = box.Height, d = box.Depth;
                    int axis = h >= w && h >= d ? 0 : w >= d ? 1 : 2;
                    float length = axis == 0 ? h : axis == 1 ? w : d, a = axis == 0 ? w : h, b = axis == 2 ? w : d;
                    if (axis == 1) { a = h; b = d; }
                    if (length >= 3f * Mathf.Max(a, b) && Mathf.Min(a, b) >= .7f * Mathf.Max(a, b))
                        piece.GetComponent<MeshFilter>().sharedMesh = RoundLog(0f, .5f, axis);
                }
                // Campfire (Dec 2): the two square crossed logs are replaced by round, charred logs stacked as a real fire lay
                // (DressCampfire); the ember bed is a round glowing disc instead of an orange square.
                if (item.Kind == "torch" && (part.Name == "Torch basket" || part.Name == "Embers"))
                {
                    // Torch head (Dec 2): a round charred bowl with a small dark-red glow in it, not an orange cube on a plate.
                    piece.GetComponent<MeshFilter>().sharedMesh = RoundLog(0f, .5f, 0);
                    if (part.Name == "Embers") { piece.transform.localScale = Vector3.Scale(piece.transform.localScale, new Vector3(.85f, .5f, .85f)); Tint(piece, new Color(.6f, .16f, .03f)); }
                    else
                    {
                        if (charBrown == null) { charBrown = Solid("Tarkov Survival charred log", new Color(.2f, .15f, .11f)); charBlack = Solid("Tarkov Survival coal", new Color(.05f, .045f, .04f)); }
                        SurvivalMaterials.ApplyTinted(renderer, SurfaceKind.Logs, new Color(.3f, .26f, .23f), charBrown);
                    }
                    continue;
                }
                if (item.Kind == "campfire" && part.Name == "Fire log") { renderer.enabled = false; continue; }
                if (item.Kind == "campfire" && part.Name == "Embers")
                {
                    piece.GetComponent<MeshFilter>().sharedMesh = CylinderMesh();
                    piece.transform.localScale = new Vector3(.56f, .02f, .56f);
                    Tint(piece, new Color(.62f, .17f, .04f));
                    continue;
                }
                if (part.Name == "Stone")
                {
                    // Fire-ring stones: rounded, slightly squashed, each turned differently.
                    if (sphereMesh == null) { var ball = GameObject.CreatePrimitive(PrimitiveType.Sphere); sphereMesh = ball.GetComponent<MeshFilter>().sharedMesh; UnityEngine.Object.Destroy(ball); }
                    piece.GetComponent<MeshFilter>().sharedMesh = sphereMesh;
                    piece.transform.rotation = Quaternion.Euler(0, (part.Box.X * 97f + part.Box.Z * 53f) % 360f, 0);
                    // No two stones the same size (0.8x to 1.3x), a little wider than tall.
                    float stone = .8f + Mathf.Abs((part.Box.X * 31.7f + part.Box.Z * 17.3f) % 1f) * .5f;
                    piece.transform.localScale = Vector3.Scale(piece.transform.localScale, new Vector3(stone * 1.1f, stone * .9f, stone));
                    SurvivalMaterials.Apply(renderer, SurfaceKind.Stone);
                    continue;
                }
                if (item.Kind == "generator")
                {
                    // Generator (Dec 3): army-green block, black skid and stack; the game's own electric motor, metal fuel
                    // tank and car battery are laid on their placeholders (which keep a matching tint if that cannot load).
                    string model = part.Name == "Generator motor" ? "5d1b2fa286f77425227d1674" : part.Name == "Generator tank" ? "5d1b36a186f7742523398433"
                        : part.Name == "Generator battery" ? "5733279d245977289b77ec24" : null;
                    if (model != null) { if (CampItem("AddExact", piece, model)) goods = true; Tint(piece, new Color(.2f, .24f, .18f)); continue; }
                    if (part.Name == "Generator exhaust") piece.GetComponent<MeshFilter>().sharedMesh = RoundLog(0f, .5f, 0);
                    if (part.Name == "Generator light") { generatorLight = renderer; Tint(piece, new Color(.1f, .1f, .09f)); continue; }
                    Tint(piece, part.Material == "steel" ? new Color(.24f, .29f, .2f) : new Color(.08f, .08f, .075f));
                    continue;
                }
                if (item.Kind == "lamp" && part.Material != "logs")
                {
                    if (part.Name == "Lamp bulb") { lampBulb = renderer; piece.GetComponent<MeshFilter>().sharedMesh = RoundLog(0f, .5f, 0); Tint(piece, new Color(.12f, .12f, .11f)); continue; }
                    if (part.Name == "Lamp shade") piece.GetComponent<MeshFilter>().sharedMesh = RoundLog(0f, .5f, 0);
                    Tint(piece, new Color(.16f, .17f, .16f));
                    continue;
                }
                if (part.Material == "glass")
                {
                    Tint(piece, new Color(1f, .78f, .38f));
                    if (part.Name == "Lantern glass") DressLantern(root, box);
                    continue;
                }
                if (part.Name == "Banner cloth")
                {
                    // The camp banner hangs in a deep red so it reads from across a field.
                    if (bannerRed == null) { bannerRed = new Texture2D(1, 1, TextureFormat.RGBA32, false) { name = "Tarkov Survival banner red" }; bannerRed.SetPixel(0, 0, new Color(.52f, .13f, .1f)); bannerRed.Apply(); }
                    SurvivalMaterials.ApplyTinted(renderer, SurfaceKind.Canvas, new Color(.62f, .16f, .12f), bannerRed);
                    continue;
                }
                if (part.Material == "ember") { Tint(piece, new Color(.95f, .35f, .08f)); continue; }
                if (item.Kind == "chopblock")
                {
                    if (part.Name == "Block stump" || part.Name == "Block top") piece.GetComponent<MeshFilter>().sharedMesh = RoundLog(0f, .5f, 0);
                    if (part.Name == "Block top") { Tint(piece, new Color(.74f, .62f, .43f)); continue; }
                    if (part.Name == "Block axe") { goods = CampItem("AddExact", piece, "5c012ffc0db834001d23f03f"); SurvivalMaterials.Apply(renderer, SurfaceKind.Planks); continue; }
                }
                if (item.Kind == "barrel")
                {
                    // Round like a real cask; the water is a dull dark blue-grey disc inside the rim.
                    piece.GetComponent<MeshFilter>().sharedMesh = RoundLog(0f, .5f, 0);
                    if (part.Name == "Barrel water") { Tint(piece, WaterLevel.Full); piece.AddComponent<WaterLevel>(); continue; }
                    if (part.Name == "Barrel hoop") { Tint(piece, new Color(.13f, .12f, .11f)); continue; }
                }
                if (part.Material == "chalk") { Tint(piece, new Color(.86f, .83f, .74f)); continue; }
                if (part.Material == "soot") { Tint(piece, new Color(.09f, .085f, .08f)); continue; }
                if (!part.Solid || part.Material != "planks") SurvivalMaterials.Apply(renderer, KindOf(part.Material));
            }
            if (item.Kind == "campfire") DressCampfire(root, new Vector3(item.Position.X, item.Position.Y, item.Position.Z));
            if (item.Kind == "spikes") root.AddComponent<SpikeTrap>().Centre = new Vector3(item.Position.X, item.Position.Y, item.Position.Z);
            if (item.Kind == "generator") { var status = root.AddComponent<GeneratorStatus>(); status.Light = generatorLight; status.At = new Vector3(item.Position.X, item.Position.Y, item.Position.Z); }
            if (Deployable.Light(item.Kind, item.Position, out float x, out float y, out float z, out float range, out float intensity))
            {
                var holder = new GameObject("Deployable light");
                holder.transform.SetParent(root.transform, false);
                holder.transform.position = new Vector3(x, y, z);
                var light = holder.AddComponent<Light>();
                light.type = LightType.Point; light.range = range; light.intensity = intensity; light.shadows = LightShadows.None;
                if (item.Kind == "lamp")
                {
                    // Electric lamp: steady, a cooler white, and lit only while a running generator reaches it (no switch).
                    light.color = new Color(1f, .93f, .8f); light.enabled = false;
                    var powered = root.AddComponent<PoweredLamp>(); powered.Lamp = light; powered.Bulb = lampBulb; powered.At = new Vector3(x, y, z);
                    if (goods) CampItem("ReplaceAll", new object[] { null });
                    return root;
                }
                light.color = item.Kind == "campfire" || item.Kind == "torch" ? new Color(1f, .55f, .2f) : new Color(1f, .78f, .45f);
                holder.AddComponent<DeployFlicker>().Base = intensity;
                if (item.Kind == "campfire" || item.Kind == "torch") holder.AddComponent<DeployFlame>().Big = item.Kind == "campfire";
                if (item.Kind == "campfire") CampfireRest.Register(holder.transform);
                LightSwitch.Register(holder, root.transform, item.Kind, item.Id);
            }
            if (item.Kind == "sign" && !string.IsNullOrEmpty(item.Name))
            {
                var board = root.transform.Cast<Transform>().FirstOrDefault(child => child.name == "Sign board");
                if (board != null) foreach (float side in new[] { 1f, -1f }) AddSignText(board, item.Name, side);
            }
            if (goods) CampItem("ReplaceAll", new object[] { null });
            return root;
        }

        private static void AddSignText(Transform board, string text, float side)
        {
            if (signFont == null)
                signFont = Resources.FindObjectsOfTypeAll<Font>().FirstOrDefault(f => f != null && f.name.IndexOf("Bender", StringComparison.OrdinalIgnoreCase) >= 0 && f.name.IndexOf("Bold", StringComparison.OrdinalIgnoreCase) >= 0)
                    ?? Resources.FindObjectsOfTypeAll<Font>().FirstOrDefault(f => f != null && f.name.IndexOf("Bender", StringComparison.OrdinalIgnoreCase) >= 0);
            if (signFont == null) return;
            // The board is a scaled cube (wide x tall x thin, or thin x tall x wide after a quarter turn). The text lives
            // beside the board under the unscaled deployable root, so the board's non-uniform scale never stretches it:
            // the old version parented it to the board and, on turned signs, letters ran 20+ m across the map.
            var scale = board.lossyScale;
            bool thinAlongZ = scale.z < scale.x;
            float thin = thinAlongZ ? scale.z : scale.x, wide = thinAlongZ ? scale.x : scale.z;
            var normal = thinAlongZ ? Vector3.forward : Vector3.right;
            var holder = new GameObject("Sign text");
            holder.transform.SetParent(board.parent, false);
            holder.transform.localScale = Vector3.one;
            holder.transform.position = board.position + normal * side * (thin * .5f + .012f);
            // TextMesh faces -Z of its own transform (readable when looking along +Z at it), so turn it to face outward.
            holder.transform.rotation = Quaternion.LookRotation(-normal * side, Vector3.up);
            var mesh = holder.AddComponent<TextMesh>();
            mesh.font = signFont; mesh.text = text.ToUpperInvariant(); mesh.fontSize = 96;
            // At characterSize .02 and fontSize 96 a capital is about .19 m tall and 9 of them fill the .9 m board.
            float fit = Mathf.Min(1f, 9f / Mathf.Max(1, text.Length)) * (wide / .9f);
            mesh.characterSize = .02f * fit;
            mesh.anchor = TextAnchor.MiddleCenter; mesh.alignment = TextAlignment.Center; mesh.color = new Color(.16f, .12f, .08f);
            var renderer = holder.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = SurvivalMaterials.SignTextMaterial(signFont); renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }


        internal sealed class DeployFlicker : MonoBehaviour
        {
            internal float Base; private Light lamp; private float seed;
            private void Awake() { lamp = GetComponent<Light>(); seed = UnityEngine.Random.value * 100f; }
            private void Update() { if (lamp != null) lamp.intensity = Base * (.84f + .16f * Mathf.PerlinNoise(Time.time * 2.3f, seed)); }
        }

        // A real flame on campfires and torches: a copy of the game's own stove / candle fire effect from the loaded map
        // (nothing shipped). Maps without one keep the glowing embers and the flickering light.
        internal sealed class DeployFlame : MonoBehaviour
        {
            internal bool Big; private GameObject flame; private float next;
            private static GameObject template; private static float nextScan;
            internal static int Lit; internal static string Source;   // QA
            private static readonly string[] Wanted = { "TorchFire", "Candle_Fire" };

            private void Update()
            {
                if (flame != null || Time.time < next) return;
                next = Time.time + 6f;
                try
                {
                    var source = Template();
                    if (source == null) return;
                    flame = Instantiate(source, transform);
                    flame.name = "Survival flame";
                    flame.transform.position = transform.position + (Big ? Vector3.down * .3f : Vector3.down * .06f);
                    flame.transform.rotation = source.transform.rotation;
                    flame.transform.localScale = source.transform.localScale * (Big ? 2.5f : 1f);
                    foreach (var collider in flame.GetComponentsInChildren<Collider>(true)) Destroy(collider);
                    foreach (var child in flame.GetComponentsInChildren<Transform>(true)) child.gameObject.SetActive(true);
                    if (Big)
                    {
                        // A campfire burns with more than one tongue: two smaller flames low among the logs.
                        foreach (var offset in new[] { new Vector3(.1f, -.38f, .06f), new Vector3(-.08f, -.4f, -.09f) })
                        {
                            var tongue = Instantiate(source, transform);
                            tongue.name = "Survival flame";
                            tongue.transform.position = transform.position + offset;
                            tongue.transform.rotation = source.transform.rotation;
                            tongue.transform.localScale = source.transform.localScale * 1.5f;
                            foreach (var collider in tongue.GetComponentsInChildren<Collider>(true)) Destroy(collider);
                            foreach (var child in tongue.GetComponentsInChildren<Transform>(true)) child.gameObject.SetActive(true);
                        }
                    }
                    Lit++;
                }
                catch (Exception) { next = Time.time + 60f; }
            }

            private static GameObject Template()
            {
                if (template != null) return template;
                if (Time.time < nextScan) return null;
                nextScan = Time.time + 20f;
                int best = int.MaxValue; Transform found = null;
                foreach (var candidate in Resources.FindObjectsOfTypeAll<Transform>())
                {
                    if (candidate == null) continue;
                    int rank = Array.IndexOf(Wanted, candidate.name);
                    if (rank < 0 || rank >= best) continue;
                    if (candidate.GetComponentInParent<DeployFlame>() != null) continue;
                    bool particles = false;
                    foreach (var component in candidate.GetComponents<Component>()) if (component != null && component.GetType().Name == "ParticleSystem") particles = true;
                    if (!particles) continue;
                    best = rank; found = candidate;
                }
                if (found != null) { template = found.gameObject; Source = found.name + " < " + (found.parent != null ? found.parent.name : "-"); }
                return template;
            }
        }

        // ---- Pitched (gable) roof over a flat roof: two board slopes on a ridge beam, gable ends, small overhangs. ----
        private const float PitchRise = .9f, PitchHalfSpan = 1.12f;
        private static Mesh gableMesh;
        private static Mesh GableMesh
        {
            get
            {
                if (gableMesh != null) return gableMesh;
                var a = new Vector3(0, 0, -1f); var b = new Vector3(0, 0, 1f); var c = new Vector3(0, PitchRise - .04f, 0);
                var vertices = new List<Vector3>(); var normals = new List<Vector3>(); var uvs = new List<Vector2>(); var indices = new List<int>();
                void Face(Vector3[] points, Vector3 outward)
                {
                    int start = vertices.Count;
                    foreach (var point in points) { vertices.Add(point); normals.Add(outward); uvs.Add(new Vector2(point.z + point.x, point.y)); }
                    for (int i = 1; i + 1 < points.Length; i++)
                    {
                        int i0 = start, i1 = start + i, i2 = start + i + 1;
                        if (Vector3.Dot(Vector3.Cross(points[i] - points[0], points[i + 1] - points[0]), outward) < 0) { int t = i1; i1 = i2; i2 = t; }
                        indices.Add(i0); indices.Add(i1); indices.Add(i2);
                    }
                }
                var half = Vector3.right * .04f;
                Face(new[] { a + half, b + half, c + half }, Vector3.right);
                Face(new[] { a - half, b - half, c - half }, Vector3.left);
                gableMesh = new Mesh { name = "Tarkov Survival gable end" };
                gableMesh.SetVertices(vertices); gableMesh.SetNormals(normals); gableMesh.SetUVs(0, uvs); gableMesh.SetTriangles(indices, 0);
                gableMesh.RecalculateTangents(); gableMesh.RecalculateBounds();
                return gableMesh;
            }
        }

        private static float PitchBase(WorldPosition foundation, int level)
        {
            var roof = FoundationEdgePiece.RoofBounds(foundation, level);
            return roof.Y + roof.Height * .5f;
        }

        private static GameObject CreatePitchedRoof(WorldPosition foundation, int level, bool preview)
        {
            var root = new GameObject(preview ? "Pitched roof preview" : "Wooden pitched roof");
            float baseY = PitchBase(foundation, level);
            float slope = Mathf.Atan2(PitchRise, PitchHalfSpan) * Mathf.Rad2Deg, length = Mathf.Sqrt(PitchRise * PitchRise + PitchHalfSpan * PitchHalfSpan) + .08f;
            foreach (float side in new[] { -1f, 1f })
            {
                var panel = CreatePart("Pitched roof slope", new EdgePiecePart { X = foundation.X, Y = baseY + PitchRise * .5f + .04f, Z = foundation.Z + side * PitchHalfSpan * .5f,
                    Width = BaseMarkerStore.FoundationWidth + .3f, Height = .08f, Depth = length }, root.transform, collision: !preview);
                panel.transform.rotation = Quaternion.Euler(side * slope, 0, 0);
                if (preview) SurvivalMaterials.Ghost(panel.GetComponent<Renderer>(), true);
            }
            var ridge = CreatePart("Roof ridge", new EdgePiecePart { X = foundation.X, Y = baseY + PitchRise + .04f, Z = foundation.Z, Width = BaseMarkerStore.FoundationWidth + .34f, Height = .12f, Depth = .12f }, root.transform, collision: false);
            if (preview) SurvivalMaterials.Ghost(ridge.GetComponent<Renderer>(), true); else SurvivalMaterials.Apply(ridge.GetComponent<Renderer>(), SurfaceKind.Logs);
            foreach (float end in new[] { -1f, 1f })
            {
                var gable = new GameObject("Gable end");
                gable.transform.SetParent(root.transform, false);
                gable.transform.position = new Vector3(foundation.X + end * (BaseMarkerStore.FoundationWidth * .5f - .04f), baseY, foundation.Z);
                gable.AddComponent<MeshFilter>().sharedMesh = GableMesh;
                var renderer = gable.AddComponent<MeshRenderer>();
                var probe = GameObject.CreatePrimitive(PrimitiveType.Cube); renderer.sharedMaterial = probe.GetComponent<Renderer>().sharedMaterial; UnityEngine.Object.Destroy(probe);
                if (preview) SurvivalMaterials.Ghost(renderer, true); else SurvivalMaterials.Apply(renderer, SurfaceKind.Planks);
            }
            return root;
        }

        private GameObject pitchedPreview;
        private void PreviewPitched(GameObject target, IDictionary<GameObject, Building> foundations, bool place, Func<BaseMarkerStore> openStore,
                                    Func<Rules> readRules, string map, Action<string> show)
        {
            string id = roofs.FirstOrDefault(pair => pair.Value == target).Key; int level = 0;
            string upper = upperRoofs.FirstOrDefault(pair => pair.Value == target).Key;
            if (upper != null) { id = upper; level = 1; }
            if (id == null && foundations.TryGetValue(target, out var aimed)) { id = aimed.Id; level = upperRoofs.ContainsKey(id) ? 1 : 0; }
            var support = id == null ? null : foundations.Values.FirstOrDefault(piece => piece.Id == id);
            if (support == null || !(level == 0 ? roofs.ContainsKey(id) : upperRoofs.ContainsKey(id)))
            {
                HidePreview(); Hint = "Aim at a finished flat roof."; HintValid = false;
                if (place) show(Hint);
                return;
            }
            bool upperStanding = level == 0 && (upperRoofs.ContainsKey(id) || frames.Values.Any(frame => frame.State.FoundationId == id && frame.State.Level == 1));
            bool exists = pitchedRoofs.ContainsKey(id + "|" + level);
            if (pitchedPreview != null) UnityEngine.Object.Destroy(pitchedPreview);
            pitchedPreview = CreatePitchedRoof(support.Position, level, true);
            foreach (var renderer in pitchedPreview.GetComponentsInChildren<Renderer>()) SurvivalMaterials.Ghost(renderer, !exists && !upperStanding);
            foreach (var part in preview) if (part != null) part.SetActive(false);
            HintValid = !exists && !upperStanding;
            Hint = exists ? "This roof is already pitched." : upperStanding ? "An upper storey stands on this roof - pitch the top roof instead." : "Ready - press Build to place." + Stability.Text(Stability.Level(level));
            if (!place) return;
            if (!HintValid) { show(Hint); return; }
            if (!openStore().TryPlacePitchedRoof(support.Id, level, map, readRules(), out int wood, out string reason)) { show(reason + " Wood: " + wood + "."); return; }
            string key = support.Id + "|" + level;
            pitchedRoofs[key] = CreatePitchedRoof(support.Position, level, false);
            RecordPlaced("pitched-roof:" + key); SurvivalFeedback.Hammer(new Vector3(support.Position.X, PitchBase(support.Position, level) + .5f, support.Position.Z));
            UnityEngine.Object.Destroy(pitchedPreview); pitchedPreview = null;
            show("Pitched roof built. Wood left: " + wood + ".");
        }

        private void PreviewDeploy(Player player, RaycastHit hit, IDictionary<GameObject, Building> foundations, bool place, Func<BaseMarkerStore> openStore, Func<Rules> readRules, string map, Action<string> show)
        {
            string kind = DeployKind;
            bool mounted = Deployable.WallMounted(kind);
            if (mounted ? Mathf.Abs(hit.normal.y) > .3f : hit.normal.y < .7f)
            {
                HidePreview(); Hint = mounted ? "Aim at a wall." : "Aim at the ground, a floor or a foundation."; HintValid = false;
                if (place) show(Hint);
                return;
            }
            var camera = RaidAim.CameraFor(player);
            var look = camera != null ? camera.transform.forward : player.gameObject.transform.forward;
            // Faces the player (its front toward you), turned by the Rotate key in quarter turns.
            float yaw = (Mathf.Round((Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg + 180f) / 90f) + Rotation) * 90f;
            var point = hit.point;
            bool snapped = false;
            if (mounted)
                yaw = Mathf.Round(Mathf.Atan2(hit.normal.x, hit.normal.z) * Mathf.Rad2Deg / 90f) * 90f;   // faces out of the wall
            else if (kind == "shelf" || kind == "chair" || kind == "table" || kind == "sign" || kind == "barricade" || kind == "bench" || kind == "crate" || kind == "target" || kind == "rack" || kind == "woodpile")
            {
                // Against a wall: if a wall is within reach of the aimed spot, the piece backs onto it, square to it.
                var foot = Deployable.Footprint(kind);
                float best = foot.Depth * .5f + .35f; Vector3 wallNormal = Vector3.zero, wallPoint = Vector3.zero;
                foreach (var direction in new[] { Vector3.forward, Vector3.back, Vector3.left, Vector3.right })
                    if (Physics.Raycast(point + Vector3.up * .6f, direction, out var wallHit, best, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
                        Mathf.Abs(wallHit.normal.y) < .3f && Vector3.Dot(wallHit.normal, -direction) > .9f)
                    { best = wallHit.distance; wallNormal = wallHit.normal; wallPoint = wallHit.point; }
                if (wallNormal != Vector3.zero)
                {
                    yaw = Mathf.Round(Mathf.Atan2(wallNormal.x, wallNormal.z) * Mathf.Rad2Deg / 90f) * 90f;
                    var square = Quaternion.Euler(0, yaw, 0) * Vector3.forward;
                    var along = point - wallPoint; along -= square * Vector3.Dot(along, square);
                    point = new Vector3(wallPoint.x, point.y, wallPoint.z) + new Vector3(along.x, 0, along.z) + square * (foot.Depth * .5f + .012f);
                    snapped = true;
                }
            }
            if (Deployable.HighWall(kind))
            {
                // Continue a line of high walls: aimed near the end of an existing one, the new section takes its place
                // beside it, end to end, facing the same way.
                if (palisadeCache == null || Time.realtimeSinceStartup >= nextPalisadeRead)
                {
                    nextPalisadeRead = Time.realtimeSinceStartup + 1f;
                    try { palisadeCache = openStore().LoadDeployables(map).Where(d => Deployable.HighWall(d.Kind)).ToList(); } catch { palisadeCache = new List<Building>(); }
                }
                // Candidates at each end of every section: straight on, or turned 90 degrees either way to make a corner
                // (the corner section starts where the first ends, so the corner is closed without the two overlapping).
                float bestDistance = 2.2f * 2.2f; Vector3 bestPoint = point; float bestYaw = yaw;
                float width = Deployable.Footprint("palisade").Width, depth = Deployable.Footprint("palisade").Depth;
                foreach (var other in palisadeCache)
                {
                    float r = other.Position.Yaw * Mathf.Deg2Rad;
                    var along = new Vector3(Mathf.Cos(r), 0, -Mathf.Sin(r));   // local +X after the quarter turn
                    var across = new Vector3(Mathf.Sin(r), 0, Mathf.Cos(r));   // local +Z (its front)
                    var centre = new Vector3(other.Position.X, other.Position.Y, other.Position.Z);
                    foreach (float side in new[] { -1f, 1f })
                    {
                        var end = centre + along * side * width * .5f;
                        var options = new List<(Vector3 Centre, float Yaw)> { (centre + along * side * width, other.Position.Yaw) };
                        foreach (float turn in new[] { -1f, 1f })
                            options.Add((end + along * side * depth * .5f + across * turn * (width * .5f - depth * .5f), other.Position.Yaw + 90f * turn * side));
                        foreach (var option in options)
                        {
                            float d = (new Vector2(option.Centre.x, option.Centre.z) - new Vector2(point.x, point.z)).sqrMagnitude;
                            if (d < bestDistance && Mathf.Abs(option.Centre.y - point.y) < 1.2f) { bestDistance = d; bestPoint = option.Centre; bestYaw = option.Yaw; snapped = true; }
                        }
                    }
                }
                if (snapped) { point = new Vector3(bestPoint.x, point.y, bestPoint.z); yaw = bestYaw; }
            }
            bool carrying = false;
            if (kind == "pillar")
            {
                // Aimed near a corner of a deck (or of a flat roof), the pillar stands in that corner, where it carries
                // the roof above: walls or pillars, a roof only asks for two opposite sides.
                float nearest = FoundationEdgePiece.PillarSnapRange * FoundationEdgePiece.PillarSnapRange;
                foreach (var foundation in foundations.Values)
                    for (int level = 0; level <= 1; level++)
                    {
                        if (level == 1 && !roofs.ContainsKey(foundation.Id)) continue;
                        for (int corner = 0; corner < 4; corner++)
                        {
                            var spot = FoundationEdgePiece.PillarSpot(foundation.Position, corner, level);
                            if (Mathf.Abs(spot.Y - hit.point.y) > .25f) continue;
                            float d = (new Vector2(spot.X, spot.Z) - new Vector2(hit.point.x, hit.point.z)).sqrMagnitude;
                            if (d < nearest) { nearest = d; point = new Vector3(spot.X, spot.Y, spot.Z); yaw = 0f; carrying = true; }
                        }
                    }
                // Triangle decks too (Dec 3): a pillar in both corners of a side carries a triangle roof.
                foreach (var triangle in triangleState.Values)
                    for (int corner = 0; corner < 3; corner++)
                    {
                        var spot = TriangleFoundation.PillarSpot(triangle.Position, corner);
                        if (Mathf.Abs(spot.Y - hit.point.y) > .25f) continue;
                        float d = (new Vector2(spot.X, spot.Z) - new Vector2(hit.point.x, hit.point.z)).sqrMagnitude;
                        if (d < nearest) { nearest = d; point = new Vector3(spot.X, spot.Y, spot.Z); yaw = 0f; carrying = true; }
                    }
                snapped |= carrying;
            }
            // Still looking at the piece just built: no red "in the way" ghost drawn over it - say it is done instead.
            if (!place && justPlaced != null && kind == justPlacedKind && ((hit.collider != null && hit.collider.transform.IsChildOf(justPlaced.transform)) ||
                (new Vector2(point.x - justPlacedAt.x, point.z - justPlacedAt.z).sqrMagnitude < .09f && Mathf.Abs(point.y - justPlacedAt.y) < .6f)))
            {
                HidePreview();
                Hint = Deployable.Title(justPlacedKind) + " built. Aim somewhere else for the next one."; HintValid = true;
                return;
            }
            if (Deployable.IsGhost(kind)) yaw = 0f;   // the box and the bench always stand square to the map
            var at = new WorldPosition { Map = map, X = point.x, Y = point.y, Z = point.z, Yaw = yaw };
            var parts = Deployable.Parts(kind, at).ToArray();
            // Solid parts must be clear, lifted 3 cm so a slight slope under the feet does not count - 15 cm on bare ground,
            // whose bumps under a wide piece (a barricade on a grassy slope) are not obstacles.
            float lift = !mounted && (IsGround(hit.collider) || IsVegetation(hit.collider)) ? .15f : .03f;
            bool clear = (!mounted || parts.Where(part => part.Name == "Lantern glass").All(part => PartClear(part.Box, null))) &&
                parts.Where(part => part.Solid).All(part => PartClear(new EdgePiecePart { X = part.Box.X, Y = part.Box.Y + lift, Z = part.Box.Z,
                Width = part.Box.Width, Height = Mathf.Max(.02f, part.Box.Height - lift - .03f), Depth = part.Box.Depth }, null, Deployable.HighWall(kind)));
            bool named = kind != "sign" || Deployable.ValidSignText(SignText);
            string blockedBy = "Something is in the way.";
            bool onRoad = false;
            {
                // Never on a road or the BTR's route (Dec 3): the footprint is every part's box around the piece's centre.
                float reach = .5f;
                foreach (var part in parts)
                    reach = Mathf.Max(reach, new Vector2(part.Box.X - at.X, part.Box.Z - at.Z).magnitude + Mathf.Max(part.Box.Width, part.Box.Depth) * .5f);
                string roadWhy = RoadGuard.Problem(point, reach);
                if (roadWhy != null) { clear = false; blockedBy = roadWhy; onRoad = true; }
            }
            if (!onRoad && Deployable.IsGhost(kind))
            {
                // The world plugin's own placement test decides (asked five times a second): the ghost never promises a spot it refuses.
                if (Time.realtimeSinceStartup >= nextGhostCheck || ghostCheckedKind != kind)
                { nextGhostCheck = Time.realtimeSinceStartup + .2f; ghostCheckedKind = kind; try { ghostProblem = GhostProblem != null ? GhostProblem(kind) : null; } catch { ghostProblem = null; } }
                if (ghostProblem != null) { clear = false; blockedBy = ghostProblem; }
            }
            var drawn = parts.Where(part => part.Material != "none").Take(preview.Length).ToList();
            DrawPreview(drawn.Select(part => part.Box).ToList(), clear && named,
                !named ? "Type the sign's text in the Building menu first." : blockedBy, 100, drawn.Select(part => GhostShape(kind, part.Name, part.Box)).ToList());
            if (clear && named) Hint = "Ready - press Build. " + Deployable.Title(kind) + (carrying ? " (corner post: carries a roof)" : snapped ? (Deployable.HighWall(kind) ? " (continues the wall)" : " (against the wall)") : "") + (kind == "sign" ? " \"" + SignText + "\"" : "") + "; " + RotateKeyName + " turns it." + Stability.Text(100);
            if (!place) return;
            if (!clear || !named) { show(Hint); return; }
            if (Deployable.IsGhost(kind))
            {
                // Built by the world plugin where the crosshair is; it reports the result (and any refusal) itself.
                if (PlaceGhost == null || !PlaceGhost(kind)) show(Deployable.Title(kind) + " placement is unavailable. Try again after the world has loaded.");
                HidePreview(); nextGhostCheck = 0f;
                return;
            }
            if (!openStore().TryPlaceDeployable(kind, at, SignText, readRules(), out var saved, out int wood, out string reason)) { show(reason + " Wood: " + wood + "."); return; }
            deployables[saved.Id] = CreateDeployable(saved);
            palisadeCache = null;
            RecordPlaced(saved.Id); SurvivalFeedback.Hammer(hit.point + Vector3.up * .3f);
            justPlaced = deployables[saved.Id]; justPlacedKind = kind; justPlacedAt = point;
            Physics.SyncTransforms();
            HidePreview();
            show(Deployable.Title(kind) + " placed. Wood left: " + wood + ".");
        }

        public void LoadTriangles(IReadOnlyList<Building> saved)
        {
            foreach (var triangle in saved)
            { triangles[triangle.Id] = CreateTriangle(triangle.Position, false); triangleState[triangle.Id] = triangle; }
        }

        public void LoadSteps(IReadOnlyList<Building> saved, IEnumerable<Building> foundationList)
        {
            foreach (var steps in saved)
            {
                var owner = foundationList.FirstOrDefault(f => steps.Name != null && steps.Name.StartsWith(f.Id + "|", StringComparison.Ordinal));
                if (owner == null || !int.TryParse(steps.Name.Split('|')[1], out int edgeIndex)) continue;
                var parts = StepParts(owner.Position, (FoundationEdge)edgeIndex, out _);
                if (parts.Count > 0) stepPieces[steps.Id] = CreateSteps(parts, false);
            }
        }

        private const float StepRise = .18f, StepGoing = .3f, StepWidth = 1.2f;

        // Treads outside an edge, from the deck down to the ground there (measured now). Each is a solid block down to the
        // ground, so it is walkable and never floats. why: null, or the reason there are no steps to build.
        private static List<EdgePiecePart> StepParts(WorldPosition foundation, FoundationEdge edge, out string why)
        {
            why = null;
            var parts = new List<EdgePiecePart>();
            var at = FoundationEdgePiece.OnEdge(foundation, edge);
            float yaw = (int)edge * 90f * Mathf.Deg2Rad;
            var outward = new Vector3(Mathf.Sin(yaw), 0, Mathf.Cos(yaw));
            float deck = foundation.Y + BaseMarkerStore.FoundationHeight;
            for (int step = 1; step <= 9; step++)
            {
                float top = deck - step * StepRise;
                var centre = new Vector3(at.X, 0, at.Z) + outward * (StepGoing * (step - .5f));
                if (!Physics.Raycast(new Vector3(centre.x, deck + 1f, centre.z), Vector3.down, out var ground, 4f, LayersMaskController.PlayerCollisionsMask, QueryTriggerInteraction.Ignore))
                { why = "The ground falls away too far here for steps."; return new List<EdgePiecePart>(); }
                if (top <= ground.point.y + .04f)
                {
                    if (step == 1) why = "The deck is level with the ground here; no steps needed.";
                    break;
                }
                float bottom = Mathf.Min(ground.point.y - .05f, top - .1f);
                bool alongX = edge == FoundationEdge.North || edge == FoundationEdge.South;
                parts.Add(new EdgePiecePart { X = centre.x, Z = centre.z, Y = (top + bottom) * .5f, Height = top - bottom,
                    Width = alongX ? StepWidth : StepGoing, Depth = alongX ? StepGoing : StepWidth });
                if (step == 9) why = "The ground drops too far here for steps.";
            }
            if (why != null && why.StartsWith("The ground drops")) return new List<EdgePiecePart>();
            return parts;
        }

        private static GameObject CreateSteps(IReadOnlyList<EdgePiecePart> parts, bool ghost)
        {
            var root = new GameObject(ghost ? "Foundation steps preview" : "Foundation steps");
            foreach (var part in parts)
            {
                var block = CreatePart("Step", part, root.transform, collision: !ghost);
                if (ghost) SurvivalMaterials.Ghost(block.GetComponent<Renderer>(), true); else SurvivalMaterials.Apply(block.GetComponent<Renderer>(), SurfaceKind.Planks);
            }
            return root;
        }

        private GameObject stepsPreview;
        private List<Building> palisadeCache; private float nextPalisadeRead;
        internal static int GatesToggled;   // QA

        // For the on-screen key prompt: is this collider part of one of the doors or shutters, and is it open?
        internal bool DoorLookedAt(GameObject target, out bool open, out bool window)
        {
            open = false; window = false;
            var parent = target.transform.parent;
            if (parent == null || !frames.TryGetValue(parent.gameObject, out var frame) || frame.State.DoorId == null) return false;
            open = frame.State.IsOpen; window = frame.State.IsWindow; return true;
        }

        private void PreviewSteps(Building support, Vector3 point, bool place, Func<BaseMarkerStore> openStore, Func<Rules> readRules, string map, Action<string> show)
        {
            if (stepsPreview != null) { UnityEngine.Object.Destroy(stepsPreview); stepsPreview = null; }
            if (support == null)
            {
                HidePreview(); Hint = "Aim at a foundation near the edge where the steps should go."; HintValid = false;
                if (place) show(Hint);
                return;
            }
            var edge = ClosestEdge(support.Position, point);
            var parts = StepParts(support.Position, edge, out string why);
            if (parts.Count == 0)
            {
                HidePreview(); Hint = why ?? "No steps fit here."; HintValid = false;
                if (place) show(Hint);
                return;
            }
            bool clear = parts.All(part => BoxClear(new Vector3(part.X, part.Y + part.Height * .25f, part.Z), new Vector3(part.Width * .45f, part.Height * .2f, part.Depth * .45f), Quaternion.identity, null, ignoreTerrain: true));
            foreach (var old in preview) if (old != null) old.SetActive(false);
            stepsPreview = CreateSteps(parts, true);
            foreach (var renderer in stepsPreview.GetComponentsInChildren<Renderer>()) SurvivalMaterials.Ghost(renderer, clear);
            HintValid = clear;
            Hint = clear ? "Ready - press Build to place (" + parts.Count + " steps)." : "Something is in the way of the steps.";
            if (!place) return;
            UnityEngine.Object.Destroy(stepsPreview); stepsPreview = null;
            if (!clear) { show(Hint); return; }
            if (!openStore().TryPlaceSteps(support.Id, edge, map, readRules(), out var saved, out int wood, out string reason)) { show(reason + " Wood: " + wood + "."); return; }
            var built = CreateSteps(parts, false);
            stepPieces[saved.Id] = built;
            RecordPlaced(saved.Id);
            SurvivalFeedback.Hammer(built.transform.childCount > 0 ? built.transform.GetChild(0).position : point);
            show("Steps built. Wood left: " + wood + ".");
        }

        public void LoadTriangleRoofs(IReadOnlyList<string> saved)
        {
            foreach (var id in saved)
                if (triangleState.TryGetValue(id, out var triangle)) triangleRoofs[id] = CreateTriangleRoof(triangle.Position, false);
        }

        // The triangle deck mesh, thinner and with a 4% overhang, resting on the walls' tops.
        private static GameObject CreateTriangleRoof(WorldPosition triangle, bool ghost)
        {
            if (baseMaterial == null)
            {
                var probe = GameObject.CreatePrimitive(PrimitiveType.Cube);
                baseMaterial = probe.GetComponent<Renderer>().sharedMaterial;
                UnityEngine.Object.Destroy(probe);
            }
            var roof = new GameObject(ghost ? "Triangle roof preview" : "Wood triangle roof");
            roof.AddComponent<MeshFilter>().sharedMesh = TriangleMesh;
            var renderer = roof.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = baseMaterial;
            roof.transform.position = new Vector3(triangle.X, triangle.Y + BaseMarkerStore.FoundationHeight + FoundationEdgePiece.StoreyHeight - FoundationEdgePiece.RoofThickness, triangle.Z);
            roof.transform.rotation = Quaternion.Euler(0, triangle.Yaw, 0);
            roof.transform.localScale = new Vector3(1.04f, FoundationEdgePiece.RoofThickness / BaseMarkerStore.FoundationHeight, 1.04f);
            if (ghost) { SurvivalMaterials.Ghost(renderer, true); return roof; }
            var collider = roof.AddComponent<MeshCollider>();
            collider.sharedMesh = TriangleMesh; collider.convex = true;
            SurvivalMaterials.Apply(renderer, SurfaceKind.Planks);
            return roof;
        }

        // The triangle whose footprint is under a point anywhere from its deck to just above its roof.
        private string TriangleBelow(Vector3 point)
        {
            foreach (var pair in triangleState)
            {
                var deck = pair.Value.Position;
                float top = deck.Y + BaseMarkerStore.FoundationHeight;
                if (point.y < top - .35f || point.y > top + FoundationEdgePiece.StoreyHeight + .6f) continue;
                if (TriangleFoundation.Corners(deck).Any() && Vector2.Distance(new Vector2(point.x, point.z), new Vector2(deck.X, deck.Z)) <= TriangleFoundation.Circumradius &&
                    TriangleUnder(new Vector3(point.x, top, point.z)) == pair.Key)
                    return pair.Key;
            }
            return null;
        }

        private void PreviewTriangleRoof(string triangleId, bool place, Func<BaseMarkerStore> openStore, Func<Rules> readRules, string map, Action<string> show)
        {
            var triangle = triangleState[triangleId];
            bool exists = triangleRoofs.ContainsKey(triangleId);
            var store = openStore();
            int supports = BaseMarkerStore.TriangleRoofSupports(triangle, store.LoadTriangleWalls(map), store.LoadEdgePieces(map), StandingPillars(map));
            bool valid = !exists && supports >= 2;
            if (triangleRoofPreview == null) triangleRoofPreview = CreateTriangleRoof(triangle.Position, true);
            triangleRoofPreview.transform.position = new Vector3(triangle.Position.X, triangle.Position.Y + BaseMarkerStore.FoundationHeight + FoundationEdgePiece.StoreyHeight - FoundationEdgePiece.RoofThickness, triangle.Position.Z);
            triangleRoofPreview.transform.rotation = Quaternion.Euler(0, triangle.Position.Yaw, 0);
            SurvivalMaterials.Ghost(triangleRoofPreview.GetComponent<Renderer>(), valid);
            triangleRoofPreview.SetActive(true);
            foreach (var part in preview) if (part != null) part.SetActive(false);
            HintValid = valid;
            Hint = valid ? "Ready - press Build to place." : exists ? "This triangle already has a roof." : "A roof needs two sides of the triangle to rest on - full walls or corner pillars (" + supports + "/2).";
            if (!place) return;
            if (!valid) { show(Hint); return; }
            if (!store.TryPlaceTriangleRoof(triangleId, map, readRules(), out int wood, out string reason)) { show(reason + " Wood: " + wood + "."); return; }
            var roof = CreateTriangleRoof(triangle.Position, false);
            triangleRoofs[triangleId] = roof;
            RecordPlaced("triangle-roof:" + triangleId);
            SurvivalFeedback.Hammer(roof.transform.position);
            triangleRoofPreview.SetActive(false);
            show("Triangle roof built. Wood left: " + wood + ".");
        }

        public void LoadTriangleWalls(IReadOnlyList<Building> saved)
        {
            foreach (var wall in saved) triangleWalls[wall.Id] = CreateTriangleWall(wall.Position, wall.Kind == "tri-halfwall", false);
        }

        // A wall on a triangle edge: the square wall's boards built on a virtual north edge at the origin, then the whole
        // root turned onto the edge (yaw = the edge's outward normal), with timber posts at both corners.
        private static GameObject CreateTriangleWall(WorldPosition at, bool half, bool ghost)
        {
            var root = new GameObject(half ? "Wooden half wall (triangle)" : "Wooden wall (triangle)");
            var shape = new FoundationEdgePiece { Edge = FoundationEdge.North, IsWall = true, IsHalf = half,
                Position = new WorldPosition { Map = at.Map, X = 0, Y = 0, Z = 0, Yaw = 0 } };
            foreach (var part in shape.StructureParts())
            {
                var piece = CreatePart("Wall panel", part, root.transform);
                piece.transform.localRotation = Quaternion.Euler(0, 180f, 0);   // battens face into the building
                if (ghost) { piece.GetComponent<Collider>().enabled = false; SurvivalMaterials.Ghost(piece.GetComponent<Renderer>(), true); }
            }
            float height = half ? FoundationEdgePiece.HalfHeight : FoundationEdgePiece.StoreyHeight - FoundationEdgePiece.RoofThickness;
            foreach (float side in new[] { -1f, 1f })
            {
                var post = CreatePart("Corner post", new EdgePiecePart { X = side * BaseMarkerStore.FoundationWidth * .5f, Y = height * .5f, Z = 0,
                    Width = .15f, Height = height, Depth = .15f }, root.transform, collision: false);
                if (ghost) SurvivalMaterials.Ghost(post.GetComponent<Renderer>(), true); else SurvivalMaterials.Apply(post.GetComponent<Renderer>(), SurfaceKind.Logs);
            }
            root.transform.SetPositionAndRotation(new Vector3(at.X, at.Y, at.Z), Quaternion.Euler(0, at.Yaw, 0));
            return root;
        }

        // The triangle deck under an aim point (also when aiming at something standing on the deck or at its edge).
        private string TriangleUnder(Vector3 point)
        {
            foreach (var pair in triangleState)
            {
                var deck = pair.Value.Position;
                float top = deck.Y + BaseMarkerStore.FoundationHeight;
                if (point.y < top - .35f || point.y > top + 1.2f) continue;
                var corners = TriangleFoundation.Corners(deck).ToArray();
                bool inside = true;
                for (int index = 0; index < 3 && inside; index++)
                {
                    var a = corners[index]; var b = corners[(index + 1) % 3];
                    // Same side of each edge as the centroid, with a 10 cm margin outward for aims at the very edge.
                    float side(float px, float pz) => (b.X - a.X) * (pz - a.Z) - (b.Z - a.Z) * (px - a.X);
                    float reference = side(deck.X, deck.Z), here = side(point.x, point.z);
                    float length = (float)Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z));
                    inside = Math.Sign(reference) == Math.Sign(here) || Math.Abs(here) / length < .1f;
                }
                if (inside) return pair.Key;
            }
            return null;
        }

        private void PreviewTriangleWall(string triangleId, Vector3 point, bool half, bool place, Func<BaseMarkerStore> openStore,
                                         Func<Rules> readRules, string map, Action<string> show)
        {
            var triangle = triangleState[triangleId];
            int index = TriangleFoundation.ClosestEdge(triangle.Position, point.x, point.z);
            var at = TriangleFoundation.EdgeMidpoint(triangle.Position, index);
            bool taken = triangleWalls.Values.Any(wall => wall != null && (wall.transform.position - new Vector3(at.X, at.Y, at.Z)).sqrMagnitude < .01f) ||
                frames.Values.Any(frame => frame.State.Level == 0 && TriangleFoundation.SameEdge(frame.State.Position, at));
            // Space for the wall: a thin box along the middle 1.36 m of the edge, above the deck (clear of the corners, where
            // the walls on the triangle's other edges meet this one).
            float height = half ? FoundationEdgePiece.HalfHeight : FoundationEdgePiece.StoreyHeight - FoundationEdgePiece.RoofThickness;
            bool clear = !taken && BoxClear(new Vector3(at.X, at.Y + height * .5f + .05f, at.Z), new Vector3(.68f, height * .5f - .1f, .05f), Quaternion.Euler(0, at.Yaw, 0),
                triangles.TryGetValue(triangleId, out var deck) && deck != null ? deck.transform : null, ignoreTerrain: true);
            if (triangleWallPreview == null || triangleWallPreviewHalf != half)
            {
                if (triangleWallPreview != null) UnityEngine.Object.Destroy(triangleWallPreview);
                triangleWallPreview = CreateTriangleWall(at, half, true); triangleWallPreviewHalf = half;
            }
            triangleWallPreview.transform.SetPositionAndRotation(new Vector3(at.X, at.Y, at.Z), Quaternion.Euler(0, at.Yaw, 0));
            foreach (var renderer in triangleWallPreview.GetComponentsInChildren<Renderer>()) SurvivalMaterials.Ghost(renderer, clear);
            triangleWallPreview.SetActive(true);
            foreach (var part in preview) if (part != null) part.SetActive(false);
            if (trianglePreview != null) trianglePreview.SetActive(false);
            string name = half ? "Half wall" : "Wall";
            HintValid = clear;
            Hint = clear ? "Ready - press Build to place." : taken ? "There is already a wall on that edge." : "Something is in the way of the wall.";
            if (!place) return;
            if (!clear) { show(Hint); return; }
            if (!openStore().TryPlaceTriangleWall(triangleId, index, map, half, readRules(), out var saved, out int wood, out string reason))
            { show(reason + " Wood: " + wood + "."); return; }
            var built = CreateTriangleWall(saved.Position, half, false);
            triangleWalls[saved.Id] = built;
            RecordPlaced(saved.Id);
            SurvivalFeedback.Hammer(built.transform.position + Vector3.up * 1.1f);
            triangleWallPreview.SetActive(false);
            show(name + " built. Wood left: " + wood + ".");
        }

        // Built like real stairs (eye-height pass, Nov 24): each step is a 0.2 m thick plank slab (its collider is the walkable
        // tread; the risers are the slab fronts), the flights hang on two sloping log stringers, and the landing stands on four
        // posts - open underneath instead of solid blocks. Walkable heights are unchanged (FoundationStairs.Blocks tops).
        private const float StepSlab = .2f;
        private static GameObject CreateStairs(FoundationStairs stairs, WorldPosition foundation)
        {
            var root = new GameObject("Wooden stairs");
            var blocks = stairs.Blocks(foundation).ToArray();
            float deck = foundation.Y + BaseMarkerStore.FoundationHeight;
            for (int index = 0; index < blocks.Length; index++)
            {
                var block = blocks[index];
                float top = block.Y + block.Height * .5f;
                float thickness = Mathf.Min(StepSlab, top - deck);
                var slab = new EdgePiecePart { X = block.X, Y = top - thickness * .5f, Z = block.Z, Width = block.Width, Height = thickness, Depth = block.Depth };
                CreatePart(index == FoundationStairs.FlightSteps ? "Stair landing" : "Stair step", slab, root.transform);
                // A slightly wider tread board on each step, its top 1 cm above the step (no z-fighting).
                var tread = new EdgePiecePart { X = block.X, Y = top - .005f, Z = block.Z, Width = block.Width + .03f, Height = .03f, Depth = block.Depth + .03f };
                var board = CreatePart("Stair tread", tread, root.transform, collision: false);
                SurvivalMaterials.Apply(board.GetComponent<Renderer>(), SurfaceKind.Planks);
            }
            // Landing posts at its four corners, down to the deck.
            var landing = blocks[FoundationStairs.FlightSteps];
            float landingBottom = landing.Y + landing.Height * .5f - StepSlab;
            foreach (float sx in new[] { -1f, 1f })
                foreach (float sz in new[] { -1f, 1f })
                {
                    var post = CreatePart("Stair post", new EdgePiecePart { X = landing.X + sx * (landing.Width * .5f - .07f), Z = landing.Z + sz * (landing.Depth * .5f - .07f),
                        Y = deck + (landingBottom - deck) * .5f, Width = .12f, Height = landingBottom - deck, Depth = .12f }, root.transform, collision: false);
                    SurvivalMaterials.Apply(post.GetComponent<Renderer>(), SurfaceKind.Logs);
                }
            // Two sloping stringers under the outer edges of each flight, from the deck (or landing) to the last step.
            var forward = Quaternion.Euler(0, (int)stairs.Facing * 90f, 0) * Vector3.forward;   // North = +Z, East = +X
            var right = new Vector3(forward.z, 0, -forward.x);
            foreach (var flight in new[] { blocks.Take(FoundationStairs.FlightSteps).ToArray(), blocks.Skip(FoundationStairs.FlightSteps + 1).ToArray() })
            {
                var first = flight.First(); var last = flight.Last();
                var low = new Vector3(first.X, first.Y + first.Height * .5f - StepSlab, first.Z);
                var high = new Vector3(last.X, last.Y + last.Height * .5f - StepSlab, last.Z);
                var along = (high - low); along.y = 0;
                var direction = along.normalized;
                low -= direction * (FoundationStairs.Going * .5f); low.y = Mathf.Max(deck, low.y - FoundationStairs.Rise);
                high += direction * (FoundationStairs.Going * .5f);
                float halfWidth = FoundationStairs.FlightWidth * .5f - .04f;
                foreach (float side in new[] { -1f, 1f })
                {
                    var offset = right * side * halfWidth;
                    var a = low + offset; var b = high + offset;
                    var middle = (a + b) * .5f + Vector3.down * .08f;
                    var stringer = CreatePart("Stair stringer", new EdgePiecePart { X = middle.x, Y = middle.y, Z = middle.z, Width = .07f, Height = .2f, Depth = Vector3.Distance(a, b) },
                        root.transform, collision: false);
                    stringer.transform.rotation = Quaternion.LookRotation(b - a, Vector3.up);
                    SurvivalMaterials.Apply(stringer.GetComponent<Renderer>(), SurfaceKind.Logs);
                }
            }
            return root;
        }

        // ---- Triangle foundations: a 0.3 m deck prism with log legs where the ground is lower. ----
        private static Mesh triangleMesh;
        private static Material baseMaterial;
        private static Mesh TriangleMesh
        {
            get
            {
                if (triangleMesh != null) return triangleMesh;
                float height = BaseMarkerStore.FoundationHeight, radius = TriangleFoundation.Circumradius;
                var corners = new Vector3[3];
                for (int i = 0; i < 3; i++) corners[i] = new Vector3(Mathf.Sin(i * 120f * Mathf.Deg2Rad) * radius, 0, Mathf.Cos(i * 120f * Mathf.Deg2Rad) * radius);
                var vertices = new List<Vector3>(); var normals = new List<Vector3>(); var uvs = new List<Vector2>(); var indices = new List<int>();
                void Face(Vector3[] points, Vector3 outward, Func<Vector3, Vector2> uv)
                {
                    int start = vertices.Count;
                    foreach (var point in points) { vertices.Add(point); normals.Add(outward); uvs.Add(uv(point)); }
                    for (int i = 1; i + 1 < points.Length; i++)
                    {
                        int a = start, b = start + i, c = start + i + 1;
                        if (Vector3.Dot(Vector3.Cross(points[i] - points[0], points[i + 1] - points[0]), outward) < 0) { int swap = b; b = c; c = swap; }
                        indices.Add(a); indices.Add(b); indices.Add(c);
                    }
                }
                var up = Vector3.up * height;
                Face(new[] { corners[0] + up, corners[1] + up, corners[2] + up }, Vector3.up, p => new Vector2(p.x, p.z));
                Face(new[] { corners[0], corners[1], corners[2] }, Vector3.down, p => new Vector2(p.x, p.z));
                for (int i = 0; i < 3; i++)
                {
                    var a = corners[i]; var b = corners[(i + 1) % 3];
                    var outward = ((a + b) * .5f).normalized;
                    var along = (b - a).normalized;
                    Face(new[] { a, b, b + up, a + up }, outward, p => new Vector2(Vector3.Dot(p - a, along), p.y));
                }
                triangleMesh = new Mesh { name = "Tarkov Survival triangle deck" };
                triangleMesh.SetVertices(vertices); triangleMesh.SetNormals(normals); triangleMesh.SetUVs(0, uvs); triangleMesh.SetTriangles(indices, 0);
                triangleMesh.RecalculateTangents(); triangleMesh.RecalculateBounds();
                return triangleMesh;
            }
        }

        private static GameObject CreateTriangle(WorldPosition position, bool preview)
        {
            if (baseMaterial == null)
            {
                var probe = GameObject.CreatePrimitive(PrimitiveType.Cube);
                baseMaterial = probe.GetComponent<Renderer>().sharedMaterial;
                UnityEngine.Object.Destroy(probe);
            }
            var deck = new GameObject(preview ? "Triangle foundation preview" : "Wood triangle foundation");
            deck.AddComponent<MeshFilter>().sharedMesh = TriangleMesh;
            var renderer = deck.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = baseMaterial;
            PlaceTriangle(deck, position);
            if (preview) { SurvivalMaterials.Ghost(renderer, false); return deck; }
            var collider = deck.AddComponent<MeshCollider>();
            collider.sharedMesh = TriangleMesh; collider.convex = true;
            SurvivalMaterials.Apply(renderer, SurfaceKind.Planks);
            Physics.SyncTransforms();
            foreach (var spot in TriangleSpots(position, .9f))
            {
                var start = new Vector3(spot.x, position.Y - .01f, spot.z);
                if (!Physics.Raycast(start, Vector3.down, out var ground, FoundationPlacement.MaximumLegLength + .3f, LayersMaskController.PlayerCollisionsMask, QueryTriggerInteraction.Ignore) ||
                    ground.collider.transform.IsChildOf(deck.transform)) continue;
                float gap = position.Y - ground.point.y;
                if (gap < .08f) continue;
                var leg = CreatePart("Foundation leg", new EdgePiecePart { X = start.x, Y = position.Y - gap * .5f + .02f, Z = start.z, Width = .17f, Height = gap + .06f, Depth = .17f }, deck.transform, collision: false);
                SurvivalMaterials.Apply(leg.GetComponent<Renderer>(), SurfaceKind.Logs);
            }
            return deck;
        }

        private static void PlaceTriangle(GameObject deck, WorldPosition position)
        {
            deck.transform.position = new Vector3(position.X, position.Y, position.Z);
            deck.transform.rotation = Quaternion.Euler(0, position.Yaw, 0);
        }

        // The centre and the three corners pulled in towards it (shrink 0..1).
        private static IEnumerable<Vector3> TriangleSpots(WorldPosition position, float shrink)
        {
            yield return new Vector3(position.X, position.Y, position.Z);
            foreach (var (x, z) in TriangleFoundation.Corners(position))
                yield return new Vector3(position.X + (x - position.X) * shrink, position.Y, position.Z + (z - position.Z) * shrink);
        }

        // Ground under a triangle: within the legs' reach below and not rising into the deck. Returns the longest leg.
        private static bool TriangleGround(WorldPosition position, out float longest, out string why)
        {
            longest = 0; why = null;
            foreach (var spot in TriangleSpots(position, .85f))
            {
                var top = new Vector3(spot.x, position.Y + .3f, spot.z);
                if (!Physics.Raycast(top, Vector3.down, out var ground, .3f + FoundationPlacement.MaximumLegLength, LayersMaskController.PlayerCollisionsMask, QueryTriggerInteraction.Ignore))
                { why = "The ground drops away too far here (legs reach " + FoundationPlacement.MaximumLegLength.ToString("0.#") + " m)."; return false; }
                if (ground.point.y > position.Y + .25f) { why = "The ground rises into the triangle here."; return false; }
                longest = Mathf.Max(longest, position.Y - ground.point.y);
            }
            return true;
        }

        private void PreviewTriangle(GameObject target, Vector3 point, IDictionary<GameObject, Building> foundations, bool place,
                                     Func<BaseMarkerStore> openStore, Func<Rules> readRules, Action<string> show)
        {
            foundations.TryGetValue(target, out var square);
            string triangleId = triangles.FirstOrDefault(pair => pair.Value == target).Key;
            // Aiming at a wall/doorway/window on the edge, or at something over the deck, counts as aiming at that foundation.
            if (square == null && triangleId == null && target.transform.parent != null && frames.TryGetValue(target.transform.parent.gameObject, out var edgeFrame))
                square = foundations.Values.FirstOrDefault(f => f.Id == edgeFrame.State.FoundationId);
            if (square == null && triangleId == null) square = FoundationUnder(foundations.Values, point);
            if (square == null && triangleId == null)
            {
                HidePreview(); Hint = "Aim at the edge of a foundation or triangle foundation."; HintValid = false;
                if (place) show(Hint);
                return;
            }
            var snaps = TriangleFoundation.Snaps(square == null ? Array.Empty<Building>() : new[] { square },
                triangleId == null ? Array.Empty<Building>() : new[] { triangleState[triangleId] });
            var snap = snaps.OrderBy(candidate => (new Vector2(candidate.X, candidate.Z) - new Vector2(point.x, point.z)).sqrMagnitude).First();
            bool overlapping = TriangleFoundation.Overlaps(snap, foundations.Values, triangleState.Values);
            bool grounded = TriangleGround(snap, out float legs, out string groundWhy);
            // Space above the deck (ground may rise up to 0.25 m into it, as for square foundations).
            var footprint = new Vector3(TriangleFoundation.Inradius * .75f, .6f, TriangleFoundation.Inradius * .75f);
            string roadWhy = RoadGuard.Problem(new Vector3(snap.X, snap.Y, snap.Z), TriangleFoundation.Inradius * 2f);
            bool clear = !overlapping && grounded && roadWhy == null &&
                BoxClear(new Vector3(snap.X, snap.Y + .27f + .6f, snap.Z), footprint, Quaternion.Euler(0, snap.Yaw, 0), null);
            if (trianglePreview == null) trianglePreview = CreateTriangle(snap, true);
            PlaceTriangle(trianglePreview, snap);
            SurvivalMaterials.Ghost(trianglePreview.GetComponent<Renderer>(), clear);
            trianglePreview.SetActive(true);
            foreach (var part in preview) if (part != null) part.SetActive(false);
            HintValid = clear;
            Hint = clear ? "Ready - press Build to place." + Stability.Text(Stability.Foundation(legs))
                : overlapping ? "Another foundation is in the way." : !grounded ? groundWhy : roadWhy ?? "Something is in the way of the triangle.";
            if (!place) return;
            if (!clear) { show(Hint); return; }
            if (!openStore().TryPlaceTriangle(snap, readRules(), out var saved, out int wood, out string reason))
            { show(reason + " Wood: " + wood + "."); return; }
            var deck = CreateTriangle(saved.Position, false);
            triangles[saved.Id] = deck; triangleState[saved.Id] = saved;
            RecordPlaced(saved.Id); SurvivalFeedback.Hammer(deck.transform.position + Vector3.up * .3f);
            trianglePreview.SetActive(false);
            show("Triangle foundation built. Wood left: " + wood + ".");
        }

        private void PreviewStairs(Player player, Building support, bool place, Func<BaseMarkerStore> openStore, Func<Rules> readRules,
                                   string map, Action<string> show)
        {
            if (support == null)
            {
                HidePreview(); Hint = "Aim at a foundation without a roof (it becomes the stairwell)."; HintValid = false;
                if (place) show(Hint);
                return;
            }
            var camera = RaidAim.CameraFor(player);
            var look = camera != null ? camera.transform.forward : player.gameObject.transform.forward;
            var facing = (FoundationEdge)(((int)FoundationEdgePiece.ClosestEdge(look.x, look.z) + Rotation) % 4);
            var stairs = new FoundationStairs { FoundationId = support.Id, Facing = facing };
            var blocks = stairs.Blocks(support.Position).ToArray();
            bool roofed = roofs.ContainsKey(support.Id);
            bool taken = stairsState.Values.Any(existing => existing.FoundationId == support.Id);
            bool clear = !roofed && !taken && blocks.All(block => PartClear(block, null));
            DrawPreview(blocks, clear, roofed ? "Stairs need a foundation without a roof (the stairwell)." : taken ? "This foundation already has stairs." : "Something is in the way of the stairs.", 100);
            if (clear) Hint = "Ready - press Build. Stairs climb " + facing.ToString().ToLowerInvariant() + " first; " + RotateKeyName + " turns them." + Stability.Text(100);
            if (!place) return;
            if (!clear) { show(Hint); return; }
            if (!openStore().TryPlaceStairs(support.Id, facing, map, readRules(), out var saved, out int wood, out string reason))
            { show(reason + " Wood: " + wood + "."); return; }
            stairsPieces[saved.Id] = CreateStairs(saved, support.Position); stairsState[saved.Id] = saved; stairwells[saved.Id] = support.Position;
            RefreshStairwellDoorways();
            RecordPlaced("stairs:" + saved.Id); SurvivalFeedback.Hammer(new Vector3(support.Position.X, support.Position.Y + 1f, support.Position.Z));
            Physics.SyncTransforms();
            HidePreview();
            show("Stairs built. Wood left: " + wood + ".");
        }

        public void LoadFloors(IReadOnlyList<Building> saved)
        {
            foreach (var floor in saved)
                floors.Add(floor.Id, CreatePart("Wooden floor", SupportedFloor.Bounds(floor.Position), null));
        }

        public void LoadRamps(IReadOnlyList<Building> foundations, IReadOnlyList<RoofRamp> saved)
        {
            var byId = foundations.ToDictionary(piece => piece.Id, StringComparer.Ordinal);
            foreach (var ramp in saved)
            {
                var bounds = RampBounds(ramp, byId[ramp.FoundationId].Position, out var rotation);
                var part = CreatePart("Wooden ramp", bounds, null);
                part.transform.rotation = rotation;
                ramps.Add(ramp.FoundationId, part);
            }
        }

        // Once a second: every built piece's solid colliders get their ballistic shadow (BaseBallistics) - pieces built,
        // loaded or rebuilt (doors, gates) since the last pass. Previews are not in these collections.
        private float nextShadowPass;
        private readonly HashSet<int> shadowed = new HashSet<int>();
        public void MaintainShadows(IEnumerable<GameObject> foundationPieces)
        {
            if (Time.realtimeSinceStartup < nextShadowPass) return;
            nextShadowPass = Time.realtimeSinceStartup + 1f;
            var roots = frames.Keys.Concat(roofs.Values).Concat(upperRoofs.Values).Concat(ramps.Values).Concat(floors.Values)
                .Concat(stairsPieces.Values).Concat(triangles.Values).Concat(triangleWalls.Values).Concat(triangleRoofs.Values)
                .Concat(stepPieces.Values).Concat(deployables.Values).Concat(pitchedRoofs.Values).Concat(cornerPosts.Values).Concat(foundationPieces);
            foreach (var root in roots)
            {
                if (root == null || !root.activeInHierarchy) continue;
                foreach (var collider in root.GetComponentsInChildren<Collider>(false))
                {
                    if (collider == null || !collider.enabled || collider.isTrigger || BaseBallistics.IsShadow(collider) || collider.gameObject.layer != 0) continue;
                    if (!shadowed.Add(collider.GetInstanceID())) continue;
                    BaseBallistics.AddShadow(collider.gameObject);
                    if (collider.gameObject.name == "Target board") TargetPractice.Watch(collider.gameObject);
                }
            }
            MaintainCarvers();
        }

        // Upright ground-storey pieces keep bots off them (BaseBallistics.MaintainCarver): walls, doorway posts, window
        // walls, closed doors, triangle walls, high walls, gates (closed leaves), barricades and pillars. Upper-storey
        // pieces stand above any NavMesh; furniture indoors is left alone.
        private void MaintainCarvers()
        {
            foreach (var frame in frames.Values)
            {
                if (frame.State.Level != 0 || frame.Root == null || !frame.Root.activeInHierarchy) continue;
                foreach (Transform part in frame.Root.transform)
                    BaseBallistics.MaintainCarver(part.gameObject, frame.State.Position.Y, frame.Door == null || part.gameObject != frame.Door || !frame.State.IsOpen);
            }
            foreach (var wall in triangleWalls.Values)
                if (wall != null && wall.activeInHierarchy) CarveStanding(wall, false);
            foreach (var item in deployables.Values)
            {
                if (item == null || !item.activeInHierarchy) continue;
                string kind = item.name.Replace("Survival deployable ", "");
                if (kind == "palisade" || kind == "palisade-gate" || kind == "barricade" || kind == "pillar") CarveStanding(item, kind == "palisade-gate");
            }
        }

        private static void CarveStanding(GameObject root, bool gate)
        {
            float baseY = float.MaxValue; Vector3 postA = default, postB = default; int posts = 0;
            foreach (Transform part in root.transform)
            {
                var collider = part.GetComponent<BoxCollider>();
                if (collider == null || !collider.enabled) continue;
                baseY = Mathf.Min(baseY, collider.bounds.min.y);
                if (gate && part.name == "Gate post") { if (posts++ == 0) postA = part.position; else postB = part.position; }
            }
            if (baseY == float.MaxValue) return;
            // Palisade logs and gate posts reach down to the ground on a slope: each part carves from its own foot; beams
            // and braces high above the lowest foot do not.
            foreach (Transform part in root.transform)
            {
                bool blocking = true;
                if (gate && posts >= 2 && part.name.StartsWith("Gate leaf", StringComparison.Ordinal))
                {
                    // A closed leaf hangs between the posts; an open one stands out from that line.
                    var line = postB - postA; line.y = 0; var to = part.position - postA; to.y = 0;
                    blocking = line.sqrMagnitude < .01f || Vector3.Cross(line.normalized, to).magnitude < .35f;
                }
                var collider = part.GetComponent<BoxCollider>();
                float foot = collider != null && collider.enabled && collider.bounds.min.y - baseY < 1.6f ? collider.bounds.min.y : baseY;
                BaseBallistics.MaintainCarver(part.gameObject, foot, blocking);
            }
        }

        public void Update(Player player, IDictionary<GameObject, Building> foundations, Func<BaseMarkerStore> openStore,
                           Func<Rules> readRules, string map, bool place, bool toggle, Action<string> show)
        {
            fittingRecipe = null;
            if (!toggle && (!PreviewEnabled || (!place && Time.realtimeSinceStartup < nextPreview)))
                return;
            nextPreview = Time.realtimeSinceStartup + .1f;
            var camera = RaidAim.CameraFor(player);
            if (camera == null || !RaidAim.TryHit(RaidAim.CenterRay(camera), player, FoundationPlacement.Range, out var hit))
            {
                HidePreview();
                // Nothing within reach: the same words the piece's own preview uses (yard pieces and lights go on the ground or a wall).
                if (PreviewEnabled)
                {
                    Hint = previewPiece == PreviewPiece.Demolish ? "Aim at a piece you built."
                        : previewPiece == PreviewPiece.Deploy && DeployKind != null ? (Deployable.WallMounted(DeployKind) ? "Aim at a wall." : "Aim at the ground, a floor or a foundation.")
                        : "Aim at your foundation.";
                    HintValid = false;
                }
                return;
            }

            var target = hit.collider.gameObject;
            PlacedDoorway frame = null;
            var parent = target.transform.parent;
            if (parent != null)
                frames.TryGetValue(parent.gameObject, out frame);
            if (toggle && hit.distance <= 3.5f && target.name.StartsWith("Gate leaf", StringComparison.Ordinal) && parent != null)
            {
                string gateId = deployables.FirstOrDefault(pair => pair.Value == parent.gameObject).Key;
                if (gateId != null && parent.GetComponent<GateSwing>() != null) return;   // still swinging
                if (gateId != null)
                {
                    var gate = openStore().LoadDeployables(map).SingleOrDefault(d => d.Id == gateId);
                    bool open = gate?.Name != "open";
                    if (gate != null && openStore().TrySetGateOpen(gateId, map, open))
                    {
                        gate.Name = open ? "open" : null;
                        // The leaves swing on their posts (0.5 s), then the gate is rebuilt in its saved state.
                        var oldRoot = parent.gameObject;
                        var front = Quaternion.Euler(0, gate.Position.Yaw, 0) * Vector3.forward;
                        var centre = new Vector3(gate.Position.X, gate.Position.Y, gate.Position.Z);
                        GateSwing.Begin(oldRoot, open, front, centre, () =>
                        {
                            if (oldRoot != null) UnityEngine.Object.Destroy(oldRoot);
                            deployables[gateId] = CreateDeployable(gate);
                            Physics.SyncTransforms();
                            if (open) player?.MovementContext?.ObstacleCollisionFacade?.Reset();
                        });
                        SurvivalFeedback.Door(deployables[gateId].transform.position + new Vector3(gate.Position.X, gate.Position.Y + 1.3f, gate.Position.Z) - deployables[gateId].transform.position, open);
                        GatesToggled++;
                        Physics.SyncTransforms();
                        if (open) player.MovementContext?.ObstacleCollisionFacade?.Reset();
                    }
                    return;
                }
            }
            if (toggle && frame?.State.DoorId != null && hit.distance <= 3f)
            {
                bool open = !frame.State.IsOpen;
                bool previousInward = frame.State.OpenInward;
                if (open && !frame.State.IsWindow)
                {
                    // Doors swing away from the player (into the building from outside, out from inside); if that way is
                    // blocked, the other way.
                    var outward = Quaternion.Euler(0, frame.State.Position.Yaw, 0) * Vector3.forward;
                    var doorway = new Vector3(frame.State.Position.X, frame.State.Position.Y, frame.State.Position.Z);
                    bool outside = Vector3.Dot(player.Position - doorway, outward) > 0;
                    frame.State.OpenInward = outside;
                    if (!SwingClear(frame)) frame.State.OpenInward = !outside;
                }
                if (!SwingClear(frame) || !openStore().TrySetDoorOpen(frame.State.DoorId, map, open, open && !frame.State.IsWindow ? frame.State.OpenInward : (bool?)null))
                {
                    frame.State.OpenInward = previousInward;
                    show(frame.State.IsWindow ? "The shutter can't swing here - something is in the way." : "The door can't swing here - something is in the way.");
                    return;
                }
                frame.State.IsOpen = open;
                DoorSwing.Begin(frame.Door, frame.State, open, final => SetBounds(frame.Door, final));
                SurvivalFeedback.Door(frame.Door.transform.position, open);
                // Tarkov queries physics during movement without relying on Unity's
                // automatic transform sync. Publish the new static collider pose now.
                Physics.SyncTransforms();
                // Tarkov latches movement after pushing against a blocked direction.
                // Opening this obstacle must refresh that latch for its user, while
                // leaving the character controller's physical collision checks intact.
                if (open)
                    player.MovementContext?.ObstacleCollisionFacade?.Reset();
            }
            if (!PreviewEnabled)
                return;

            if (previewPiece == PreviewPiece.Deploy)
            {
                PreviewDeploy(player, hit, foundations, place, openStore, readRules, map, show);
                return;
            }
            if (previewPiece == PreviewPiece.PitchedRoof)
            {
                PreviewPitched(target, foundations, place, openStore, readRules, map, show);
                return;
            }
            if (previewPiece == PreviewPiece.Triangle)
            {
                PreviewTriangle(target, hit.point, foundations, place, openStore, readRules, show);
                return;
            }
            if (previewPiece == PreviewPiece.Stairs)
            {
                foundations.TryGetValue(target, out var well);
                if (well == null)
                {
                    string stairsId = stairsPieces.FirstOrDefault(pair => parent != null && pair.Value == parent.gameObject).Key;
                    if (stairsId != null) well = foundations.Values.FirstOrDefault(piece => piece.Id == stairsState[stairsId].FoundationId);
                }
                PreviewStairs(player, well, place, openStore, readRules, map, show);
                return;
            }
            if (previewPiece == PreviewPiece.Demolish)
            {
                PreviewDemolish(target, frame, foundations, place, openStore, readRules, map, show);
                return;
            }

            if (previewPiece == PreviewPiece.Floor)
            {
                foundations.TryGetValue(target, out var anchor);
                PreviewFloor(anchor, hit.point, foundations.Values.ToArray(), place, openStore, readRules, show);
                return;
            }

            if (previewPiece == PreviewPiece.Roof || previewPiece == PreviewPiece.Ramp)
            {
                foundations.TryGetValue(target, out var roofSupport);
                if (roofSupport == null && frame != null)
                    roofSupport = foundations.Values.FirstOrDefault(piece => piece.Id == frame.State.FoundationId);
                if (roofSupport == null && previewPiece == PreviewPiece.Ramp)
                    roofSupport = foundations.Values.FirstOrDefault(piece =>
                        roofs.TryGetValue(piece.Id, out var savedRoof) && savedRoof == target);
                int roofLevel = frame != null && frame.State.Level == 1 ? 1 : 0;
                // Aiming at something standing low on a deck (a rug, furniture, a storage box) counts as aiming at that
                // foundation, as it already does for walls - a furnished room could not be aimed at for its roof.
                if (previewPiece == PreviewPiece.Roof && roofSupport == null)
                    roofSupport = FoundationUnder(foundations.Values, hit.point);
                if (previewPiece == PreviewPiece.Roof && roofSupport == null)
                {
                    string triangleId = triangles.FirstOrDefault(pair => pair.Value == target).Key ??
                        triangleRoofs.FirstOrDefault(pair => pair.Value == target).Key ?? TriangleBelow(hit.point);
                    if (triangleId != null) { PreviewTriangleRoof(triangleId, place, openStore, readRules, map, show); return; }
                    // Aiming at a finished roof: the next storey's roof over upper walls.
                    string owner = roofs.FirstOrDefault(pair => pair.Value == target).Key;
                    if (owner != null) { roofSupport = foundations.Values.FirstOrDefault(piece => piece.Id == owner); roofLevel = 1; }
                }
                if (previewPiece == PreviewPiece.Roof)
                    PreviewRoof(roofSupport, roofLevel, place, openStore, readRules, map, show);
                else
                    PreviewRamp(player, roofSupport, hit.point, place, openStore, readRules, map, show);
                return;
            }

            if (previewPiece == PreviewPiece.Steps)
            {
                if (!foundations.TryGetValue(target, out var stepSupport)) stepSupport = FoundationUnder(foundations.Values, hit.point);
                // Aiming at the edge itself, a wall on it or the ground just outside also counts (within 0.6 m of the edge).
                if (stepSupport == null && frame != null) stepSupport = foundations.Values.FirstOrDefault(f => f.Id == frame.State.FoundationId);
                if (stepSupport == null)
                    stepSupport = foundations.Values.Where(f => Mathf.Abs(hit.point.x - f.Position.X) <= BaseMarkerStore.FoundationWidth * .5f + .6f &&
                            Mathf.Abs(hit.point.z - f.Position.Z) <= BaseMarkerStore.FoundationWidth * .5f + .6f &&
                            hit.point.y > f.Position.Y - 2f && hit.point.y < f.Position.Y + 2.6f)
                        .OrderBy(f => (new Vector2(f.Position.X, f.Position.Z) - new Vector2(hit.point.x, hit.point.z)).sqrMagnitude).FirstOrDefault();
                PreviewSteps(stepSupport, hit.point, place, openStore, readRules, map, show);
                return;
            }
            if (previewPiece == PreviewPiece.Reinforce)
            {
                if (frame == null || !frame.State.IsWall || frame.State.IsHalf)
                {
                    HidePreview(); Hint = "Aim at a full wall to reinforce it."; HintValid = false;
                    if (place) show(Hint);
                    return;
                }
                var braces = frame.State.BraceParts().ToArray();
                bool plain = !frame.State.IsReinforced;
                DrawPreview(braces, plain, "This wall is already reinforced.");
                if (plain) Hint = "Ready - press Build. Log braces: bullets stop at this wall.";
                if (!place) return;
                if (!plain) { show(Hint); return; }
                if (!openStore().TryReinforce(frame.State.Id, map, readRules(), out var bracedWall, out int braceWood, out string braceWhy))
                { show(braceWhy + " Wood: " + braceWood + "."); return; }
                frame.State.IsReinforced = true;
                AddBraces(frame.Root, frame.State);
                BaseBallistics.Harden(frame.Root);
                SurvivalFeedback.Hammer(frame.Root.transform.position + Vector3.up * 1.2f);
                Physics.SyncTransforms();
                HidePreview();
                show("Wall reinforced. Wood left: " + braceWood + ".");
                return;
            }
            if (previewPiece == PreviewPiece.Bars)
            {
                if (frame == null || !frame.State.IsWindow || frame.State.IsHatch)
                {
                    HidePreview(); Hint = "Aim at an empty window frame for the bars."; HintValid = false;
                    if (place) show(Hint);
                    return;
                }
                var bars = frame.State.BarParts().ToArray();
                bool free = frame.State.DoorId == null && !frame.State.HasBars;
                DrawPreview(bars, free, frame.State.HasBars ? "This window already has bars." : "This window has a shutter. Remove it first.");
                if (!place) return;
                if (!free) { show(Hint); return; }
                if (!openStore().TryFitBars(frame.State.Id, map, readRules(), out var barredWindow, out int barWood, out string barWhy))
                { show(barWhy + " Wood: " + barWood + "."); return; }
                frame.State.HasBars = true;
                AddBars(frame.Root, frame.State);
                RecordPlaced("bars:" + frame.State.Id);
                SurvivalFeedback.Hammer(frame.Root.transform.position + Vector3.up * 1.4f);
                HidePreview();
                show("Window bars fitted. Wood left: " + barWood + ".");
                return;
            }
            bool half = previewPiece == PreviewPiece.HalfWall, hatch = previewPiece == PreviewPiece.Hatch;
            bool wall = previewPiece == PreviewPiece.Wall || half, window = previewPiece == PreviewPiece.Window || hatch;
            // Doorway mode fits doors into empty doorways; Window mode fits shutters into empty window frames.
            if (!wall && frame != null && !frame.State.IsWall && frame.State.DoorId == null && frame.State.IsWindow == window && (!hatch || frame.State.IsHatch))
            {
                fittingRecipe = window ? "shutter" : "door";
                var leaf = frame.State.DoorPart(false);
                bool clear = PartClear(leaf, frame.Root.transform, true);
                DrawPreview(new[] { leaf }, clear, window ? "The window is obstructed." : "The doorway is obstructed.");
                if (place)
                {
                    if (!clear)
                        show("The doorway is obstructed.");
                    else
                        FitDoor(frame, leaf, openStore(), readRules(), map, show);
                }
                return;
            }

            if (wall && !hatch)
            {
                string triangleId = triangles.FirstOrDefault(pair => pair.Value == target ||
                    (target != null && target.transform.IsChildOf(pair.Value.transform))).Key ?? TriangleUnder(hit.point);
                if (triangleId != null) { PreviewTriangleWall(triangleId, hit.point, half, place, openStore, readRules, map, show); return; }
            }
            if (triangleWallPreview != null) triangleWallPreview.SetActive(false);
            int level = 0;
            if (!foundations.TryGetValue(target, out var support))
                // Aiming at something standing low on a foundation (bedroll, storage box, furniture) counts as aiming at
                // that foundation - otherwise furnishing first made the deck impossible to aim at for walls.
                support = FoundationUnder(foundations.Values, hit.point);
            if (support == null)
            {
                // Aiming at a finished roof: build the second storey on top of it.
                string owner = roofs.FirstOrDefault(pair => pair.Value == target).Key;
                if (owner != null) { support = foundations.Values.FirstOrDefault(piece => piece.Id == owner); level = 1; }
            }
            if (support == null)
            {
                HidePreview();
                Hint = wall ? "Aim at a foundation edge for the wall." : window ? "Aim at a foundation edge or an empty window frame." : "Aim at a foundation edge or an empty doorway."; HintValid = false;
                if (place)
                    show(Hint);
                return;
            }
            var edge = ClosestEdge(support.Position, hit.point);
            var candidate = new FoundationEdgePiece { FoundationId = support.Id, Edge = edge,
                Position = FoundationEdgePiece.OnEdge(support.Position, edge, level), IsWall = wall, IsWindow = window, Level = level, IsHalf = half, IsHatch = hatch };
            var parts = candidate.StructureParts().ToArray();
            bool clearFrame = parts.All(part => PartClear(part, target.transform, true));
            DrawPreview(parts, clearFrame, (half ? "Half wall" : hatch ? "Hatch wall" : wall ? "Wall" : window ? "Window frame" : "Doorway") + " needs a clear foundation edge.", Stability.Level(level));
            if (!place)
                return;
            string pieceName = half ? "Half wall" : hatch ? "Hatch wall" : wall ? "Wall" : window ? "Window frame" : "Doorway";
            if (!clearFrame)
            {
                show($"{pieceName} needs a clear foundation edge.");
                return;
            }
            var staged = CreateFrame(candidate);
            try
            {
                if (!openStore().TryPlaceEdgePiece(support.Id, edge, map, half ? "halfwall" : hatch ? "hatch" : wall ? "wall" : window ? "window" : "doorway", level, readRules(), out var saved, out int wood))
                {
                    show($"{pieceName} could not be built here. Wood: {wood}.");
                    return;
                }
                AddFrame(saved, staged);
                RecordPlaced(saved.Id);
                RebuildCornerPosts();
                SurvivalFeedback.Hammer(staged.transform.position + Vector3.up * 1.1f);
                staged = null;
                RefreshStairwellDoorways();
                show($"{pieceName} built. Wood left: {wood}.");
            }
            finally
            {
                if (staged != null)
                    UnityEngine.Object.Destroy(staged);
            }
        }

        private void PreviewFloor(Building anchor, Vector3 target, IReadOnlyList<Building> foundations, bool place,
                                  Func<BaseMarkerStore> openStore, Func<Rules> readRules, Action<string> show)
        {
            if (anchor == null)
            {
                HidePreview();
                if (place) show("Aim at a foundation edge beside a one-tile gap between opposing foundations.");
                return;
            }
            var position = FoundationEdgePiece.AdjacentFoundation(anchor.Position, ClosestEdge(anchor.Position, target));
            var bounds = SupportedFloor.Bounds(position);
            bool supported = SupportedFloor.HasSupport(position, foundations);
            bool clear = supported && PartClear(bounds, null);
            DrawPreview(new[] { bounds }, clear, supported ? "Something is in the way of the floor." : "A floor needs level foundations on two opposite sides.", Stability.Floor);
            if (!place) return;
            if (!clear)
            {
                show("The floor needs two opposite, level foundations and clear space between them.");
                return;
            }
            var staged = CreatePart("Wooden floor", bounds, null, active: false);
            try
            {
                if (!openStore().TryPlaceFloor(position, readRules(), out var saved, out int wood))
                {
                    show($"The floor could not be built here. Wood: {wood}.");
                    return;
                }
                floors.Add(saved.Id, staged); RecordPlaced(saved.Id); SurvivalFeedback.Hammer(staged.transform.position);
                staged.SetActive(true);
                Physics.SyncTransforms();
                staged = null;
                show($"Floor built. Wood left: {wood}.");
            }
            finally
            {
                if (staged != null) UnityEngine.Object.Destroy(staged);
            }
        }

        private List<WorldPosition> triWallCache; private float nextTriWallRead;
        // Where the built log pillars stand (their feet), read from the pieces in the world.
        private List<WorldPosition> StandingPillars(string map)
        {
            var feet = new List<WorldPosition>();
            foreach (var item in deployables.Values)
            {
                if (item == null || item.name != "Survival deployable pillar") continue;
                foreach (Transform part in item.transform)
                {
                    var box = part.GetComponent<BoxCollider>();
                    if (box == null || !box.enabled) continue;
                    var bounds = box.bounds;
                    feet.Add(new WorldPosition { Map = map, X = bounds.center.x, Y = bounds.min.y, Z = bounds.center.z });
                    break;
                }
            }
            return feet;
        }

        private void PreviewRoof(Building support, int level, bool place, Func<BaseMarkerStore> openStore,
                                 Func<Rules> readRules, string map, Action<string> show)
        {
            if (support == null)
            {
                HidePreview();
                if (place)
                    show("Aim at a foundation or one of its walls.");
                return;
            }
            var part = FoundationEdgePiece.RoofBounds(support.Position, level);
            bool exists = (level == 0 ? roofs : upperRoofs).ContainsKey(support.Id);
            if (triWallCache == null || Time.realtimeSinceStartup >= nextTriWallRead)
            {
                nextTriWallRead = Time.realtimeSinceStartup + 1f;
                try { triWallCache = openStore().LoadTriangleWalls(map).Where(wall => wall.Kind == "tri-wall").Select(wall => wall.Position).ToList(); } catch { triWallCache = new List<WorldPosition>(); }
            }
            bool held = FoundationEdgePiece.CanSupportRoof(support.Position, frames.Values.Select(frame => frame.State), level, StandingPillars(map), triWallCache);
            bool clear = !exists && held && PartClear(part, null, false, RoofTrim);
            DrawPreview(new[] { part }, clear, exists ? "There is already a roof here." : !held ? "A roof needs walls, doorways or corner pillars on two opposite sides." : "Something is in the way above the foundation.", Stability.Level(level));
            if (!place)
                return;
            if (!clear)
            {
                show("The roof needs walls, doorways or corner pillars on two opposite sides, and clear space above the foundation.");
                return;
            }
            var staged = CreatePart("Wooden roof", part, null, active: false);
            try
            {
                int wood;
                if (level == 0 ? !openStore().TryPlaceRoof(support.Id, map, readRules(), out wood) : !openStore().TryPlaceUpperRoof(support.Id, map, readRules(), out wood))
                {
                    show($"The roof could not be built here. Wood: {wood}.");
                    return;
                }
                SurvivalFeedback.Hammer(staged.transform.position);
                if (level == 0) { roofs.Add(support.Id, staged); RecordPlaced("roof:" + support.Id); }
                else { upperRoofs.Add(support.Id, staged); RecordPlaced("upper-roof:" + support.Id); }
                staged.SetActive(true);
                staged = null;
                show($"Roof built. Wood left: {wood}.");
            }
            finally
            {
                if (staged != null)
                    UnityEngine.Object.Destroy(staged);
            }
        }

        private void PreviewRamp(Player player, Building support, Vector3 target, bool place,
                                 Func<BaseMarkerStore> openStore, Func<Rules> readRules, string map, Action<string> show)
        {
            if (support == null || !roofs.TryGetValue(support.Id, out var roof))
            {
                HidePreview();
                if (place)
                    show("Aim at an open edge of a foundation with a roof.");
                return;
            }
            var edge = ClosestEdge(support.Position, target);
            var ramp = new RoofRamp { FoundationId = support.Id, Edge = edge, BottomY = support.Position.Y + RoofRamp.FootClearance };
            bool supported = TryRampFoot(player, support.Position, ramp);
            var bounds = RampBounds(ramp, support.Position, out var rotation);
            var center = new Vector3(bounds.X, bounds.Y, bounds.Z);
            var half = new Vector3(bounds.Width, bounds.Height, bounds.Depth) * .5f - Vector3.one * .012f;
            var attachment = FoundationEdgePiece.OnEdge(support.Position, edge);
            bool landingClosed = frames.Values.Any(frame => frame.State.FoundationId == support.Id && frame.State.Edge == edge &&
                frame.State.Level == 1 && (frame.State.IsWall || frame.State.IsWindow));
            bool clear = supported && !landingClosed && !ramps.ContainsKey(support.Id) &&
                !frames.Values.Any(frame => frame.State.Occupies(attachment)) &&
                BoxClear(center, half, rotation, roof.transform);
            DrawPreview(new[] { bounds }, clear, ramps.ContainsKey(support.Id) ? "This roof already has a ramp." : landingClosed ? "An upper wall or window closes that roof edge." : !supported ? "The ramp needs level ground at its foot." : "The ramp needs clear space.", 100);
            preview[0].transform.rotation = rotation;
            if (!place)
                return;
            if (!clear)
            {
                show("The ramp needs level footing and clear space.");
                return;
            }
            var staged = CreatePart("Wooden ramp", bounds, null, active: false);
            staged.transform.rotation = rotation;
            try
            {
                if (!openStore().TryPlaceRoofRamp(ramp, map, readRules(), out int wood))
                {
                    show($"That roof edge already has a ramp, or you need more wood. Wood: {wood}.");
                    return;
                }
                ramps.Add(support.Id, staged); RecordPlaced("ramp:" + support.Id); SurvivalFeedback.Hammer(staged.transform.position);
                staged.SetActive(true);
                staged = null;
                show($"Ramp built. Wood left: {wood}.");
            }
            finally
            {
                if (staged != null)
                    UnityEngine.Object.Destroy(staged);
            }
        }

        private static bool TryRampFoot(Player player, WorldPosition foundation, RoofRamp ramp)
        {
            var bottom = ramp.Bottom(foundation);
            var center = new Vector3(bottom.X, foundation.Y + .38f, bottom.Z);
            var across = Quaternion.Euler(0, bottom.Yaw, 0) * Vector3.right * (RoofRamp.Width * .46f);
            float low = float.PositiveInfinity;
            float high = float.NegativeInfinity;
            for (int index = -1; index <= 1; index++)
            {
                if (!RaidAim.TryHit(new Ray(center + across * index, Vector3.down), player, .8f, out var hit) ||
                    hit.normal.y < .75f || hit.collider.attachedRigidbody != null)
                    return false;
                low = Mathf.Min(low, hit.point.y);
                high = Mathf.Max(high, hit.point.y);
            }
            ramp.BottomY = high + RoofRamp.FootClearance;
            return high - low <= .12f && ramp.CanReach(foundation);
        }

        private static EdgePiecePart RampBounds(RoofRamp ramp, WorldPosition foundation, out Quaternion rotation)
        {
            var top = ramp.Top(foundation);
            var bottom = ramp.Bottom(foundation);
            var high = new Vector3(top.X, top.Y, top.Z);
            var low = new Vector3(bottom.X, bottom.Y, bottom.Z);
            rotation = Quaternion.LookRotation(high - low, Vector3.up);
            var center = (low + high) * .5f - rotation * Vector3.up * (RoofRamp.Thickness * .5f);
            return new EdgePiecePart { X = center.x, Y = center.y, Z = center.z, Width = RoofRamp.Width,
                Height = RoofRamp.Thickness, Depth = Vector3.Distance(low, high) };
        }

        private static void FitDoor(PlacedDoorway frame, EdgePiecePart leaf, BaseMarkerStore store,
                                    Rules rules, string map, Action<string> show)
        {
            var staged = CreatePart("Wooden door", leaf, frame.Root.transform, active: false);
            try
            {
                if (!store.TryFitDoor(frame.State.Id, map, rules, out var saved, out int wood))
                {
                    show((frame.State.IsWindow ? "The shutter" : "The door") + $" can't be fitted. Wood: {wood}.");
                    return;
                }
                saved.IntoStairwell = frame.State.IntoStairwell;
                frame.State = saved;
                RecordPlaced("door:" + saved.Id);
                SurvivalFeedback.Hammer(staged.transform.position);
                frame.Door = staged;
                frame.Door.SetActive(true);
                staged = null;
                show((frame.State.IsWindow ? "Shutter" : "Door") + $" fitted. Wood left: {wood}.");
            }
            finally
            {
                if (staged != null)
                    UnityEngine.Object.Destroy(staged);
            }
        }

        // Smooth door/shutter swing (0.4 s) about the hinge; the saved state and final collider are set at the end.
        internal sealed class GateSwing : MonoBehaviour
        {
            private readonly List<(Transform Leaf, Vector3 Hinge, float Angle)> leaves = new List<(Transform, Vector3, float)>();
            private float started, turned; private Action done;
            internal static int Swings;   // QA
            internal static void Begin(GameObject root, bool open, Vector3 front, Vector3 centre, Action done)
            {
                var swing = root.AddComponent<GateSwing>();
                swing.done = done; swing.started = Time.time; Swings++;
                var posts = root.GetComponentsInChildren<Transform>().Where(t => t.name == "Gate post").Select(t => t.position).ToList();
                foreach (var leaf in root.GetComponentsInChildren<Transform>().Where(t => t.name.StartsWith("Gate leaf", StringComparison.Ordinal)))
                {
                    var renderer = leaf.GetComponent<Renderer>(); if (renderer == null || posts.Count == 0) continue;
                    var post = posts.OrderBy(p => (new Vector2(p.x, p.z) - new Vector2(leaf.position.x, leaf.position.z)).sqrMagnitude).First();
                    var hinge = renderer.bounds.ClosestPoint(new Vector3(post.x, leaf.position.y, post.z));
                    var far = leaf.position - hinge; far.y = 0;
                    var goal = open ? front : centre - hinge; goal.y = 0;
                    float sign = Mathf.Sign(Vector3.Cross(far, goal).y);
                    swing.leaves.Add((leaf, hinge, sign * 90f));
                }
                // Rails and the cover batten ride on their leaf: same hinge, same turn (found on their own they would pick
                // a hinge from their own outline, and the batten at the middle would spin on the spot).
                for (int index = 0; index < swing.leaves.Count; index++)
                {
                    var (part, _, _) = swing.leaves[index];
                    if (!part.name.EndsWith(" rail", StringComparison.Ordinal)) continue;
                    string owner = part.name.Substring(0, part.name.Length - 5);
                    foreach (var (leaf, hinge, angle) in swing.leaves)
                        if (leaf.name == owner) { swing.leaves[index] = (part, hinge, angle); break; }
                }
            }
            private void Update()
            {
                float t = Mathf.Clamp01((Time.time - started) / .5f), target = Mathf.SmoothStep(0, 1, t);
                float step = target - turned; turned = target;
                foreach (var (leaf, hinge, angle) in leaves) if (leaf != null) leaf.RotateAround(hinge, Vector3.up, angle * step);
                if (t >= 1f) { enabled = false; var callback = done; done = null; callback?.Invoke(); }
            }
        }

        internal sealed class DoorSwing : MonoBehaviour
        {
            private Vector3 hinge, sideways, outward, closedScale; private float hingeOffset, from, to, started, baseYaw; private EdgePiecePart final; private Action<EdgePiecePart> done;
            internal static int Swings;   // QA counter
            internal static void Begin(GameObject door, FoundationEdgePiece state, bool open, Action<EdgePiecePart> done)
            {
                var swing = door.GetComponent<DoorSwing>() ?? door.AddComponent<DoorSwing>();
                if (swing.enabled && swing.done != null) swing.Finish();
                var closed = state.DoorPart(false); var opened = state.DoorPart(true);
                var closedCenter = new Vector3(closed.X, closed.Y, closed.Z); var openCenter = new Vector3(opened.X, opened.Y, opened.Z);
                swing.sideways = Quaternion.Euler(0, state.Position.Yaw, 0) * Vector3.right;
                swing.hingeOffset = Vector3.Dot(openCenter - closedCenter, swing.sideways);
                swing.hinge = closedCenter + swing.sideways * swing.hingeOffset;
                swing.outward = openCenter - swing.hinge;
                swing.closedScale = new Vector3(closed.Width, closed.Height, closed.Depth);
                swing.baseYaw = Yaw(closedCenter - swing.hinge);
                swing.from = open ? 0f : 90f; swing.to = open ? 90f : 0f; swing.started = Time.time;
                swing.final = open ? opened : closed; swing.done = done; swing.enabled = true;
                Swings++;
                swing.Apply(swing.from);
            }
            private static float Yaw(Vector3 along) => Mathf.Atan2(-along.z, along.x) * Mathf.Rad2Deg;
            private void Apply(float degrees)
            {
                float radians = degrees * Mathf.Deg2Rad;
                var center = hinge - sideways * (hingeOffset * Mathf.Cos(radians)) + outward * Mathf.Sin(radians);
                transform.position = center;
                transform.rotation = Quaternion.Euler(0, Yaw(center - hinge) - baseYaw, 0);
                if (transform.localScale != closedScale) { transform.localScale = closedScale; SurvivalMaterials.Refit(GetComponent<Renderer>()); }
            }
            private void Update()
            {
                float t = Mathf.Clamp01((Time.time - started) / .4f);
                if (t >= 1f) { Finish(); return; }
                Apply(Mathf.Lerp(from, to, Mathf.SmoothStep(0, 1, t)));
            }
            private void Finish()
            {
                var callback = done; done = null; enabled = false;
                transform.rotation = Quaternion.identity;
                callback?.Invoke(final);
                Physics.SyncTransforms();
            }
        }

        internal static string LastSwingBlocker;   // QA: what stopped the last refused swing
        private static bool SwingClear(PlacedDoorway frame)
        {
            var state = frame.State;
            var closed = state.DoorPart(false);
            var open = state.DoorPart(true);
            var closedCenter = new Vector3(closed.X, closed.Y, closed.Z);
            var openCenter = new Vector3(open.X, open.Y, open.Z);
            var heading = Quaternion.Euler(0, state.Position.Yaw, 0);
            float width = Mathf.Max(closed.Width, closed.Depth);
            var half = new Vector3(width, closed.Height, Mathf.Min(closed.Width, closed.Depth)) * .5f;
            var sideways = heading * Vector3.right;
            float hingeOffset = Vector3.Dot(openCenter - closedCenter, sideways);
            var hinge = closedCenter + sideways * hingeOffset;
            var outward = openCenter - hinge;
            // Enlarge each sampled box by the maximum movement between it and the nearest sample.
            const int samples = 36;
            const float degrees = 90f / samples;
            float padding = (width + half.z) * degrees * Mathf.Deg2Rad * .5f;
            for (int index = 0; index <= samples; index++)
            {
                float angle = index * degrees;
                float radians = angle * Mathf.Deg2Rad;
                var center = hinge - sideways * (hingeOffset * Mathf.Cos(radians)) + outward * Mathf.Sin(radians);
                var along = center - hinge;
                var rotation = Quaternion.Euler(0, Mathf.Atan2(-along.z, along.x) * Mathf.Rad2Deg, 0);
                // The closed position is where the leaf already sits: no sweep margin there (stairs may start right behind a doorway).
                float pad = index == 0 ? 0f : padding;
                // Through its thickness the leaf only needs a sliver of margin (a stair or wall can sit 7 cm behind the doorway).
                var clearance = new Vector3(half.x + pad, half.y - .008f, Mathf.Max(.01f, half.z - .015f));
                if (!SwingBoxClear(center, clearance, rotation, frame.Root.transform))
                {
                    LastSwingBlocker = angle + " deg: " + string.Join(", ", Physics.OverlapBox(center, clearance, rotation, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
                        .Where(hit => hit.enabled && hit.gameObject.activeInHierarchy && !hit.transform.IsChildOf(frame.Root.transform) && !RaidAim.IsWater(hit)).Select(hit => hit.name + "@" + LayerMask.LayerToName(hit.gameObject.layer)).Take(4));
                    return false;
                }
            }
            return true;
        }

        // Like BoxClear, but the player never blocks a door (it swings past them, as in Rust): their body and the
        // prone-test volume are ignored.
        private static bool SwingBoxClear(Vector3 center, Vector3 halfSize, Quaternion rotation, Transform ignored)
        {
            int playerLayer = LayerMask.NameToLayer("PlayerCollisionTest"), playerBody = LayerMask.NameToLayer("Player");
            var me = Comfort.Common.Singleton<EFT.GameWorld>.Instantiated ? Comfort.Common.Singleton<EFT.GameWorld>.Instance.MainPlayer : null;
            var hits = Physics.OverlapBox(center, halfSize, rotation, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            // Water surfaces never stop a door or gate either (a base in a swamp's shallows).
            return hits.All(hit => !hit.enabled || !hit.gameObject.activeInHierarchy || (ignored != null && hit.transform.IsChildOf(ignored)) || hit is TerrainCollider || RaidAim.IsWater(hit) ||
                hit.gameObject.layer == playerLayer || hit.gameObject.layer == playerBody || (me != null && hit.transform.IsChildOf(me.gameObject.transform)));
        }

        private static bool PartClear(EdgePiecePart part, Transform ignored, bool ignoreTerrain = false, Func<Collider, bool> skip = null)
        {
            var size = new Vector3(part.Width, part.Height, part.Depth);
            return BoxClear(new Vector3(part.X, part.Y, part.Z), size * .5f - Vector3.one * .008f,
                Quaternion.identity, ignored, ignoreTerrain, skip);
        }

        // The eaves of a pitched roof and the rim of a triangle roof reach a few centimetres over the next foundation;
        // that overhang must not stop the neighbour getting its own flat roof.
        private bool RoofTrim(Collider collider)
        {
            foreach (var roof in pitchedRoofs.Values) if (roof != null && collider.transform.IsChildOf(roof.transform)) return true;
            foreach (var roof in triangleRoofs.Values) if (roof != null && collider.transform.IsChildOf(roof.transform)) return true;
            return false;
        }

        // The player's prone-test volume (a large invisible box around a standing player) is not an obstacle - it made a
        // door impossible to fit while standing at the doorway. The player's real body still counts.
        private static int proneLayer = -2, waterLayer = -2, terrainLayer = -2, grassLayer = -2, foliageLayer = -2;
        // Terrain (the terrain itself or the maps' terrain-slice meshes) and walk-through vegetation.
        private static bool IsGround(Collider collider)
        {
            if (terrainLayer == -2) terrainLayer = LayerMask.NameToLayer("Terrain");
            return collider is TerrainCollider || (collider != null && terrainLayer >= 0 && collider.gameObject.layer == terrainLayer);
        }
        private static bool IsVegetation(Collider collider)
        {
            if (grassLayer == -2) { grassLayer = LayerMask.NameToLayer("Grass"); foliageLayer = LayerMask.NameToLayer("Foliage"); }
            int layer = collider.gameObject.layer;
            return (grassLayer >= 0 && layer == grassLayer) || (foliageLayer >= 0 && layer == foliageLayer);
        }
        internal static string LastBoxBlockers;   // QA
        // ignoreTerrain: pieces that stand on a foundation deck (frames, walls, doors) - on sloped ground the terrain can bulge up
        // through a stilted deck between its sample points; that must not block a doorway or wall.
        private static bool BoxClear(Vector3 center, Vector3 halfSize, Quaternion rotation, Transform ignored, bool ignoreTerrain = false, Func<Collider, bool> skip = null)
        {
            if (proneLayer == -2) proneLayer = LayerMask.NameToLayer("PlayerCollisionTest");
            var hits = Physics.OverlapBox(center, halfSize, rotation, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (waterLayer == -2) waterLayer = LayerMask.NameToLayer("Water");
            // Water surfaces (swamps, puddles, shallow streams) never block building; you can build in shallow water.
            var blocking = hits.Where(hit => hit.enabled && hit.gameObject.activeInHierarchy && !(proneLayer >= 0 && hit.gameObject.layer == proneLayer) &&
                !(waterLayer >= 0 && hit.gameObject.layer == waterLayer) && !RaidAim.IsWater(hit) &&
                !IsVegetation(hit) &&   // grass and bushes: the player walks through them, so they never block a piece
                !(ignoreTerrain && hit is TerrainCollider) &&
                !(ignored != null && hit.transform.IsChildOf(ignored)) && !(skip != null && skip(hit))).ToList();
            if (blocking.Count > 0) LastBoxBlockers = string.Join(", ", blocking.Take(4).Select(hit => hit.name + "<" + (hit.transform.parent != null ? hit.transform.parent.name : "-") + "@" + LayerMask.LayerToName(hit.gameObject.layer)));
            return blocking.Count == 0;
        }

        internal static int AimedThroughFurniture;   // QA counter
        private static Building FoundationUnder(IEnumerable<Building> foundations, Vector3 point)
        {
            var found = foundations.FirstOrDefault(piece => Mathf.Abs(point.x - piece.Position.X) <= BaseMarkerStore.FoundationWidth * .5f &&
                Mathf.Abs(point.z - piece.Position.Z) <= BaseMarkerStore.FoundationWidth * .5f &&
                point.y >= piece.Position.Y && point.y <= piece.Position.Y + BaseMarkerStore.FoundationHeight + .9f);
            if (found != null) AimedThroughFurniture++;
            return found;
        }

        private static FoundationEdge ClosestEdge(WorldPosition support, Vector3 point) =>
            FoundationEdgePiece.ClosestEdge(point.x - support.X, point.z - support.Z);

        private void AddFrame(FoundationEdgePiece state, GameObject root)
        {
            var frame = new PlacedDoorway { State = state, Root = root };
            if (state.DoorId != null)
                frame.Door = CreatePart("Wooden door", state.DoorPart(state.IsOpen), root.transform);
            frames.Add(root, frame);
            root.SetActive(true);
        }

        private static void AddBraces(GameObject root, FoundationEdgePiece state)
        {
            foreach (var part in state.BraceParts())
            {
                var brace = CreatePart("Log brace", part, root.transform);
                SurvivalMaterials.Apply(brace.GetComponent<Renderer>(), SurfaceKind.Logs);
            }
        }

        private static void AddBars(GameObject root, FoundationEdgePiece state)
        {
            foreach (var part in state.BarParts())
            {
                var bar = CreatePart("Window bar", part, root.transform);
                SurvivalMaterials.Apply(bar.GetComponent<Renderer>(), SurfaceKind.Logs);
            }
        }

        private static GameObject CreateFrame(FoundationEdgePiece state)
        {
            var root = new GameObject(state.IsHalf ? "Wooden half wall" : state.IsWall ? "Wooden wall" : state.IsWindow ? "Wooden window" : "Wooden doorway");
            root.SetActive(false);
            foreach (var part in state.StructureParts())
            {
                var piece = CreatePart(state.IsWall ? "Wall panel" : state.IsWindow ? "Window frame" : "Doorway frame", part, root.transform);
                // Board models put their battens on the +normal side; turn north/east pieces round so the battens and
                // nails face into the building (a 180 degree turn leaves the box collider and footprint unchanged).
                if (state.Edge == FoundationEdge.North || state.Edge == FoundationEdge.East)
                    piece.transform.rotation = Quaternion.Euler(0, 180f, 0);
            }
            if (state.HasBars) AddBars(root, state);
            if (state.IsReinforced) AddBraces(root, state);
            return root;
        }

        // Demolish: aim at a piece you built; a red ghost outlines it; Build removes it (full refund within the grace
        // period, half after). Pieces something rests on are refused by the save layer with the reason.
        private readonly Dictionary<GameObject, string> benchIds = new Dictionary<GameObject, string>();
        internal static Func<ISurvivalStorageRemoval> StorageRemover;   // set by the building plugin (world plugin lookup)
        internal static object hintActor;                              // the local player, for the world plugin's checks
        private string blockedKey, blockedText; private float blockedUntil;
        private string DemolishBlocked(Func<BaseMarkerStore> openStore, Func<Rules> readRules, string kind, string id, string map)
        {
            string key = kind + "|" + id;
            if (key == blockedKey && Time.realtimeSinceStartup < blockedUntil) return blockedText;
            blockedKey = key; blockedUntil = Time.realtimeSinceStartup + 1f; blockedText = null;
            try { blockedText = openStore().DemolishProblem(kind, id, map, readRules()); } catch (Exception) { blockedText = null; }
            return blockedText;
        }

        private void PreviewDemolish(GameObject target, PlacedDoorway frame, IDictionary<GameObject, Building> foundations, bool place,
                                     Func<BaseMarkerStore> openStore, Func<Rules> readRules, string map, Action<string> show)
        {
            string kind = null, id = null, label = null, graceKey = null; GameObject victim = null;
            if (frame != null && frame.Door != null && (target == frame.Door || target.transform.IsChildOf(frame.Door.transform)))
            { kind = "door"; id = frame.State.Id; label = frame.State.IsWindow ? "Shutter" : "Door"; graceKey = "door:" + id; victim = frame.Door; }
            else if (frame != null && target.name == "Window bar")
            { kind = "bars"; id = frame.State.Id; label = "Window bars"; graceKey = "bars:" + id; victim = frame.Root; }
            else if (frame != null)
            { kind = "edge"; id = frame.State.Id; label = frame.State.IsWall ? "Wall" : frame.State.IsWindow ? "Window" : "Doorway"; graceKey = id; victim = frame.Root; }
            else if (foundations.TryGetValue(target, out var foundation))
            { kind = "foundation"; id = foundation.Id; label = "Foundation"; graceKey = id; victim = target; }
            else
            {
                foreach (var pair in roofs) if (pair.Value == target) { kind = "roof"; id = pair.Key; label = "Roof"; graceKey = "roof:" + id; victim = target; }
                foreach (var pair in upperRoofs) if (pair.Value == target) { kind = "upper-roof"; id = pair.Key; label = "Upper roof"; graceKey = "upper-roof:" + id; victim = target; }
                foreach (var pair in ramps) if (pair.Value == target) { kind = "ramp"; id = pair.Key; label = "Ramp"; graceKey = "ramp:" + id; victim = target; }
                foreach (var pair in floors) if (pair.Value == target) { kind = "floor"; id = pair.Key; label = "Floor"; graceKey = id; victim = target; }
                foreach (var pair in triangles) if (pair.Value == target) { kind = "triangle"; id = pair.Key; label = "Triangle foundation"; graceKey = id; victim = target; }
                foreach (var pair in triangleWalls) if (target.transform.parent != null && pair.Value == target.transform.parent.gameObject) { kind = "triangle-wall"; id = pair.Key; label = "Wall"; graceKey = id; victim = pair.Value; }
                foreach (var pair in stepPieces) if (target.transform.parent != null && pair.Value == target.transform.parent.gameObject) { kind = "steps"; id = pair.Key; label = "Steps"; graceKey = id; victim = pair.Value; }
                foreach (var pair in triangleRoofs) if (pair.Value == target) { kind = "triangle-roof"; id = pair.Key; label = "Triangle roof"; graceKey = "triangle-roof:" + id; victim = target; }
                foreach (var pair in stairsPieces) if (target.transform.parent != null && pair.Value == target.transform.parent.gameObject) { kind = "stairs"; id = pair.Key; label = "Stairs"; graceKey = "stairs:" + id; victim = pair.Value; }
                foreach (var pair in deployables) if (target.transform.parent != null && pair.Value == target.transform.parent.gameObject) { kind = "deployable"; id = pair.Key; label = Deployable.Title(target.transform.parent.name.Replace("Survival deployable ", "")); graceKey = id; victim = pair.Value; }
                foreach (var pair in pitchedRoofs) if (target.transform.parent != null && pair.Value == target.transform.parent.gameObject) { kind = "pitched-roof"; id = pair.Key; label = "Pitched roof"; graceKey = "pitched-roof:" + id; victim = pair.Value; }
            }
            if (victim == null && target.name == "Survival wood workbench")
            {
                // The weapon workbench belongs to the world plugin; it is found again in the save by where it stands.
                if (!benchIds.TryGetValue(target, out string benchId))
                {
                    var p = target.transform.position;
                    var bench = openStore().LoadWorkbenches(map).OrderBy(b => (new Vector3(b.Position.X, b.Position.Y, b.Position.Z) - p).sqrMagnitude).FirstOrDefault();
                    benchId = bench != null && (new Vector3(bench.Position.X, bench.Position.Y, bench.Position.Z) - p).sqrMagnitude < .01f ? bench.Id : null;
                    foreach (var gone in benchIds.Keys.Where(key => key == null).ToList()) benchIds.Remove(gone);
                    benchIds[target] = benchId;
                }
                if (benchId != null) { kind = "workbench"; id = benchId; label = "Workbench"; graceKey = "workbench:" + id; victim = target; }
            }
            if (victim == null && target.name == "Tarkov Survival Storage Box")
            {
                // The box and its contents belong to the world plugin; an empty box can be picked up (full refund).
                var remover = StorageRemover?.Invoke();
                string problem = remover == null ? "A storage box cannot be picked up right now." : remover.StorageRemovalProblem(hintActor, target);
                var outline = target.GetComponent<Renderer>()?.bounds ?? new Bounds(target.transform.position, Vector3.one);
                foreach (var part in target.GetComponentsInChildren<Renderer>()) outline.Encapsulate(part.bounds);
                DrawPreview(new[] { new EdgePiecePart { X = outline.center.x, Y = outline.center.y, Z = outline.center.z, Width = outline.size.x + .04f, Height = outline.size.y + .04f, Depth = outline.size.z + .04f } }, false);
                if (problem != null) { Hint = problem; HintValid = false; if (place) show(problem); return; }
                Hint = "Pick up storage box (full refund) - press Build."; HintValid = true;
                if (!place) return;
                HidePreview();
                show(remover.RemoveStorage(hintActor, target));
                return;
            }
            if (victim == null)
            {
                HidePreview(); Hint = "Aim at a piece you built (wall, door, roof, stairs, floor, foundation, furniture...)."; HintValid = false;
                if (place) show(Hint);
                return;
            }
            var renderer = victim.GetComponentInChildren<Renderer>();
            var box = renderer != null ? renderer.bounds : new Bounds(victim.transform.position, Vector3.one);
            if (victim == frame?.Root || kind == "stairs" || kind == "triangle-wall" || kind == "steps" || kind == "deployable" || kind == "workbench" || kind == "pitched-roof") foreach (var part in victim.GetComponentsInChildren<Renderer>()) box.Encapsulate(part.bounds);
            DrawPreview(new[] { new EdgePiecePart { X = box.center.x, Y = box.center.y, Z = box.center.z, Width = box.size.x + .04f, Height = box.size.y + .04f, Depth = box.size.z + .04f } }, false);
            // Rust-style pickup: furniture, lights, signs and high walls/gates come back whole at any time; structure pieces
            // refund fully only in the first minute.
            bool whole = kind == "deployable" || kind == "workbench";
            float refund = whole ? 1f : RefundFor(graceKey);
            // Dec 3: say up front when the piece cannot come down (it holds up a roof, has walls on it...) instead of
            // offering the pick-up and refusing on the click. The save's own rules, run as a dry run once a second.
            if (place) blockedUntil = 0f;   // the click always asks afresh
            string blocked = DemolishBlocked(openStore, readRules, kind, id, map);
            if (blocked != null) { Hint = blocked; HintValid = false; if (place) show(blocked); return; }
            Hint = (whole ? "Pick up " : "Demolish ") + label.ToLowerInvariant() + (refund >= 1f ? " (full refund)" : " (half the wood back)") + " - press Build."; HintValid = true;
            if (!place) return;
            if (!openStore().TryDemolish(kind, id, map, readRules(), refund, out int wood, out string reason))
            { show(reason); return; }
            switch (kind)
            {
                case "door": UnityEngine.Object.Destroy(frame.Door); frame.Door = null; frame.State.DoorId = null; frame.State.IsOpen = false; break;
                case "bars":
                    foreach (Transform child in frame.Root.transform.Cast<Transform>().ToList()) if (child.name == "Window bar") UnityEngine.Object.Destroy(child.gameObject);
                    frame.State.HasBars = false; break;
                case "edge": frames.Remove(frame.Root); UnityEngine.Object.Destroy(frame.Root); RebuildCornerPosts(); break;
                case "foundation": foundations.Remove(target); UnityEngine.Object.Destroy(target); break;
                case "roof": roofs.Remove(id); UnityEngine.Object.Destroy(victim); break;
                case "upper-roof": upperRoofs.Remove(id); UnityEngine.Object.Destroy(victim); break;
                case "ramp": ramps.Remove(id); UnityEngine.Object.Destroy(victim); break;
                case "floor": floors.Remove(id); UnityEngine.Object.Destroy(victim); break;
                case "triangle": triangles.Remove(id); triangleState.Remove(id); UnityEngine.Object.Destroy(victim); break;
                case "triangle-wall": triangleWalls.Remove(id); UnityEngine.Object.Destroy(victim); break;
                case "triangle-roof": triangleRoofs.Remove(id); UnityEngine.Object.Destroy(victim); break;
                case "steps": stepPieces.Remove(id); UnityEngine.Object.Destroy(victim); break;
                case "stairs": stairsPieces.Remove(id); stairsState.Remove(id); stairwells.Remove(id); UnityEngine.Object.Destroy(victim); RefreshStairwellDoorways(); break;
                case "deployable": deployables.Remove(id); UnityEngine.Object.Destroy(victim); LightSwitch.Forget(id); break;
                case "workbench": benchIds.Remove(victim); UnityEngine.Object.Destroy(victim); break;
                case "pitched-roof": pitchedRoofs.Remove(id); UnityEngine.Object.Destroy(victim); break;
            }
            Physics.SyncTransforms();
            HidePreview();
            SurvivalFeedback.WoodFall(box.center);
            show(label + (whole ? " picked up" : " demolished") + ". Wood: " + wood + ".");
        }

        private static Mesh ghostCube;
        private void DrawPreview(IReadOnlyList<EdgePiecePart> parts, bool valid, string reason = null, int stability = 0, IReadOnlyList<Mesh> shapes = null)
        {
            Hint = valid ? "Ready - press Build to place." + (stability > 0 ? Stability.Text(stability) : "") : reason ?? "Blocked here."; HintValid = valid;
            if (trianglePreview != null) trianglePreview.SetActive(false);
            for (int index = 0; index < preview.Length; index++)
            {
                if (index < parts.Count)
                {
                    var sketch = preview[index] ?? (preview[index] = CreatePart("Door construction preview", parts[index],
                        null, collision: false));
                    SetBounds(sketch, parts[index]);
                    sketch.transform.rotation = Quaternion.identity;
                    // Round pieces (palisade logs, posts, barrel, stump) show a round ghost; everything else the plain box.
                    var filter = sketch.GetComponent<MeshFilter>();
                    if (ghostCube == null) ghostCube = filter.sharedMesh;
                    var shape = shapes != null && index < shapes.Count && shapes[index] != null ? shapes[index] : ghostCube;
                    if (filter.sharedMesh != shape) filter.sharedMesh = shape;
                    SurvivalMaterials.Ghost(sketch.GetComponent<Renderer>(), valid);
                    sketch.SetActive(true);
                }
                else if (preview[index] != null)
                    preview[index].SetActive(false);
            }
        }

        private static GameObject CreatePart(string name, EdgePiecePart bounds, Transform parent, bool active = true, bool collision = true)
        {
            var part = GameObject.CreatePrimitive(PrimitiveType.Cube);
            part.name = name;
            part.transform.SetParent(parent, false);
            part.GetComponent<Collider>().enabled = collision;
            SetBounds(part, bounds);
            if (collision) SurvivalMaterials.Apply(part.GetComponent<Renderer>(), name.IndexOf("door", StringComparison.OrdinalIgnoreCase) >= 0 && !name.StartsWith("Doorway", StringComparison.Ordinal) ? SurfaceKind.Door : SurfaceKind.Planks);
            else Tint(part, new Color(.43f, .27f, .14f));
            part.SetActive(active);
            return part;
        }

        private static void SetBounds(GameObject part, EdgePiecePart bounds)
        {
            part.transform.position = new Vector3(bounds.X, bounds.Y, bounds.Z);
            part.transform.localScale = new Vector3(bounds.Width, bounds.Height, bounds.Depth);
            SurvivalMaterials.Refit(part.GetComponent<Renderer>());
        }

        // A unit log standing on end that fills a 1 x 1 x 1 box (so it can replace a cube without touching scale or
        // collider): twelve sides, bark texture wrapped three times round, and either a flat top or a hewn point taking
        // the top `tip` of its height. `radius` .5 touches the box; .56 lets neighbouring wall logs overlap (no slits).
        private static readonly Dictionary<int, Mesh> roundLogs = new Dictionary<int, Mesh>();
        private static Mesh RoundLog(float tip, float radius, int axis)
        {
            tip = Mathf.Clamp(Mathf.Round(tip * 100f) / 100f, 0f, .3f);
            int key = axis * 100000 + Mathf.RoundToInt(tip * 100f) * 1000 + Mathf.RoundToInt(radius * 100f);
            if (roundLogs.TryGetValue(key, out var cached) && cached != null) return cached;
            const int sides = 12;
            var vertices = new List<Vector3>(); var uv = new List<Vector2>(); var triangles = new List<int>();
            float shoulder = .5f - tip;
            void Ring(float y, float v, float scale)
            {
                for (int i = 0; i <= sides; i++)
                {
                    float a = i * Mathf.PI * 2f / sides;
                    vertices.Add(new Vector3(Mathf.Sin(a) * radius * scale, y, Mathf.Cos(a) * radius * scale));
                    uv.Add(new Vector2(i * 3f / sides, v));
                }
            }
            Ring(-.5f, 0f, 1f); Ring(shoulder, 1f - tip, 1f);
            for (int i = 0; i < sides; i++)
            {
                int a = i, b = i + 1, c = sides + 1 + i, d = sides + 2 + i;
                triangles.AddRange(new[] { a, b, c, b, d, c });
            }
            int start = vertices.Count;
            Ring(shoulder, 1f - tip, 1f);
            if (tip > 0f) Ring(.5f, 1f, .06f);                      // hewn point: a blunt tip, slightly off true
            else { vertices.Add(new Vector3(0, .5f, 0)); uv.Add(new Vector2(.5f, .5f)); }
            for (int i = 0; i < sides; i++)
            {
                int a = start + i, b = start + i + 1;
                if (tip > 0f) { int c = start + sides + 1 + i, d = start + sides + 2 + i; triangles.AddRange(new[] { a, b, c, b, d, c }); }
                else triangles.AddRange(new[] { a, b, start + sides + 1 });
            }
            // The cut end underneath (or at the far end of a lying log).
            int under = vertices.Count;
            Ring(-.5f, 0f, 1f); vertices.Add(new Vector3(0, -.5f, 0)); uv.Add(new Vector2(.5f, .5f));
            for (int i = 0; i < sides; i++) triangles.AddRange(new[] { under + i + 1, under + i, under + sides + 1 });
            // Lying logs: turn the upright log onto X or Z (a cyclic swap of the axes, so faces keep their winding).
            if (axis == 1) for (int i = 0; i < vertices.Count; i++) { var v = vertices[i]; vertices[i] = new Vector3(v.y, v.z, v.x); }
            else if (axis == 2) for (int i = 0; i < vertices.Count; i++) { var v = vertices[i]; vertices[i] = new Vector3(v.z, v.x, v.y); }
            var mesh = new Mesh { name = "Tarkov Survival round log " + key };
            mesh.SetVertices(vertices); mesh.SetUVs(0, uv); mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals(); mesh.RecalculateTangents(); mesh.RecalculateBounds();
            roundLogs[key] = mesh;
            return mesh;
        }

        private static Mesh cylinderMesh;
        private static Texture2D charBrown, charBlack;
        private static Mesh CylinderMesh()
        {
            if (cylinderMesh == null) { var rod = GameObject.CreatePrimitive(PrimitiveType.Cylinder); cylinderMesh = rod.GetComponent<MeshFilter>().sharedMesh; UnityEngine.Object.Destroy(rod); }
            return cylinderMesh;
        }

        private static Texture2D Solid(string name, Color colour)
        {
            var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false) { name = name };
            texture.SetPixel(0, 0, colour); texture.Apply();
            return texture;
        }

        // Lantern (Dec 2): the glass box gets an iron cage - four corner bars, a rim top and bottom, a small peaked cap,
        // a carrying loop - and a bright wick inside, so up close it reads as a lantern and not a yellow block.
        private static void DressLantern(GameObject root, EdgePiecePart glass)
        {
            var iron = new Color(.07f, .068f, .065f);
            void Bar(string name, float x, float y, float z, float w, float h, float d, Color colour)
            {
                var bar = GameObject.CreatePrimitive(PrimitiveType.Cube);
                bar.name = name;
                var collider = bar.GetComponent<Collider>(); if (collider != null) UnityEngine.Object.Destroy(collider);
                bar.transform.SetParent(root.transform, false);
                bar.transform.position = new Vector3(glass.X + x, glass.Y + y, glass.Z + z);
                bar.transform.localScale = new Vector3(w, h, d);
                Tint(bar, colour);
                bar.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
            float hw = glass.Width * .5f, hh = glass.Height * .5f, hd = glass.Depth * .5f, t = .014f;
            foreach (float x in new[] { -hw, hw }) foreach (float z in new[] { -hd, hd }) Bar("Lantern bar", x, 0, z, t, glass.Height + .01f, t, iron);
            foreach (float y in new[] { -hh, hh }) Bar("Lantern rim", 0, y, 0, glass.Width + .03f, .016f, glass.Depth + .03f, iron);
            Bar("Lantern roof", 0, hh + .022f, 0, glass.Width * .7f, .03f, glass.Depth * .7f, iron);
            Bar("Lantern roof", 0, hh + .048f, 0, glass.Width * .36f, .024f, glass.Depth * .36f, iron);
            foreach (float x in new[] { -.03f, .03f }) Bar("Lantern loop", x, hh + .085f, 0, .008f, .05f, .008f, iron);
            Bar("Lantern loop", 0, hh + .112f, 0, .068f, .008f, .008f, iron);
            Bar("Lantern wick", 0, -hh * .35f, 0, .028f, glass.Height * .42f, .028f, new Color(1f, .95f, .75f));
        }

        // A fire lay of round logs: five leaning together over the embers, two lying across the ring, a few black coals.
        // Decoration only (no colliders); the piece's invisible "Fire ring" keeps you out of it.
        private static void DressCampfire(GameObject root, Vector3 at)
        {
            if (charBrown == null) { charBrown = Solid("Tarkov Survival charred log", new Color(.2f, .15f, .11f)); charBlack = Solid("Tarkov Survival coal", new Color(.05f, .045f, .04f)); }
            void Log(Vector3 from, Vector3 to, float thickness, bool burnt)
            {
                var log = new GameObject("Campfire log");
                log.transform.SetParent(root.transform, false);
                log.AddComponent<MeshFilter>().sharedMesh = CylinderMesh();
                var renderer = log.AddComponent<MeshRenderer>();
                var along = to - from;
                log.transform.position = (from + to) * .5f;
                log.transform.rotation = Quaternion.FromToRotation(Vector3.up, along.normalized);
                log.transform.localScale = new Vector3(thickness, along.magnitude * .5f, thickness);
                if (burnt) SurvivalMaterials.ApplyTinted(renderer, SurfaceKind.Logs, new Color(.42f, .36f, .32f), charBrown);
                else SurvivalMaterials.Apply(renderer, SurfaceKind.Logs);
            }
            var top = at + new Vector3(0, .4f, 0);
            for (int i = 0; i < 5; i++)
            {
                float a = (i * 72f + 17f) * Mathf.Deg2Rad, reach = .28f + (i % 2) * .04f;
                var foot = at + new Vector3(Mathf.Sin(a) * reach, .02f, Mathf.Cos(a) * reach);
                var lean = top + new Vector3(-Mathf.Sin(a) * .05f, (i % 3) * .03f, -Mathf.Cos(a) * .05f);
                Log(foot, lean, .058f + (i % 2) * .012f, true);
            }
            Log(at + new Vector3(-.36f, .07f, .1f), at + new Vector3(.34f, .07f, -.06f), .1f, false);
            Log(at + new Vector3(.08f, .06f, -.36f), at + new Vector3(-.1f, .06f, .33f), .09f, true);
            for (int i = 0; i < 6; i++)
            {
                float a = (i * 60f + 31f) * Mathf.Deg2Rad, r = .12f + (i % 3) * .05f;
                var coal = GameObject.CreatePrimitive(PrimitiveType.Cube);
                coal.name = "Campfire coal";
                var collider = coal.GetComponent<Collider>(); if (collider != null) UnityEngine.Object.Destroy(collider);
                coal.transform.SetParent(root.transform, false);
                coal.transform.position = at + new Vector3(Mathf.Sin(a) * r, .035f, Mathf.Cos(a) * r);
                coal.transform.rotation = Quaternion.Euler(i * 37f, i * 71f, i * 19f);
                coal.transform.localScale = Vector3.one * (.05f + (i % 2) * .02f);
                var coalRenderer = coal.GetComponent<Renderer>();
                if (i % 3 == 0) Tint(coal, new Color(1f, .42f, .08f)); else SurvivalMaterials.ApplyTinted(coalRenderer, SurfaceKind.Stone, new Color(.12f, .11f, .1f), charBlack);
                coalRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }

        private static void Tint(GameObject part, Color tint)
        {
            var material = new MaterialPropertyBlock();
            material.SetColor("_Color", tint);
            part.GetComponent<Renderer>().SetPropertyBlock(material);
        }

        public void Unload()
        {
            foreach (var frame in frames.Keys)
                UnityEngine.Object.Destroy(frame);
            frames.Clear();
            foreach (var roof in roofs.Values)
                UnityEngine.Object.Destroy(roof);
            roofs.Clear();
            foreach (var roof in upperRoofs.Values)
                UnityEngine.Object.Destroy(roof);
            upperRoofs.Clear();
            foreach (var ramp in ramps.Values)
                UnityEngine.Object.Destroy(ramp);
            ramps.Clear();
            foreach (var floor in floors.Values)
                UnityEngine.Object.Destroy(floor);
            floors.Clear();
            foreach (var post in cornerPosts.Values)
                if (post != null) UnityEngine.Object.Destroy(post);
            cornerPosts.Clear();
            foreach (var piece in stairsPieces.Values.Concat(triangles.Values))
                if (piece != null) UnityEngine.Object.Destroy(piece);
            stairsPieces.Clear(); stairsState.Clear(); stairwells.Clear(); triangles.Clear(); triangleState.Clear();
            foreach (var piece in triangleWalls.Values.Concat(triangleRoofs.Values)) if (piece != null) UnityEngine.Object.Destroy(piece);
            triangleWalls.Clear(); triangleRoofs.Clear();
            foreach (var piece in stepPieces.Values) if (piece != null) UnityEngine.Object.Destroy(piece);
            stepPieces.Clear();
            if (triangleRoofPreview != null) UnityEngine.Object.Destroy(triangleRoofPreview);
            triangleRoofPreview = null;
            if (triangleWallPreview != null) UnityEngine.Object.Destroy(triangleWallPreview);
            triangleWallPreview = null;
            foreach (var piece in deployables.Values.Concat(pitchedRoofs.Values))
                if (piece != null) UnityEngine.Object.Destroy(piece);
            deployables.Clear(); pitchedRoofs.Clear();
            if (trianglePreview != null) UnityEngine.Object.Destroy(trianglePreview);
            trianglePreview = null;
            for (int index = 0; index < preview.Length; index++)
            {
                if (preview[index] != null)
                    UnityEngine.Object.Destroy(preview[index]);
                preview[index] = null;
            }
            ClearPreview();
        }

        private enum PreviewPiece { None, Doorway, Wall, Roof, Ramp, Floor, Window, Demolish, Stairs, Triangle, HalfWall, PitchedRoof, Deploy, Hatch, Bars, Steps, Reinforce }

        private sealed class PlacedDoorway
        {
            public FoundationEdgePiece State;
            public GameObject Root;
            public GameObject Door;
        }
    }
}
