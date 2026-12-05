using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.Rendering;

namespace TarkovSurvival.Client
{
    // Bespoke trader bodies (2026-11-23). Each trader can ship <plugin>/traders/<Name>.tsm plus PNG
    // textures, built in Blender from MakeHuman (MPFB) parts by tools/traders/build_trader_model.py. The mesh is
    // skinned to the native figure's own animated skeleton (same bone names, bind poses shipped in the file), so
    // the trader keeps the native idle animation while showing the custom body. Native body renderers are hidden
    // only after the custom one is built; any failure leaves the native outfit visible.
    internal static class CustomTraderModels
    {
        private sealed class Model
        {
            public string[] Bones;
            public Matrix4x4[] Rest;
            public Mesh Mesh;
            public Texture2D[] Textures;
            public bool[] Alpha;
            public RealTraderLooks.Look Look;   // real trader look converted on this PC (null: the mod's own model)
            public Material[] Materials;
        }
        private static int cacheGeneration;

        private static readonly Dictionary<string, Model> cache = new Dictionary<string, Model>(StringComparer.OrdinalIgnoreCase);
        private static Texture2D matteSpec;
        private static bool loggedTemplate;
        internal static bool Enabled = true;

        internal static string Folder => Path.Combine(Path.GetDirectoryName(typeof(CustomTraderModels).Assembly.Location), "traders");

        internal static bool TryApply(TraderSpot spot, Transform poser, ManualLogSource log)
        {
            if (!Enabled || poser == null) return false;
            try
            {
                var model = Load(spot.Name, log);
                if (model == null) return false;
                var byName = new Dictionary<string, Transform>();
                foreach (var t in poser.GetComponentsInChildren<Transform>(true)) if (!byName.ContainsKey(t.name)) byName[t.name] = t;
                var bones = new Transform[model.Bones.Length];
                for (int i = 0; i < bones.Length; i++)
                    if (!byName.TryGetValue(model.Bones[i], out bones[i])) { log.LogWarning(spot.Name + " custom model: native skeleton has no bone " + model.Bones[i] + "; native outfit kept."); return false; }

                var nativeRenderers = poser.GetComponentsInChildren<Renderer>(true)
                    .Where(r => (r is SkinnedMeshRenderer || r is MeshRenderer) && !(byName.TryGetValue("BootShadow", out var shadow) && r.transform.IsChildOf(shadow))).ToList();
                var template = nativeRenderers.OfType<SkinnedMeshRenderer>().Select(r => r.sharedMaterial).FirstOrDefault(m => m != null && m.HasProperty("_MainTex"));

                var holder = new GameObject("Survival custom trader body " + spot.Name);
                holder.layer = poser.gameObject.layer;
                holder.transform.SetParent(poser, false);
                var renderer = holder.AddComponent<SkinnedMeshRenderer>();
                renderer.sharedMesh = model.Mesh;
                renderer.bones = bones;
                renderer.rootBone = byName.TryGetValue("Base HumanPelvis", out var pelvis) ? pelvis : bones[0];
                renderer.updateWhenOffscreen = true;
                renderer.shadowCastingMode = ShadowCastingMode.On;
                if (model.Look != null && model.Materials == null) model.Materials = RealTraderLooks.Materials(model.Look, template, spot.Name, log);
                renderer.sharedMaterials = model.Materials ?? Enumerable.Range(0, model.Textures.Length).Select(i => MaterialFor(template, model.Textures[i], model.Alpha[i], spot.Name + " " + i)).ToArray();

                foreach (var native in nativeRenderers) native.enabled = false;
                if (template != null && !loggedTemplate)
                {
                    loggedTemplate = true;
                    var details = new List<string>();
                    for (int i = 0; i < template.shader.GetPropertyCount(); i++)
                    {
                        string name = template.shader.GetPropertyName(i);
                        var type = template.shader.GetPropertyType(i);
                        if (type == ShaderPropertyType.Float || type == ShaderPropertyType.Range) details.Add(name + "=" + template.GetFloat(name));
                        else if (type == ShaderPropertyType.Color) details.Add(name + "=" + template.GetColor(name));
                        else if (type == ShaderPropertyType.Vector) details.Add(name + "=" + template.GetVector(name));
                    }
                    log.LogInfo("Trader template material " + template.shader.name + ": " + string.Join(", ", details));
                }
                log.LogInfo(spot.Name + (model.Look != null ? " real look applied: " : " custom model applied: ") + model.Mesh.vertexCount + " vertices, " + model.Textures.Length + " materials, template shader " + (template == null ? "none" : template.shader.name) + ".");
                return true;
            }
            catch (Exception error)
            {
                log.LogWarning(spot.Name + " custom model failed; native outfit kept: " + error.Message);
                return false;
            }
        }

