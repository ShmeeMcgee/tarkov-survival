using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TarkovSurvival.Client
{
    internal enum SurfaceKind { Planks, Door, Logs, Crate, Canvas, Stone }

    // Runtime-generated textures for Survival construction (no external assets): weathered board planks,
    // a braced plank door, heavy log beams for foundations, a framed nailed crate for storage and woven
    // canvas for bedrolls. One shared material per kind and shader; per-piece tiling keeps board width
    // constant regardless of the piece's size. Previews keep their flat green/red tint.
    internal static class SurvivalMaterials
    {
        private const int Size = 512;
        private static readonly Dictionary<string, Material> Materials = new Dictionary<string, Material>();
        private static readonly Dictionary<SurfaceKind, Texture2D> Textures = new Dictionary<SurfaceKind, Texture2D>();

        // Native Tarkov surfaces (2026-11-23): when the
        // loaded map has a fitting native material (weathered planks, old logs, tarp...), building pieces use a copy of
        // it - Tarkov's own shader, diffuse, normal and specular maps - instead of the generated texture. Nothing is
        // shipped: the materials are the ones the current map already loaded. Falls back to the generated textures.
        private static readonly Dictionary<SurfaceKind, string[]> NativeCandidates = new Dictionary<SurfaceKind, string[]>
        {
            // Woods/Shoreline/Lighthouse choices first; then surfaces seen on the other trader maps (Customs, Interchange,
            // Reserve, Factory, Streets) so camps there are not left on the generated texture.
            { SurfaceKind.Planks, new[] { "sarai01-wood", "boards_painted02", "Reserve_Grey_Wood_Planks", "Saw_wood_old_dirt", "old_boards", "grey_wood_d", "City_Wooden_Planks_Weathered_01", "Reserve_Wood_Old_Dirt", "Factory_Wood_Old" } },
            { SurfaceKind.Logs, new[] { "Saw_wood_old_dirt", "old_boards", "boards_painted02", "Oldlog_diffuse", "City_Wood_Old_Dirt", "Reserve_Wood_Old_Dirt", "Factory_Wood_Old", "grey_wood_d" } },
            { SurfaceKind.Door, new[] { "old_boards", "Saw_wood_old_dirt", "boards_painted02", "sarai01-wood", "City_Wood_Old_Dirt", "Factory_Wood_Old", "Reserve_Wood_Old_Dirt" } },
            { SurfaceKind.Crate, new[] { "boards_painted02", "Reserve_Grey_Wood_Planks", "grey_wood_d", "old_boards", "boards_painted01", "Factory_Wood_Old", "Reserve_Wood_Old_Dirt" } },
            { SurfaceKind.Stone, new[] { "stone02", "stone03", "stone06", "stone01", "Reserve_garbage_stone", "garbage_stone" } },
            { SurfaceKind.Canvas, new[] { "City_Military_Tarp_02", "City_Military_Tarp_01", "shopping_mall_med_camp_set_tarpaulin", "trash_VinilTents_1", "Ural_Tent" } },
        };
        // How many texture repeats per metre for native surfaces (their textures cover more ground than ours).
        private static readonly Dictionary<SurfaceKind, float> NativeRepeat = new Dictionary<SurfaceKind, float>
        { { SurfaceKind.Planks, .45f }, { SurfaceKind.Logs, .5f }, { SurfaceKind.Door, .5f }, { SurfaceKind.Crate, 1.0f }, { SurfaceKind.Canvas, .5f }, { SurfaceKind.Stone, 1.0f } };
        private static readonly Dictionary<SurfaceKind, Material> Native = new Dictionary<SurfaceKind, Material>();
        private static Dictionary<string, Material> loaded;
        private static float nextScan;
        internal static bool UseNative = true;

        private static Material NativeFor(SurfaceKind kind)
        {
            if (!UseNative) return null;
            // Pieces are also rebuilt while a map loads (before the GameWorld exists), so no world is required: a
            // cached copy stays valid while its native textures are alive (they unload with their map); a miss
            // rescans the loaded materials at most every 3 seconds.
            if (Native.TryGetValue(kind, out var cached) && cached != null && cached.mainTexture != null) return cached;
            Material found = null;
            try
            {
                if (loaded == null || Time.realtimeSinceStartup >= nextScan)
                {
                    nextScan = Time.realtimeSinceStartup + 3f;
                    loaded = new Dictionary<string, Material>(System.StringComparer.Ordinal);
                    foreach (var material in Resources.FindObjectsOfTypeAll<Material>())
                        if (material != null && material.mainTexture != null && material.shader != null &&
                            material.shader.name.StartsWith("p0/Reflective/Bumped Specular", System.StringComparison.Ordinal) && !loaded.ContainsKey(material.name))
                            loaded[material.name] = material;
                }
                foreach (string name in NativeCandidates[kind])
                    if (loaded.TryGetValue(name, out var native)) { found = new Material(native) { name = "Tarkov Survival native " + kind + " (" + name + ")" }; break; }
            }
            catch { found = null; }
            Native[kind] = found;
            return found;
        }

        // Pieces that had to fall back to a generated texture (e.g. rebuilt before the map's materials streamed in)
        // are upgraded once a native surface is available. Ticked from the plugin's Update.
        private static readonly List<KeyValuePair<Renderer, SurfaceKind>> pending = new List<KeyValuePair<Renderer, SurfaceKind>>();
        private static float nextUpgrade;
        private static readonly Dictionary<Renderer, int> attempts = new Dictionary<Renderer, int>();
        private static int gaveUp;
        private static string lastSummary;
        // Every piece that got a native surface, so a map change can re-resolve it: materials of maps visited earlier can
        // stay loaded (e.g. Streets' after a transit) and the current map's preferred surface may stream in later.
        private static readonly List<KeyValuePair<Renderer, SurfaceKind>> applied = new List<KeyValuePair<Renderer, SurfaceKind>>();
        private static string lastMap;
        private static float reresolveAt = -1f, reresolveLateAt = -1f;
        private static void Reresolve()
        {
            Native.Clear(); loaded = null; nextScan = 0f;
            foreach (var dead in tints.Keys.Where(r => r == null).ToList()) tints.Remove(dead);
            foreach (var dead in kinds.Keys.Where(r => r == null).ToList()) kinds.Remove(dead);
            var live = applied.Where(entry => entry.Key != null).ToArray(); applied.Clear();
            // A piece keeps its current native surface when the new scan finds none for its kind.
            foreach (var entry in live)
                if (NativeFor(entry.Value) != null) Apply(entry.Key, entry.Value);
                else applied.Add(entry);
        }
        internal static void Tick(BepInEx.Logging.ManualLogSource log)
        {
            if (Time.realtimeSinceStartup < nextUpgrade) return;
            nextUpgrade = Time.realtimeSinceStartup + 4f;
            string map = null;
            try { if (Comfort.Common.Singleton<EFT.GameWorld>.Instantiated) map = Comfort.Common.Singleton<EFT.GameWorld>.Instance.LocationId; } catch { map = null; }
            if (map != null && map != lastMap)
            {
                lastMap = map; lastSummary = null;
                Reresolve();
                reresolveAt = Time.realtimeSinceStartup + 20f; reresolveLateAt = Time.realtimeSinceStartup + 60f;
            }
            else if (reresolveAt > 0f && Time.realtimeSinceStartup >= reresolveAt) { reresolveAt = -1f; Reresolve(); }
            else if (reresolveLateAt > 0f && Time.realtimeSinceStartup >= reresolveLateAt) { reresolveLateAt = -1f; Reresolve(); }
            if (pending.Count > 0)
            {
                // Each piece gets ~10 upgrade passes (about 40 s, enough for a map's materials to stream in); a map that
                // simply has no fitting native surface keeps the generated texture instead of rescanning forever.
                var due = pending.ToArray(); pending.Clear();
                foreach (var entry in due)
                {
                    if (entry.Key == null) { if (!ReferenceEquals(entry.Key, null)) attempts.Remove(entry.Key); continue; }
                    attempts.TryGetValue(entry.Key, out int tries);
                    if (tries >= 10) { attempts.Remove(entry.Key); gaveUp++; continue; }
                    attempts[entry.Key] = tries + 1;
                    Apply(entry.Key, entry.Value);
                    if (!pending.Any(p => p.Key == entry.Key)) attempts.Remove(entry.Key);
                }
                if (pending.Count == 0 && gaveUp > 0) { log?.LogInfo("Building surfaces: " + gaveUp + " piece(s) keep the generated texture (no fitting native surface on this map)."); gaveUp = 0; }
            }
            string summary = NativeSummary();
            if (summary.Length > 0 && summary != lastSummary) { lastSummary = summary; log?.LogInfo("Building surfaces: " + summary + (pending.Count > 0 ? " (" + pending.Count + " piece(s) waiting)" : "") + "."); }
        }

        internal static string NativeSummary() => string.Join(", ", Native.Select(pair => pair.Key + "=" + (pair.Value != null ? pair.Value.name : "generated")).ToArray());

        // Building pieces are scaled Unity cubes, whose every face maps the whole texture: the thin sides of walls, door
        // frames and table tops showed it squeezed into streaks. Pieces get a box mesh of the same shape whose UVs are in
        // real metres per face, so one tiling value (repeats per metre) gives every face the same plank size. A small
        // offset from the piece position keeps neighbouring pieces from repeating the same boards.
        private static readonly Dictionary<long, Mesh> MetreCubes = new Dictionary<long, Mesh>();
        private const string MetreCubeName = "Tarkov Survival metre cube";

        private static Vector4 Fit(Renderer renderer, float perMetre)
        {
            Refit(renderer, true);
            // Modelled pieces randomise the texture per board themselves (and keep boards off the atlas' bark strip);
            // a per-piece offset on top would undo that.
            var modelFilter = renderer.GetComponent<MeshFilter>();
            if (modelFilter != null && SurvivalModels.IsModel(modelFilter.sharedMesh)) return new Vector4(perMetre, perMetre, 0f, 0f);
            var p = renderer.transform.position;
            float ox = Mathf.Repeat(p.x * .37f + p.z * .61f, 1f), oy = Mathf.Repeat(p.y * .53f + p.x * .17f, 1f);
            return new Vector4(perMetre, perMetre, ox, oy);
        }

        // Which surface each building/camp renderer uses, so a refit (e.g. a door swinging) picks the right model.
        private static readonly Dictionary<Renderer, SurfaceKind> kinds = new Dictionary<Renderer, SurfaceKind>();
        internal static bool UseModels = true;

        // Called again when a piece changes size (a door swinging open swaps its width and depth).
        internal static void Refit(Renderer renderer, bool adopt = false)
        {
            if (renderer == null) return;
            var filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) return;
            string current = filter.sharedMesh.name;
            if (!(current.StartsWith(MetreCubeName, System.StringComparison.Ordinal) || SurvivalModels.IsModel(filter.sharedMesh) ||
                  (adopt && (current == "Cube" || current == "Cube Instance")))) return;
            var s = renderer.transform.lossyScale;
            var size = new Vector3(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));
            Mesh mesh = null;
            if (UseModels && kinds.TryGetValue(renderer, out var kind))
            {
                try { mesh = SurvivalModels.For(kind, size); } catch { mesh = null; }
                if (kind == SurfaceKind.Door) Hardware(renderer, mesh != null ? size : (Vector3?)null);
            }
            if (mesh == null)
            {
                long key = ((long)Mathf.Round(size.x * 1000f) << 40) ^ ((long)Mathf.Round(size.y * 1000f) << 20) ^ (long)Mathf.Round(size.z * 1000f);
                if (!MetreCubes.TryGetValue(key, out mesh) || mesh == null)
                {
                    mesh = BuildMetreCube(size);
                    MetreCubes[key] = mesh;
                }
            }
            if (filter.sharedMesh != mesh) filter.sharedMesh = mesh;
        }

        // Dark iron hinges and a handle on modelled doors (child renderer, no collider).
        private static Texture2D ironTexture;
        private static void Hardware(Renderer door, Vector3? size)
        {
            var existing = door.transform.Find("Door hardware");
            if (size == null) { if (existing != null) UnityEngine.Object.Destroy(existing.gameObject); return; }
            GameObject child;
            if (existing != null) child = existing.gameObject;
            else
            {
                child = new GameObject("Door hardware");
                child.transform.SetParent(door.transform, false);
                child.AddComponent<MeshFilter>();
                var renderer = child.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = door.sharedMaterial;
                if (ironTexture == null)
                {
                    ironTexture = new Texture2D(4, 4, TextureFormat.RGBA32, false) { name = "Tarkov Survival iron" };
                    var pixels = new Color[16]; for (int i = 0; i < 16; i++) pixels[i] = new Color(.13f, .12f, .11f, 1f);
                    ironTexture.SetPixels(pixels); ironTexture.Apply(false, true);
                }
                ApplySolid(renderer, ironTexture);
            }
            child.GetComponent<MeshFilter>().sharedMesh = SurvivalModels.DoorHardware(size.Value);
        }

        private static Mesh BuildMetreCube(Vector3 size)
        {
            var normals = new[] { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
            var vertices = new List<Vector3>(); var uvs = new List<Vector2>(); var norms = new List<Vector3>(); var tangents = new List<Vector4>(); var triangles = new List<int>();
            foreach (var n in normals)
            {
                // Same face axes as Unity's cube: X faces run along Z/Y, Y faces along X/Z, Z faces along X/Y.
                Vector3 u = n.x != 0 ? Vector3.forward : Vector3.right;
                Vector3 v = n.y != 0 ? Vector3.forward : Vector3.up;
                float su = Vector3.Scale(u, size).magnitude, sv = Vector3.Scale(v, size).magnitude;
                var center = n * .5f; int start = vertices.Count;
                var corners = new[] { center - u * .5f - v * .5f, center + u * .5f - v * .5f, center + u * .5f + v * .5f, center - u * .5f + v * .5f };
                float w = Vector3.Dot(Vector3.Cross(n, u), v) >= 0f ? 1f : -1f;
                foreach (var c in corners)
                {
                    vertices.Add(c); norms.Add(n); tangents.Add(new Vector4(u.x, u.y, u.z, w));
                    uvs.Add(new Vector2((Vector3.Dot(c, u) + .5f) * su, (Vector3.Dot(c, v) + .5f) * sv));
                }
                // Unity front faces wind clockwise seen from outside: the triangle normal (b-a)x(c-a) points along n.
                if (Vector3.Dot(Vector3.Cross(u, v), n) > 0f) triangles.AddRange(new[] { start, start + 1, start + 2, start, start + 2, start + 3 });
                else triangles.AddRange(new[] { start, start + 2, start + 1, start, start + 3, start + 2 });
            }
            var mesh = new Mesh { name = MetreCubeName + " " + size.x.ToString("F2") + "x" + size.y.ToString("F2") + "x" + size.z.ToString("F2") };
            mesh.SetVertices(vertices); mesh.SetNormals(norms); mesh.SetTangents(tangents); mesh.SetUVs(0, uvs); mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        // Solid-colour props (camp stones, embers, lantern): a plain copy of the piece's own default material with the
        // colour texture - never a native wood material, whose normal/specular maps made stones look like boards.
        private static readonly Dictionary<Texture, Material> SolidMaterials = new Dictionary<Texture, Material>();
        internal static void ApplySolid(Renderer renderer, Texture2D colour)
        {
            if (renderer == null || colour == null) return;
            if (!SolidMaterials.TryGetValue(colour, out var material) || material == null)
            {
                var source = renderer.sharedMaterial;
                material = source != null ? new Material(source) : new Material(Shader.Find("Standard"));
                material.name = "Tarkov Survival solid colour";
                material.mainTexture = colour;
                material.color = Color.white;
                if (material.HasProperty("_Glossiness")) material.SetFloat("_Glossiness", .1f);
                if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", 0f);
                SolidMaterials[colour] = material;
            }
            renderer.sharedMaterial = material;
            Refit(renderer, true);
        }

        // Placement preview "ghost": translucent green (valid) or red (blocked), unlit and shadowless, using a shader every
        // Unity build includes. Falls back to a colour tint if that shader is missing.
        private static Material ghostValid, ghostBlocked;
        internal static void Ghost(Renderer renderer, bool valid)
        {
            if (renderer == null) return;
            if (ghostValid == null || ghostBlocked == null)
            {
                var shader = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default");
                if (shader != null)
                {
                    ghostValid = new Material(shader) { name = "Tarkov Survival preview (valid)", color = new Color(.35f, .95f, .45f, .38f), renderQueue = 3000 };
                    ghostBlocked = new Material(shader) { name = "Tarkov Survival preview (blocked)", color = new Color(1f, .32f, .25f, .38f), renderQueue = 3000 };
                }
            }
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            if (ghostValid != null)
            {
                renderer.sharedMaterial = valid ? ghostValid : ghostBlocked;
                renderer.SetPropertyBlock(null);
                Refit(renderer, true);
                return;
            }
            var block = new MaterialPropertyBlock();
            block.SetColor("_Color", valid ? new Color(.28f, .65f, .35f) : new Color(.73f, .28f, .23f));
            renderer.SetPropertyBlock(block);
        }

        // A piece that got its own colour after Apply (camp stones, embers, lantern) must not be re-surfaced later.
        internal static void Forget(Renderer renderer)
        {
            applied.RemoveAll(entry => entry.Key == renderer);
            pending.RemoveAll(entry => entry.Key == renderer);
        }

        // Tinted canvas (camp awnings and banners in the trader's colour): the native tarp keeps its weave/normal maps and is
        // coloured through _Color; until a native tarp is found it shows the solid colour. Remembered so re-picks keep it.
        private static readonly Dictionary<Renderer, KeyValuePair<Color, Texture2D>> tints = new Dictionary<Renderer, KeyValuePair<Color, Texture2D>>();
        internal static void ApplyTinted(Renderer renderer, SurfaceKind kind, Color tint, Texture2D solid)
        {
            if (renderer == null) return;
            tints[renderer] = new KeyValuePair<Color, Texture2D>(tint, solid);
            Apply(renderer, kind);
        }

        internal static void Apply(Renderer renderer, SurfaceKind kind)
        {
            if (renderer == null) return;
            kinds[renderer] = kind;
            bool tinted = tints.TryGetValue(renderer, out var tint);
            var nativeMaterial = NativeFor(kind);
            if (nativeMaterial != null && tinted && !nativeMaterial.HasProperty("_Color")) nativeMaterial = null;
            if (nativeMaterial != null)
            {
                renderer.sharedMaterial = nativeMaterial;
                float repeat = NativeRepeat[kind];
                var tiling = Fit(renderer, repeat);
                var nativeBlock = new MaterialPropertyBlock();
                nativeBlock.SetVector("_MainTex_ST", tiling);
                if (nativeMaterial.HasProperty("_BumpMap")) nativeBlock.SetVector("_BumpMap_ST", tiling);
                if (nativeMaterial.HasProperty("_SpecMap")) nativeBlock.SetVector("_SpecMap_ST", tiling);
                if (tinted) nativeBlock.SetColor("_Color", tint.Key);
                renderer.SetPropertyBlock(nativeBlock);
                if (!applied.Any(entry => entry.Key == renderer)) applied.Add(new KeyValuePair<Renderer, SurfaceKind>(renderer, kind));
                return;
            }
            if (UseNative && !pending.Any(entry => entry.Key == renderer)) pending.Add(new KeyValuePair<Renderer, SurfaceKind>(renderer, kind));
            if (tinted) { renderer.SetPropertyBlock(new MaterialPropertyBlock()); ApplySolid(renderer, tint.Value); return; }
            var source = renderer.sharedMaterial;
            string key = kind + "|" + (source != null && source.shader != null ? source.shader.name : "none");
            if (!Materials.TryGetValue(key, out var material) || material == null)
            {
                material = source != null ? new Material(source) : new Material(Shader.Find("Standard"));
                material.name = "Tarkov Survival " + kind;
                material.mainTexture = Texture(kind);
                material.color = Color.white;
                if (material.HasProperty("_BumpMap"))
                {
                    material.SetTexture("_BumpMap", Normal(kind));
                    material.EnableKeyword("_NORMALMAP");
                }
                if (material.HasProperty("_Glossiness")) material.SetFloat("_Glossiness", kind == SurfaceKind.Canvas ? .05f : .12f);
                if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", 0f);
                Materials[key] = material;
            }
            renderer.sharedMaterial = material;
            float perMetre = kind == SurfaceKind.Logs ? .9f : kind == SurfaceKind.Canvas ? .8f : kind == SurfaceKind.Crate ? 1.4f : 1.1f;
            var block = new MaterialPropertyBlock();
            block.SetColor("_Color", Color.white);
            var fit = Fit(renderer, perMetre);
            block.SetVector("_MainTex_ST", fit);
            if (material.HasProperty("_BumpMap")) block.SetVector("_BumpMap_ST", fit);
            renderer.SetPropertyBlock(block);
        }

        // Generated surfaces (0.9.5): 512 px diffuse plus a baked tangent-space normal map from the same height field
        // (board seams and end joints sunk, nail heads raised, grain and knots shallow, logs rounded), so the fallback
        // wood catches light like the native Tarkov materials instead of reading as a flat print.
        private static readonly Dictionary<SurfaceKind, Texture2D> Normals = new Dictionary<SurfaceKind, Texture2D>();
        private const float Px = 256f / Size;   // the pattern is authored in a 256-unit space; Px converts texels to it

        private static Texture2D Texture(SurfaceKind kind)
        {
            if (Textures.TryGetValue(kind, out var existing) && existing != null) return existing;
            Bake(kind);
            return Textures[kind];
        }

        private static Texture2D Normal(SurfaceKind kind)
        {
            if (Normals.TryGetValue(kind, out var existing) && existing != null) return existing;
            Bake(kind);
            return Normals[kind];
        }

        private static void Bake(SurfaceKind kind)
        {
            var pixels = new Color32[Size * Size];
            var height = new float[Size * Size];
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    pixels[y * Size + x] = Pixel(kind, x * Px, y * Px, out float h);
                    height[y * Size + x] = h;
                }
            var texture = new Texture2D(Size, Size, TextureFormat.RGBA32, true) { name = "Tarkov Survival " + kind, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 4 };
            texture.SetPixels32(pixels);
            texture.Apply(true, true);
            Textures[kind] = texture;

            // Tangent-space normals from the height field (wrapping central differences). Stored as both plain RGB and
            // DXT5nm-style AG so either unpacking convention reads the same normal.
            float strength = kind == SurfaceKind.Canvas ? 1.2f : 2.6f;
            var normals = new Color32[Size * Size];
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    float left = height[y * Size + (x + Size - 1) % Size], right = height[y * Size + (x + 1) % Size];
                    float down = height[((y + Size - 1) % Size) * Size + x], up = height[((y + 1) % Size) * Size + x];
                    var n = new Vector3((left - right) * strength, (down - up) * strength, 1f).normalized;
                    byte nx = (byte)Mathf.RoundToInt((n.x * .5f + .5f) * 255f), ny = (byte)Mathf.RoundToInt((n.y * .5f + .5f) * 255f), nz = (byte)Mathf.RoundToInt((n.z * .5f + .5f) * 255f);
                    normals[y * Size + x] = new Color32(nx, ny, nz, nx);
                }
            var normalMap = new Texture2D(Size, Size, TextureFormat.RGBA32, true, true) { name = "Tarkov Survival " + kind + " normals", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 4 };
            normalMap.SetPixels32(normals);
            normalMap.Apply(true, true);
            Normals[kind] = normalMap;
        }

        private static Color32 Pixel(SurfaceKind kind, float x, float y, out float height)
        {
            switch (kind)
            {
                case SurfaceKind.Canvas: return Canvas(x, y, out height);
                case SurfaceKind.Logs: return Wood(x, y, 64, true, new Color(.33f, .22f, .13f), false, out height);
                case SurfaceKind.Door: return Door(x, y, out height);
                case SurfaceKind.Crate: return Crate(x, y, out height);
                default: return Wood(x, y, 32, false, new Color(.40f, .29f, .18f), true, out height);
            }
        }

        private static float Soft(float edge, float width) => Mathf.Clamp01(edge / width); // 0 at the line, 1 past width

        // Horizontal boards of the given height (256-space units) with long grain, knots, per-board tone, dark seams
        // and nails. Height: seams and end joints sunk, nail heads raised, grain and knots shallow.
        private static Color32 Wood(float x, float y, float board, bool rounded, Color baseColor, bool nails, out float height)
        {
            int index = Mathf.FloorToInt(y / board); float inBoard = (y - index * board) / board;
            float tone = .86f + .18f * Mathf.PerlinNoise(index * 3.7f, 11.3f);
            float grain = Mathf.PerlinNoise(x * .018f + index * 5.1f, y * .55f + index * 2.3f);
            float fine = Mathf.PerlinNoise(x * .09f + index * 2.9f, y * 1.7f + index) * .5f + .5f;
            float streak = Mathf.PerlinNoise(x * .004f + index, y * .09f) * .35f;
            float knotX = Mathf.Repeat(index * 97.3f, 256f), knotY = index * board + board * .5f;
            float knot = Mathf.Clamp01(1f - Vector2.Distance(new Vector2(x, y), new Vector2(knotX, knotY)) / (board * .28f));
            float shade = tone * (.78f + .24f * grain + .08f * fine + streak) * (1f - .45f * knot * knot);
            float relief = .5f + .18f * grain + .05f * fine - .25f * knot * knot;
            if (rounded) { float curve = Mathf.Sin(inBoard * Mathf.PI); shade *= .72f + .38f * curve; relief = .15f + .7f * curve + .08f * grain; }
            var color = baseColor * shade;
            float weather = Mathf.Clamp01((Mathf.PerlinNoise(x * .011f + 7f, y * .011f + index) - .45f) * 2.2f);
            color = Color.Lerp(color, new Color(.30f, .29f, .27f) * shade, weather * .55f); // sun/rain-greyed patches
            float seam = Mathf.Min(y - index * board, (index + 1) * board - y);
            float seamT = Soft(seam, 2f);
            color *= Mathf.Lerp(.38f, 1f, seamT);
            relief *= Soft(seam, 3f);
            float endJoint = Mathf.Repeat(x + index * 61f, 256f);
            if (!rounded)
            {
                float jointDist = Mathf.Min(endJoint, 256f - endJoint);
                color *= Mathf.Lerp(.45f, 1f, Soft(jointDist, 2f));
                relief *= Mathf.Lerp(.1f, 1f, Soft(jointDist, 3f));
            }
            if (nails)
            {
                float nail = Mathf.Min(Mathf.Abs(endJoint - 8f), Mathf.Abs(endJoint - 246f));
                float dy = seam - board * .5f;
                float head = 1f - Soft(Mathf.Sqrt(nail * nail + dy * dy), 2.2f);
                if (head > 0f) { color = Color.Lerp(color, new Color(.22f, .22f, .23f), Mathf.Clamp01(head * 1.5f)); relief = Mathf.Max(relief, .55f + .4f * head); }
            }
            height = Mathf.Clamp01(relief);
            color.a = 1;
            return color;
        }

        private static Color32 Door(float x, float y, out float height)
        {
            // Vertical boards with a horizontal and diagonal brace, darker stain; the braces stand proud of the boards.
            Color color = Wood(y, x, 42, false, new Color(.31f, .21f, .13f), false, out height);
            float braceA = Mathf.Abs(y - 40f), braceB = Mathf.Abs(y - 216f), braceC = Mathf.Abs((x - y) * .7071f);
            float brace = Mathf.Min(braceA, Mathf.Min(braceB, braceC));
            if (brace < 12f)
            {
                color = (Color)Wood(x, y + 7f, 256, false, new Color(.36f, .25f, .15f), false, out float braceHeight) * .95f;
                float edge = Soft(12f - brace, 1.5f);
                color *= Mathf.Lerp(.5f, 1f, edge);
                height = Mathf.Lerp(.35f, .7f + .2f * braceHeight, edge);
            }
            color.a = 1;
            return color;
        }

        private static Color32 Crate(float x, float y, out float height)
        {
            Color color = Wood(x, y, 32, false, new Color(.45f, .34f, .21f), false, out height);
            float edge = Mathf.Min(Mathf.Min(x, 256f - x), Mathf.Min(y, 256f - y));
            if (edge < 18f)
            {
                color = (Color)Wood(y, x, 256, false, new Color(.30f, .21f, .13f), false, out float frameHeight);
                float rim = Mathf.Min(Soft(edge, 1.5f), Soft(18f - edge, 1.5f));
                color *= Mathf.Lerp(.5f, 1f, rim);
                height = Mathf.Lerp(.3f, .75f + .15f * frameHeight, rim);
                bool corner = (x < 18f || x > 238f) && (y < 18f || y > 238f);
                if (corner)
                {
                    float cx = Mathf.Repeat(x, 238f), cy = Mathf.Repeat(y, 238f);
                    float bolt = 1f - Soft(Vector2.Distance(new Vector2(cx, cy), new Vector2(9f, 9f)), 2.5f);
                    if (bolt > 0f) { color = Color.Lerp(color, new Color(.2f, .2f, .21f), Mathf.Clamp01(bolt * 1.5f)); height = Mathf.Max(height, .8f + .2f * bolt); }
                }
            }
            color.a = 1;
            return color;
        }

        private static Color32 Canvas(float x, float y, out float height)
        {
            float weave = ((Mathf.FloorToInt(x * .5f) + Mathf.FloorToInt(y * .5f)) % 2 == 0) ? 1.04f : .95f;
            float thread = Mathf.Sin(x * Mathf.PI) * Mathf.Sin(y * Mathf.PI); // fine over/under weave at texel scale
            float fibre = .9f + .14f * Mathf.PerlinNoise(x * .21f, y * .05f) + .06f * Mathf.PerlinNoise(x * .03f, y * .6f);
            float wear = 1f - .18f * Mathf.Clamp01(Mathf.PerlinNoise(x * .015f + 4f, y * .015f) - .55f) * 3f;
            float fold = Mathf.PerlinNoise(x * .02f + 3f, y * .02f + 9f);
            var color = new Color(.30f, .36f, .22f) * weave * fibre * wear * (.94f + .12f * fold);
            float seam = Mathf.Repeat(y, 64f);
            float seamT = Soft(Mathf.Min(seam, 64f - seam), 1.5f);
            color *= Mathf.Lerp(.7f, 1f, seamT); // quilting seams
            height = Mathf.Clamp01(.4f + .3f * fold + .08f * thread + .5f * (weave - 1f)) * Mathf.Lerp(.6f, 1f, seamT);
            color.a = 1;
            return color;
        }

        // The font's own material is a GUI shader that draws on top of everything (ZTest Always), so the text on the
        // far face of a sign showed through the board and overlapped the near face. Text meshes use a depth-tested
        // transparent shader with the same glyph atlas instead; the atlas is refreshed when the dynamic font rebuilds it.
        private static Material signTextMaterial;
        private static Font signTextFont;
        internal static Material SignTextMaterial(Font font)
        {
            if (signTextMaterial != null && signTextFont == font) return signTextMaterial;
            var shader = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Transparent");
            if (shader == null) return font.material;
            signTextMaterial = new Material(shader) { name = "Survival sign text", mainTexture = font.material.mainTexture, hideFlags = HideFlags.HideAndDontSave };
            if (signTextFont == null) Font.textureRebuilt += rebuilt => { if (rebuilt == signTextFont && signTextMaterial != null) signTextMaterial.mainTexture = rebuilt.material.mainTexture; };
            signTextFont = font;
            return signTextMaterial;
        }
    }
}
