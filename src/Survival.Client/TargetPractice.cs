using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.Ballistics;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // The practice target answers when you shoot it (Dec 2): a short readout under the crosshair says what you hit and
    // from how far - "BULLSEYE  43 m". The board's ballistic shadow (BaseBallistics) already carries the game's own
    // BallisticCollider; this listens to its hit event. The bullet holes on the paint are the game's own decals.
    internal static class TargetPractice
    {
        private static readonly HashSet<int> watched = new HashSet<int>();
        private static string readout, detail;
        private static float readoutUntil;
        private static bool bull;
        private static GUIStyle big, small;
        internal static int Hits, Bullseyes;   // QA counters
        internal static string LastReadout;    // QA

        // board: the solid "Target board" part of a built practice target, once it has its ballistic shadow.
        internal static void Watch(GameObject board)
        {
            try
            {
                if (board == null || !watched.Add(board.GetInstanceID())) return;
                var shadow = board.transform.Find(BaseBallistics.ShadowName);
                var ballistic = shadow == null ? null : shadow.GetComponent<BallisticCollider>();
                if (ballistic == null) { watched.Remove(board.GetInstanceID()); return; }
                var state = board.AddComponent<Board>();
                ballistic.OnHitAction += state.Hit;
            }
            catch (Exception) { }
        }

        private sealed class Board : MonoBehaviour
        {
            private int hits;

            internal void Hit(DamageInfo info)
            {
                try
                {
                    var root = transform.parent;
                    Transform centre = null;
                    if (root != null) foreach (Transform child in root) if (child.name == "Target centre") { centre = child; break; }
                    var point = info.HitPoint;
                    // How far from the middle, measured the way the face is painted (squares): the larger of sideways and up/down.
                    float off = 1f;
                    if (centre != null)
                    {
                        var size = centre.lossyScale;
                        var depth = Mathf.Abs(size.x) < Mathf.Abs(size.z) ? centre.right : centre.forward;
                        var flat = Vector3.ProjectOnPlane(point - centre.position, depth);
                        off = Mathf.Max(Mathf.Abs(flat.y), new Vector2(flat.x, flat.z).magnitude);
                    }
                    var origin = info.MasterOrigin;
                    var player = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.MainPlayer : null;
                    if (origin == Vector3.zero && player != null) origin = player.Position + Vector3.up * 1.5f;
                    bool mine = player != null && (origin - player.Position).sqrMagnitude < 16f;
                    hits++; Hits++;
                    if (!mine) return;
                    float metres = Vector3.Distance(origin, point);
                    bull = off <= .068f;
                    if (bull) Bullseyes++;
                    readout = (bull ? "BULLSEYE" : off <= .115f ? "INNER RING" : off <= .205f ? "OUTER RING" : "ON THE BOARD") + "   " + metres.ToString(metres < 10f ? "F1" : "F0") + " m";
                    detail = hits == 1 ? "First hit on this target" : hits + " hits on this target";
                    readoutUntil = Time.realtimeSinceStartup + 2.6f;
                    LastReadout = readout;
                    if (bull) SurvivalFeedback.Sound(EFT.UI.EUISoundType.QuestSubTrackComplete);
                }
                catch (Exception) { }
            }
        }

        // Called from the building plugin's OnGUI.
        internal static void Draw()
        {
            float left = readoutUntil - Time.realtimeSinceStartup;
            if (left <= 0f || string.IsNullOrEmpty(readout)) return;
            if (big == null)
            {
                big = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 26, fontStyle = FontStyle.Bold };
                small = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 15 };
            }
            float alpha = Mathf.Clamp01(left / .6f);
            float scale = Screen.height / 1080f;
            big.fontSize = Mathf.RoundToInt(30 * scale); small.fontSize = Mathf.RoundToInt(16 * scale);
            // Above the crosshair: below it the readout landed on the weapon when aiming down sights.
            var area = new Rect(Screen.width * .5f - 300 * scale, Screen.height * .5f - 250 * scale, 600 * scale, 40 * scale);
            var previous = GUI.color;
            GUI.color = new Color(0, 0, 0, .5f * alpha);
            GUI.DrawTexture(new Rect(Screen.width * .5f - 190 * scale, area.y - 8 * scale, 380 * scale, 78 * scale), Texture2D.whiteTexture);
            GUI.color = new Color(0, 0, 0, .75f * alpha);
            GUI.Label(new Rect(area.x + 2, area.y + 2, area.width, area.height), readout, big);
            GUI.color = bull ? new Color(1f, .82f, .35f, alpha) : new Color(.93f, .9f, .82f, alpha);
            GUI.Label(area, readout, big);
            var line = new Rect(area.x, area.yMax - 4 * scale, area.width, 26 * scale);
            GUI.color = new Color(0, 0, 0, .7f * alpha);
            GUI.Label(new Rect(line.x + 1, line.y + 1, line.width, line.height), detail, small);
            GUI.color = new Color(.8f, .78f, .72f, alpha);
            GUI.Label(line, detail, small);
            GUI.color = previous;
        }
    }
}
