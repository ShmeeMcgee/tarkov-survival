using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using EFT;
using EFT.UI;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Light switch (Dec 3): look at a lantern, wall lantern, torch or campfire you built and press the door key to put
    // it out or light it again - a dark base at night is harder to spot. Lights have no collider worth aiming at (the
    // campfire has none at all), so the one you look at is picked by direction, like the bedroll prompt. Doused lights
    // stay out across reloads (lights-out.txt); turning the setting off lights them all again. A doused campfire gives no rest healing.
    internal static class LightSwitch
    {
        internal static ConfigEntry<bool> Enabled;
        private sealed class Lamp { internal GameObject Holder; internal Transform Root; internal string Kind; internal string Id; internal List<(Renderer renderer, Color lit)> Glow; }
        private static readonly List<Lamp> lamps = new List<Lamp>();
        private static readonly Color Dark = new Color(.07f, .06f, .05f);
        internal static int Toggles;   // QA counter
        internal static bool On => Enabled == null || Enabled.Value;

        // Lights you put out stay out across reloads and map changes (Dec 3): the ids of doused pieces, one per line.
        // Piece ids are unique, so one small file serves every character; picking a light up removes its id (Forget).
        private static HashSet<string> doused;
        private static string DousedPath => System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "lights-out.txt");
        private static HashSet<string> Doused()
        {
            if (doused != null) return doused;
            doused = new HashSet<string>(StringComparer.Ordinal);
            try { if (System.IO.File.Exists(DousedPath)) foreach (var line in System.IO.File.ReadAllLines(DousedPath)) if (line.Trim().Length > 0) doused.Add(line.Trim()); }
            catch (Exception) { }
            return doused;
        }
        private static void Remember(string id, bool lit)
        {
            if (string.IsNullOrEmpty(id)) return;
            var set = Doused();
            if (!(lit ? set.Remove(id) : set.Add(id))) return;
            try
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(DousedPath));
                string temp = DousedPath + ".tmp";
                System.IO.File.WriteAllLines(temp, set);
                if (System.IO.File.Exists(DousedPath)) System.IO.File.Delete(DousedPath);
                System.IO.File.Move(temp, DousedPath);
            }
            catch (Exception) { }
        }

        internal static void Register(GameObject holder, Transform root, string kind, string id)
        {
            if (holder == null || root == null) return;
            lamps.RemoveAll(lamp => lamp.Holder == null);
            var lamp = new Lamp { Holder = holder, Root = root, Kind = kind, Id = id };
            lamps.Add(lamp);
            try { if (On && !string.IsNullOrEmpty(id) && Doused().Contains(id)) Set(lamp, false); } catch (Exception) { }
        }

        // A light picked up with Demolish: its id never comes back, so drop it from the file (no-op for anything else).
        internal static void Forget(string id) { try { if (!string.IsNullOrEmpty(id) && Doused().Contains(id)) Remember(id, true); } catch (Exception) { } }

        internal static bool IsDoused(string id) =>!string.IsNullOrEmpty(id) && Doused().Contains(id);   // QA

        // The lamp straight ahead within reach: the light holder's spot for lanterns/torches, the ring for a campfire.
        internal static GameObject LookedAt(Camera camera, out bool lit, out string kind)
        {
            lit = false; kind = null;
            if (!On || camera == null) return null;
            var eye = camera.transform.position; var look = camera.transform.forward;
            Lamp best = null; float bestDot = .965f;   // about 15 degrees: a wall lantern beside a door does not take its key
            foreach (var lamp in lamps)
            {
                if (lamp.Holder == null) continue;
                var at = lamp.Holder.transform.position;
                if (lamp.Kind == "campfire") at += Vector3.down * .35f;
                var to = at - eye;
                if (to.sqrMagnitude > 3.2f * 3.2f) continue;
                float dot = Vector3.Dot(to.normalized, look);
                if (dot > bestDot) { bestDot = dot; best = lamp; }
            }
            if (best == null) return null;
            lit = best.Holder.activeSelf; kind = best.Kind;
            return best.Holder;
        }

        // True when the crosshair is on the light's own piece (a campfire's ring, a lantern's body).
        internal static bool Owns(GameObject holder, Transform hit)
        {
            if (holder == null || hit == null) return false;
            var lamp = lamps.Find(l => l.Holder == holder);
            return lamp != null && lamp.Root != null && hit.IsChildOf(lamp.Root);
        }

        // From the eye to the point the lamp is aimed at (the campfire's ring sits below its flame holder).
        internal static float Distance(GameObject holder, Camera camera)
        {
            var at = holder.transform.position;
            var lamp = lamps.Find(l => l.Holder == holder);
            if (lamp != null && lamp.Kind == "campfire") at += Vector3.down * .35f;
            return (at - camera.transform.position).magnitude;
        }

        internal static string Action(bool lit, string kind) =>
            kind == "campfire" ? (lit ? "Put out the fire" : "Light the fire")
            : kind == "torch" ? (lit ? "Put out the torch" : "Light the torch")
            : lit ? "Put out the lantern" : "Light the lantern";

        // Door key outside build mode. Returns true when it switched a light (so nothing else uses that key press).
        internal static bool TryToggle(Player player)
        {
            try
            {
                if (!On || player == null || player.HealthController?.IsAlive != true) return false;
                var holder = LookedAt(RaidAim.CameraFor(player), out bool lit, out string kind);
                if (holder == null) return false;
                var lamp = lamps.Find(l => l.Holder == holder);
                if (lamp == null) return false;
                Set(lamp, !lit);
                Remember(lamp.Id, !lit);
                Toggles++;
                SurvivalFeedback.Sound(lit ? EUISoundType.MenuDropdown : EUISoundType.MenuCheckBox);
                return true;
            }
            catch (Exception) { return false; }
        }

        private static void Set(Lamp lamp, bool lit)
        {
            if (lamp.Glow == null)
            {
                lamp.Glow = new List<(Renderer, Color)>();
                var block = new MaterialPropertyBlock();
                foreach (var renderer in lamp.Root.GetComponentsInChildren<Renderer>(true))
                {
                    string name = renderer.name;
                    if (name.IndexOf("Ember", StringComparison.OrdinalIgnoreCase) < 0 && name.IndexOf("coal", StringComparison.OrdinalIgnoreCase) < 0 &&
                        name.IndexOf("glass", StringComparison.OrdinalIgnoreCase) < 0 && name.IndexOf("wick", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (renderer.transform.IsChildOf(lamp.Holder.transform)) continue;   // the flame itself goes with the holder
                    renderer.GetPropertyBlock(block);
                    var colour = block.isEmpty ? (renderer.sharedMaterial != null && renderer.sharedMaterial.HasProperty("_Color") ? renderer.sharedMaterial.color : Color.white) : block.GetColor("_Color");
                    lamp.Glow.Add((renderer, colour));
                }
            }
            lamp.Holder.SetActive(lit);
            foreach (var (renderer, colour) in lamp.Glow)
            {
                if (renderer == null) continue;
                var block = new MaterialPropertyBlock();
                renderer.GetPropertyBlock(block);
                block.SetColor("_Color", lit ? colour : Dark);
                renderer.SetPropertyBlock(block);
            }
        }
    }
}