        // One material per texture/cutout/shader for the whole session: camps are re-dressed on every map load, and a new
        // copy each time would pile up (materials are assets; unloading a map does not free them).
        private static readonly Dictionary<string, Material> materialCache = new Dictionary<string, Material>(StringComparer.Ordinal);

        private static Material MaterialFor(Material template, Texture2D texture, bool alpha, string name)
        {
            string key = (texture != null ? texture.GetInstanceID() : 0) + "|" + alpha + "|" + (template != null && template.shader != null ? template.shader.name : "-");
            if (materialCache.TryGetValue(key, out var reused) && reused != null) return reused;
            var made = CreateMaterialFor(template, texture, alpha, name);
            materialCache[key] = made;
            return made;
        }

        private static Material CreateMaterialFor(Material template, Texture2D texture, bool alpha, string name)
        {
            Material material = null;
            if (alpha)
            {
                foreach (var shaderName in new[] { "Legacy Shaders/Transparent/Cutout/Bumped Diffuse", "Legacy Shaders/Transparent/Cutout/Diffuse", "Transparent/Cutout/Diffuse", "Unlit/Transparent Cutout" })
                {
                    var shader = Shader.Find(shaderName);
                    if (shader == null) continue;
                    material = new Material(shader);
                    if (material.HasProperty("_Cutoff")) material.SetFloat("_Cutoff", .45f);
                    break;
                }
            }
            if (material == null)
            {
                material = template != null ? new Material(template) : new Material(Shader.Find("Standard") ?? Shader.Find("Diffuse"));
                if (material.HasProperty("_BumpMap")) material.SetTexture("_BumpMap", null);
                if (material.HasProperty("_DecalsTex")) material.SetTexture("_DecalsTex", null);
                if (material.HasProperty("_TintMask")) material.SetTexture("_TintMask", null);
                if (material.HasProperty("_SpecMap")) material.SetTexture("_SpecMap", MatteSpec());
                if (material.HasProperty("_Color")) material.SetColor("_Color", Color.white);
            }
            material.name = "Survival trader " + name;
            material.mainTexture = texture;
            if (material.HasProperty("_MainTex")) material.SetTexture("_MainTex", texture);
            return material;
        }

        private static Texture2D MatteSpec()
        {
            if (matteSpec != null) return matteSpec;
            matteSpec = new Texture2D(4, 4, TextureFormat.RGBA32, false) { name = "Survival trader matte spec", hideFlags = HideFlags.DontUnloadUnusedAsset };
            var pixels = Enumerable.Repeat(new Color(.12f, .12f, .12f, .18f), 16).ToArray();
            matteSpec.SetPixels(pixels); matteSpec.Apply();
            return matteSpec;
        }

        private static Model Load(string trader, ManualLogSource log)
        {
            if (cacheGeneration != RealTraderLooks.Generation) { cache.Clear(); cacheGeneration = RealTraderLooks.Generation; }
            if (cache.TryGetValue(trader, out var cached)) return cached;
            Model model = null;
            if (RealTraderLooks.Has(trader))
            {
                try { model = Parse(trader, Path.Combine(RealTraderLooks.Folder, trader + ".tsm"), RealTraderLooks.ReadLook(trader)); }
                catch (Exception error) { log.LogWarning(trader + " real look could not load (" + error.Message + "); the mod's model is used."); }
            }
            string file = Path.Combine(Folder, trader + ".tsm");
            if (model == null && File.Exists(file)) model = Parse(trader, file, null, log);
            cache[trader] = model;
            return model;
        }

