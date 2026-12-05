using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Generator and power, building-plugin half (Dec 3): the world plugin runs the generators and writes the live list
    // (generators-power.txt: map|x|y|z|range|running|fuel seconds|max seconds) while you are on a map. Electric lamps
    // and the generator's status light read it here, at most once a second.
    internal static class PowerGrid
    {
        internal sealed class Source { internal string Map; internal Vector3 At; internal float Range; internal bool Running; internal double Fuel, Max, Unit; }
        private static List<Source> sources = new List<Source>();
        private static float nextRead; private static DateTime stamp;
        private static string PowerPath => Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "generators-power.txt");

        internal static IReadOnlyList<Source> Sources
        {
            get
            {
                if (Time.realtimeSinceStartup < nextRead) return sources;
                nextRead = Time.realtimeSinceStartup + 1f;
                try
                {
                    if (!File.Exists(PowerPath)) { sources = new List<Source>(); return sources; }
                    var now = File.GetLastWriteTimeUtc(PowerPath);
                    if (now == stamp) return sources;
                    var read = new List<Source>();
                    foreach (var line in File.ReadAllLines(PowerPath))
                    {
                        var f = line.Split('|');
                        if (f.Length < 7) continue;
                        float P(string s) => float.Parse(s, CultureInfo.InvariantCulture);
                        read.Add(new Source
                        {
                            Map = f[0], At = new Vector3(P(f[1]), P(f[2]), P(f[3])), Range = P(f[4]), Running = f[5] == "1",
                            Fuel = double.Parse(f[6], CultureInfo.InvariantCulture), Max = f.Length > 7 ? double.Parse(f[7], CultureInfo.InvariantCulture) : 0d,
                            Unit = f.Length > 8 ? double.Parse(f[8], CultureInfo.InvariantCulture) : 108d
                        });
                    }
                    sources = read; stamp = now;
                }
                catch (Exception) { }
                return sources;
            }
        }

        private static string Map()
        {
            try { return Comfort.Common.Singleton<GameWorld>.Instance?.LocationId ?? ""; } catch (Exception) { return ""; }
        }

        internal static bool Powered(Vector3 at)
        {
            string map = Map();
            return Sources.Any(s => s.Running && s.Map == map && (s.At - at).sqrMagnitude <= s.Range * s.Range);
        }

        // The generator whose spot is nearest the point (within 1.5 m), on this map.
        internal static Source At(Vector3 point)
        {
            string map = Map();
            return Sources.Where(s => s.Map == map && (s.At - point).sqrMagnitude <= 1.5f * 1.5f).OrderBy(s => (s.At - point).sqrMagnitude).FirstOrDefault();
        }

        internal static string Hours(double seconds)
        {
            int minutes = (int)Math.Ceiling(seconds / 60d);
            return minutes >= 60 ? minutes / 60 + " h " + (minutes % 60).ToString("00") + " min" : minutes + " min";
        }

        internal static bool CarriesFuel(Player player)
        {
            try
            {
                return player.InventoryController.Inventory.Equipment.GetAllItems().Any(item => item != null &&
                    (item.TemplateId.ToString() == "5d1b36a186f7742523398433" || item.TemplateId.ToString() == "5d1b371186f774253763a656") &&
                    (item as EFT.InventoryLogic.BarterItem)?.ResourceHolderComponent?.Value >= 1f);
            }
            catch (Exception) { return false; }
        }
    }

    // On an electric lamp's root: the light and the bulb's glow follow the power, checked once a second.
    internal sealed class PoweredLamp : MonoBehaviour
    {
        internal Light Lamp; internal Renderer Bulb; internal Vector3 At;
        private float next; private int state = -1;
        private static readonly Color Lit = new Color(1f, .96f, .86f), Dark = new Color(.12f, .12f, .11f);
        internal static int LitCount;   // QA: lamps lit right now
        private void Update()
        {
            if (Time.realtimeSinceStartup < next) return;
            next = Time.realtimeSinceStartup + 1f;
            bool on = PowerGrid.Powered(At);
            if ((on ? 1 : 0) == state) return;
            if (state == 1) LitCount--;
            state = on ? 1 : 0;
            if (on) LitCount++;
            if (Lamp != null) Lamp.enabled = on;
            Tint(Bulb, on ? Lit : Dark);
        }
        private void OnDestroy() { if (state == 1) LitCount--; }
        internal static void Tint(Renderer renderer, Color colour)
        {
            if (renderer == null) return;
            var block = new MaterialPropertyBlock(); renderer.GetPropertyBlock(block); block.SetColor("_Color", colour); renderer.SetPropertyBlock(block);
        }
    }

    // On a generator's root: its small status light is green while it runs, red when it has fuel but is off, dark when empty.
    internal sealed class GeneratorStatus : MonoBehaviour
    {
        internal Renderer Light; internal Vector3 At;
        private float next;
        private void Update()
        {
            if (Time.realtimeSinceStartup < next) return;
            next = Time.realtimeSinceStartup + 1f;
            var source = PowerGrid.At(At);
            PoweredLamp.Tint(Light, source == null || source.Fuel <= 0 ? new Color(.1f, .1f, .09f) : source.Running ? new Color(.2f, .95f, .3f) : new Color(.85f, .2f, .12f));
        }
    }
}
