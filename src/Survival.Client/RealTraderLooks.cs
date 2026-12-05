using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using BepInEx.Configuration;
using BepInEx.Logging;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Real trader looks (Dec 3 2026). The traders' real outfits belong to Battlestate, so the mod never ships them:
    // on first start it finds the player's OWN live EFT install (BSG launcher registry entry) and runs the bundled
    // converter (trader-looks/real_trader_looks.py on a private Python) once, in the background, which writes
    // traders/real/<Trader>.tsm + .look.json + raw textures on this PC only. CustomTraderModels then prefers those
    // files; without them (no live install, switched off, a trader that failed) the mod's own models stay.
    internal static class RealTraderLooks
    {
        private const int ConverterVersion = 1;
        private static ConfigEntry<bool> enabled;
        private static ManualLogSource log;
        private static volatile int generation;
        private static Process running;

        internal static bool On => enabled == null || enabled.Value;
        internal static int Generation => generation;
        internal static string Folder => Path.Combine(CustomTraderModels.Folder, "real");
        private static string PluginFolder => Path.GetDirectoryName(typeof(RealTraderLooks).Assembly.Location);

        internal static void Start(ConfigFile config, ManualLogSource logger)
        {
            log = logger;
            enabled = config.Bind("Traders", "RealTraderLooks", true,
                "Dress the traders in their real Tarkov outfits. They are converted once, on this PC, from your own live Escape from Tarkov install (read only; nothing is downloaded or shared). Off, or with no live install, the traders use the mod's own models.");
            enabled.SettingChanged += (_, __) => generation++;
            if (!enabled.Value) return;
            try { Ensure(); }
            catch (Exception error) { log.LogWarning("Real trader looks: " + error.Message + " The mod's trader models are used."); }
        }

        private static void Ensure()
        {
            string live = FindLiveClient();
            if (live == null) { log.LogInfo("Real trader looks: no live Escape from Tarkov install found; the mod's trader models are used."); return; }
            string key = ClientKey(live);
            if (StampMatches(Path.Combine(Folder, "real-looks.json"), key))
            {
                log.LogInfo("Real trader looks ready (" + Folder + ").");
                return;
            }
            string attempt = Folder + ".attempt.json";
            // A run that ended without converting anything leaves real.failed.log: don't retry that client build every
            // start. An interrupted run (game or PC closed meanwhile) leaves no log and simply runs again.
            if (StampMatches(attempt, key) && File.Exists(Folder + ".failed.log"))
            {
                log.LogInfo("Real trader looks: the last conversion of this client did not finish (see " + Folder + ".failed.log); delete " + attempt + " to try again.");
                return;
            }
            string tool = Path.Combine(PluginFolder, "trader-looks");
            string python = Path.Combine(tool, "python", "python.exe"), script = Path.Combine(tool, "real_trader_looks.py");
            if (!File.Exists(python) || !File.Exists(script)) { log.LogWarning("Real trader looks: the converter is missing from " + tool + "; the mod's trader models are used."); return; }
            File.WriteAllText(attempt, new JObject { ["converter"] = ConverterVersion, ["client"] = key }.ToString());
            var info = new ProcessStartInfo(python, "-I -B \"" + script + "\" --eft \"" + live + "\" --out \"" + Folder + "\" --client-key \"" + key + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = tool,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            running = new Process { StartInfo = info, EnableRaisingEvents = true };
            running.OutputDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) log.LogInfo("Real trader looks: " + e.Data); };
            running.ErrorDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data) && !e.Data.StartsWith("  ")) log.LogWarning("Real trader looks: " + e.Data); };
            running.Exited += (_, __) =>
            {
                int code = -1;
                try { code = running.ExitCode; } catch (Exception) { }
                if (code == 0)
                {
                    try { File.Delete(attempt); } catch (Exception) { }
                    generation++;
                    log.LogInfo("Real trader looks converted; traders wear them from the next camp you load.");
                }
                else log.LogWarning("Real trader looks: the converter stopped (" + code + "); the mod's trader models stay.");
            };
            running.Start();
            try { running.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception) { }
            running.BeginOutputReadLine();
            running.BeginErrorReadLine();
            log.LogInfo("Real trader looks: converting the traders from your live install at " + live + " (one time, about a minute, in the background).");
        }

        private static string FindLiveClient()
        {
            string game = Normal(BepInEx.Paths.GameRootPath);
            foreach (var path in new[] { @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\EscapeFromTarkov", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\EscapeFromTarkov" })
            {
                try
                {
                    using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(path))
                    {
                        string dir = key?.GetValue("InstallLocation") as string;
                        if (string.IsNullOrEmpty(dir)) continue;
                        dir = dir.Trim().Trim('"');
                        if (!File.Exists(Path.Combine(dir, "EscapeFromTarkov_Data", "globalgamemanagers"))) continue;
                        if (Normal(dir) == game) continue; // SPT's own copy of the client never has the trader scenes
                        return dir;
                    }
                }
                catch (Exception) { }
            }
            return null;
        }

        private static string Normal(string dir)
        {
            try { return Path.GetFullPath(dir).TrimEnd('\\', '/').ToLowerInvariant(); } catch (Exception) { return dir ?? ""; }
        }

        // Changes whenever BSG patches the client: re-run then.
        private static string ClientKey(string live)
        {
            var file = new FileInfo(Path.Combine(live, "EscapeFromTarkov_Data", "globalgamemanagers"));
            return "v" + ConverterVersion + "-" + file.Length + "-" + file.LastWriteTimeUtc.Ticks;
        }

        private static bool StampMatches(string file, string key)
        {
            try { return File.Exists(file) && (string)JObject.Parse(File.ReadAllText(file))["client"] == key; }
            catch (Exception) { return false; }
        }

        internal static bool Has(string trader) => On && File.Exists(Path.Combine(Folder, trader + ".tsm")) && File.Exists(Path.Combine(Folder, trader + ".look.json"));

        // ---------------------------------------------------------------- materials

        private static readonly Dictionary<string, Texture2D> textures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);

        internal sealed class Look
        {
            public JObject[] Submeshes;
        }

        internal static Look ReadLook(string trader)
        {
            var root = JObject.Parse(File.ReadAllText(Path.Combine(Folder, trader + ".look.json")));
            return new Look { Submeshes = ((JArray)root["submeshes"]).Cast<JObject>().ToArray() };
        }

        internal static Texture2D MainTexture(Look look, int submesh)
        {
            if (look == null || submesh >= look.Submeshes.Length) return null;
            return TextureFor(look.Submeshes[submesh]["textures"]?["_MainTex"] as JObject);
        }

        // Each submesh gets its original material when the shader exists in this (older) client; otherwise cut-out
        // parts (hair, lenses) use a legacy cutout shader and the rest the native body shader the figure wears,
        // both with the original textures.
        internal static Material[] Materials(Look look, Material template, string trader, ManualLogSource logger)
        {
            int original = 0, body = 0, cutout = 0;
            var result = new Material[look.Submeshes.Length];
            for (int i = 0; i < result.Length; i++)
            {
                var entry = look.Submeshes[i];
                bool isCutout = (bool?)entry["cutout"] ?? false;
                var shader = Shader.Find((string)entry["shader"] ?? "");
                Material material;
                bool own = shader != null && shader.isSupported;
                if (own) { material = new Material(shader); original++; }
                else if (isCutout && (shader = FirstShader("Legacy Shaders/Transparent/Cutout/Bumped Diffuse", "Legacy Shaders/Transparent/Cutout/Diffuse", "Transparent/Cutout/Diffuse")) != null)
                { material = new Material(shader); cutout++; }
                else
                {
                    material = template != null ? new Material(template) : new Material(Shader.Find("Standard"));
                    foreach (var name in new[] { "_DecalsTex", "_TintMask", "_SpecMap", "_BumpMap" }) if (material.HasProperty(name)) material.SetTexture(name, null);
                    body++;
                }
                material.name = "Survival real trader " + trader + " " + ((string)entry["name"] ?? i.ToString());
                if (entry["floats"] is JObject floats)
                    foreach (var p in floats.Properties()) if (material.HasProperty(p.Name)) material.SetFloat(p.Name, (float)p.Value);
                if (entry["colors"] is JObject colors)
                    foreach (var p in colors.Properties())
                    {
                        if (!material.HasProperty(p.Name)) continue;
                        var c = (JArray)p.Value;
                        material.SetColor(p.Name, new Color((float)c[0], (float)c[1], (float)c[2], (float)c[3]));
                    }
                if (entry["textures"] is JObject texs)
                    foreach (var p in texs.Properties())
                    {
                        if (!material.HasProperty(p.Name) || !(p.Value is JObject t)) continue;
                        var texture = TextureFor(t);
                        if (texture == null) continue;
                        material.SetTexture(p.Name, texture);
                        if (t["scale"] is JArray s) material.SetTextureScale(p.Name, new Vector2((float)s[0], (float)s[1]));
                        if (t["offset"] is JArray o) material.SetTextureOffset(p.Name, new Vector2((float)o[0], (float)o[1]));
                    }
                if (own && entry["keywords"] is JArray keywords) material.shaderKeywords = keywords.Select(k => (string)k).ToArray();
                if (!own)
                {
                    // Tints tuned for the original shader (dark hair colour, etc.) would blacken the stand-in shader.
                    if (material.HasProperty("_Color")) material.SetColor("_Color", Color.white);
                    if (isCutout && material.HasProperty("_Cutoff")) material.SetFloat("_Cutoff", .45f);
                }
                result[i] = material;
            }
            logger.LogInfo(trader + " real look: " + result.Length + " materials (" + original + " on their original shader, " + body + " on the body shader, " + cutout + " cut-out).");
            return result;
        }

        private static Shader FirstShader(params string[] names)
        {
            foreach (var name in names) { var s = Shader.Find(name); if (s != null) return s; }
            return null;
        }

        private static Texture2D TextureFor(JObject t)
        {
            string file = (string)t?["file"];
            if (string.IsNullOrEmpty(file)) return null;
            if (textures.TryGetValue(file, out var cached)) return cached;
            Texture2D texture = null;
            try
            {
                var format = (TextureFormat)(int)t["format"];
                if (!SystemInfo.SupportsTextureFormat(format)) throw new NotSupportedException("format " + format + " not supported");
                texture = new Texture2D((int)t["width"], (int)t["height"], format, Math.Max(1, (int?)t["mips"] ?? 1), (bool?)t["linear"] ?? false)
                { name = Path.GetFileNameWithoutExtension(file), hideFlags = HideFlags.DontUnloadUnusedAsset, anisoLevel = 4 };
                texture.LoadRawTextureData(File.ReadAllBytes(Path.Combine(Folder, "textures", file)));
                texture.Apply(false, true);
            }
            catch (Exception error)
            {
                log?.LogWarning("Real trader texture " + file + " could not load: " + error.Message);
                if (texture != null) UnityEngine.Object.Destroy(texture);
                texture = null;
            }
            textures[file] = texture;
            return texture;
        }
    }
}
