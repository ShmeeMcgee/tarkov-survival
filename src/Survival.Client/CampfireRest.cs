using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.Ballistics;
using EFT.HealthSystem;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Resting by your own campfire (Dec 2): stand within a few steps of a campfire you built, stay out of trouble for a
    // little while, and your wounds slowly mend - one point every second and a half on the worst-hurt body part.
    // It does not stop bleeding, set a fracture or bring back a blacked-out limb; that still takes medical items.
    internal static class CampfireRest
    {
        internal static BepInEx.Configuration.ConfigEntry<bool> Enabled;
        private const float Reach = 3.5f, PointsPerTick = 1f;
        // Edition balance (Dec 3): Soft mends a point every 1.5 s after 20 calm seconds, all the way up. The standard
        // (hardcore) edition mends a point every 4 s after 30 calm seconds and only up to 60% of each body part -
        // the fire takes the edge off, medical items still do the real work.
        private static float CalmSeconds => SurvivalProfile.IsSoft ? 20f : 30f;
        private static float TickSeconds => SurvivalProfile.IsSoft ? 1.5f : 4f;
        internal static float Ceiling => SurvivalProfile.IsSoft ? 1f : .6f;
        private static readonly EBodyPart[] Parts = { EBodyPart.Head, EBodyPart.Chest, EBodyPart.Stomach, EBodyPart.LeftArm, EBodyPart.RightArm, EBodyPart.LeftLeg, EBodyPart.RightLeg };
        private static readonly List<Transform> fires = new List<Transform>();
        private static float nextCheck, nextTick, lastHurt = -999f, lastTotal = -1f, shownSince = -1f, nextToast;
        private static bool resting, mending, capped;
        private static float current, maximum;
        private static GUIStyle title, line;
        internal static int Mended;            // QA: points given back
        internal static bool Resting => resting;

        internal static void Register(Transform fire) { if (fire != null) fires.Add(fire); }

        // Seasons (Dec 7): a lit campfire you built within reach of these feet keeps the winter cold off.
        internal static bool NearFire(Vector3 feet, float reach)
        {
            fires.RemoveAll(fire => fire == null);
            foreach (var fire in fires)
                if (fire.gameObject.activeInHierarchy && (fire.position - feet).sqrMagnitude <= reach * reach && Mathf.Abs(fire.position.y - feet.y) < 3f) return true;
            return false;
        }

        internal static void Update()
        {
            if (Time.time < nextCheck) return;
            nextCheck = Time.time + .5f;
            bool was = resting;
            resting = false; mending = false;
            if (Enabled != null && !Enabled.Value) return;
            var player = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.MainPlayer : null;
            if (player == null || !(player.HealthController is ActiveHealthController health) || !health.IsAlive) { lastTotal = -1f; return; }
            fires.RemoveAll(fire => fire == null);
            float total = 0f, most = 0f; maximum = 0f;
            EBodyPart worst = EBodyPart.Chest; bool found = false; float ceiling = Ceiling; capped = false;
            foreach (var part in Parts)
            {
                var value = health.GetBodyPartHealth(part, false);
                total += value.Current; maximum += value.Maximum;
                float missing = value.Maximum * ceiling - value.Current;
                if (value.Current > 0f && missing > most) { most = missing; worst = part; found = true; }
                if (ceiling < 1f && value.Current > 0f && value.Current < value.Maximum - .5f && missing < .5f) capped = true;
            }
            current = total;
            if (lastTotal >= 0f && total < lastTotal - .01f) lastHurt = Time.time;
            lastTotal = total;
            var feet = player.Position;
            foreach (var fire in fires)
                if (fire.gameObject.activeInHierarchy && (fire.position - feet).sqrMagnitude <= Reach * Reach && Mathf.Abs(fire.position.y - feet.y) < 2.5f) { resting = true; break; }
            if (!resting) { shownSince = -1f; return; }
            if (!was)
            {
                shownSince = Time.time; nextTick = Time.time + TickSeconds;
                if (Time.time >= nextToast) { nextToast = Time.time + 120f; SurvivalFeedback.Report("Resting by your fire. Stay close and your wounds slowly mend."); }
            }
            bool calm = Time.time - lastHurt >= CalmSeconds;
            mending = calm && found && most >= .5f;
            if (!mending || Time.time < nextTick) return;
            nextTick = Time.time + TickSeconds;
            try
            {
                var info = default(DamageInfo);
                if (Enum.TryParse("Medicine", out EDamageType medicine)) info.DamageType = medicine;
                float give = Mathf.Min(PointsPerTick, most);
                health.ChangeHealth(worst, give, info);
                Mended += Mathf.RoundToInt(give);
                lastTotal = -1f;   // our own change is not "being hurt"
            }
            catch (Exception) { mending = false; }
        }

        // Called from the building plugin's OnGUI: a small plate low on the screen while you are at the fire.
        internal static void Draw()
        {
            if (!resting || shownSince < 0f) return;
            if (title == null)
            {
                title = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
                line = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter };
            }
            float scale = Screen.height / 1080f, alpha = Mathf.Clamp01((Time.time - shownSince) / .6f);
            title.fontSize = Mathf.RoundToInt(17 * scale); line.fontSize = Mathf.RoundToInt(14 * scale);
            var plate = new Rect(Screen.width * .5f - 210 * scale, Screen.height - 196 * scale, 420 * scale, 62 * scale);
            var previous = GUI.color;
            GUI.color = new Color(0, 0, 0, .55f * alpha);
            GUI.DrawTexture(plate, Texture2D.whiteTexture);
            GUI.color = new Color(1f, .62f, .25f, alpha);
            GUI.DrawTexture(new Rect(plate.x, plate.y, plate.width, 2 * scale), Texture2D.whiteTexture);
            GUI.color = new Color(1f, .8f, .5f, alpha);
            GUI.Label(new Rect(plate.x, plate.y + 6 * scale, plate.width, 26 * scale), "RESTING BY THE FIRE", title);
            GUI.color = new Color(.88f, .85f, .78f, alpha);
            string text = mending ? "Wounds mending   " + Mathf.FloorToInt(current) + " / " + Mathf.RoundToInt(maximum)
                : current >= maximum - .5f ? "You are in good health"
                : Time.time - lastHurt < CalmSeconds ? "Catch your breath - mending starts once things are calm"
                : capped ? "Rest has done what it can - the rest needs medical items"
                : "The rest needs medical items";
            GUI.Label(new Rect(plate.x, plate.y + 32 * scale, plate.width, 24 * scale), text, line);
            GUI.color = previous;
        }
    }
}