        private static Model Parse(string trader, string file, RealTraderLooks.Look look, ManualLogSource log = null)
        {
            using (var reader = new BinaryReader(File.OpenRead(file)))
            {
                if (new string(reader.ReadChars(4)) != "TSM1" || reader.ReadUInt32() != 1) throw new InvalidDataException("not a TSM1 v1 model");
                string Text() { int length = reader.ReadUInt16(); return System.Text.Encoding.UTF8.GetString(reader.ReadBytes(length)); }
                var model = new Model { Look = look };
                int boneCount = (int)reader.ReadUInt32();
                if (boneCount <= 0 || boneCount > 256) throw new InvalidDataException("bad bone count");
                model.Bones = new string[boneCount]; model.Rest = new Matrix4x4[boneCount];
                for (int i = 0; i < boneCount; i++)
                {
                    model.Bones[i] = Text();
                    var m = new Matrix4x4();
                    for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) m[r, c] = reader.ReadSingle();
                    model.Rest[i] = m;
                }
                int vertexCount = (int)reader.ReadUInt32();
                if (vertexCount <= 0 || vertexCount > 400000) throw new InvalidDataException("bad vertex count");
                var positions = new Vector3[vertexCount]; var normals = new Vector3[vertexCount]; var uvs = new Vector2[vertexCount]; var weights = new BoneWeight[vertexCount];
                for (int i = 0; i < vertexCount; i++) positions[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                for (int i = 0; i < vertexCount; i++) normals[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                for (int i = 0; i < vertexCount; i++) uvs[i] = new Vector2(reader.ReadSingle(), reader.ReadSingle());
                for (int i = 0; i < vertexCount; i++)
                {
                    int a = reader.ReadUInt16(), b = reader.ReadUInt16(), c = reader.ReadUInt16(), d = reader.ReadUInt16();
                    if (a >= boneCount || b >= boneCount || c >= boneCount || d >= boneCount) throw new InvalidDataException("bad bone index");
                    weights[i] = new BoneWeight { boneIndex0 = a, boneIndex1 = b, boneIndex2 = c, boneIndex3 = d,
                        weight0 = reader.ReadSingle(), weight1 = reader.ReadSingle(), weight2 = reader.ReadSingle(), weight3 = reader.ReadSingle() };
                }
                int subCount = (int)reader.ReadUInt32();
                if (subCount <= 0 || subCount > 32) throw new InvalidDataException("bad submesh count");
                var mesh = new Mesh { name = "Survival trader " + trader, indexFormat = vertexCount > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16, hideFlags = HideFlags.DontUnloadUnusedAsset };
                mesh.vertices = positions; mesh.normals = normals; mesh.uv = uvs; mesh.boneWeights = weights;
                mesh.bindposes = model.Rest.Select(rest => rest.inverse).ToArray();
                mesh.subMeshCount = subCount;
                model.Textures = new Texture2D[subCount]; model.Alpha = new bool[subCount];
                for (int s = 0; s < subCount; s++)
                {
                    Text();
                    string texture = Text();
                    model.Alpha[s] = reader.ReadByte() != 0;
                    int indexCount = (int)reader.ReadUInt32();
                    var indices = new int[indexCount];
                    for (int i = 0; i < indexCount; i++) { indices[i] = (int)reader.ReadUInt32(); if (indices[i] >= vertexCount) throw new InvalidDataException("bad index"); }
                    mesh.SetTriangles(indices, s);
                    model.Textures[s] = look != null ? null : LoadTexture(Path.Combine(Folder, texture), log, model.Alpha[s]);
                }
                mesh.RecalculateBounds();
                mesh.RecalculateTangents();
                model.Mesh = mesh;
                if (look != null && look.Submeshes.Length != subCount) throw new InvalidDataException("the look has " + look.Submeshes.Length + " materials for " + subCount + " submeshes");
                return model;
            }
        }

        // The native character shader (p0/Reflective/Bumped Specular) treats the diffuse alpha as its reflection
        // mask; an opaque PNG (alpha 1) made every custom trader look chrome-white. Opaque parts get alpha 0.
        private static Texture2D LoadTexture(string file, ManualLogSource log, bool keepAlpha)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = Path.GetFileNameWithoutExtension(file), hideFlags = HideFlags.DontUnloadUnusedAsset };
            if (string.IsNullOrEmpty(Path.GetFileName(file)) || !File.Exists(file) || !ImageConversion.LoadImage(texture, File.ReadAllBytes(file)))
            {
                log.LogWarning("Trader texture missing: " + file);
                texture.SetPixels(Enumerable.Repeat(new Color(.55f, .5f, .45f), 4).ToArray()); texture.Apply();
            }
            if (!keepAlpha)
            {
                var pixels = texture.GetPixels32();
                for (int i = 0; i < pixels.Length; i++) pixels[i].a = 0;
                texture.SetPixels32(pixels);
                texture.Apply(true, false);
            }
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.anisoLevel = 4;
            return texture;
        }
    }
}
