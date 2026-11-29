using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using EFT;
using EFT.InputSystem;
using UnityEngine;

namespace TarkovSurvival.Client
{
    internal sealed class ConstructionMenu
    {
        private readonly ConfigEntry<KeyCode> craftingKey, buildingKey;
        private readonly Action<string> select;
        private readonly Func<Rules> readRules;
        private readonly Func<Player, int> readWood;
        private readonly Func<Player, IReadOnlyList<Building>> readBedrolls;
        private readonly Func<Player, string, string, string> renameBedroll;
        private IReadOnlyList<Building> bedrolls;
        private readonly Dictionary<string, string> bedrollDrafts = new Dictionary<string, string>();
        private bool managingBedrolls;
        private string bedrollStatus;
        private Player actor;
        private GameWorld world;
        private InputTree inputTree;
        private ConstructionMenuInput input;
        private bool crafting;
        private Vector2 recipeScroll;
        private Rules rules;
        private int wood;
        private GUIStyle textStyle, buttonStyle, nameStyle;
        internal bool IsOpen => input != null;

        internal ConstructionMenu(ConfigEntry<KeyCode> craftingKey, ConfigEntry<KeyCode> buildingKey,
            Action<string> select, Func<Rules> readRules, Func<Player, int> readWood,
            Func<Player, IReadOnlyList<Building>> readBedrolls, Func<Player, string, string, string> renameBedroll)
        {
            this.craftingKey = craftingKey; this.buildingKey = buildingKey;
            this.select = select; this.readRules = readRules; this.readWood = readWood;
            this.readBedrolls = readBedrolls; this.renameBedroll = renameBedroll;
        }

        internal bool Update(GameWorld current, Player player)
        {
            bool wasOpen = IsOpen;
            if (wasOpen && (world != current || actor != player || player.HealthController?.IsAlive != true))
            { Close(); return true; }
            if (wasOpen && Input.GetKeyDown(KeyCode.Escape)) { Close(); return true; }
            if (wasOpen && managingBedrolls) return true;
            bool openCraft = Input.GetKeyDown(craftingKey.Value), openBuild = Input.GetKeyDown(buildingKey.Value);
            if ((openCraft || openBuild) && (wasOpen || Cursor.lockState == CursorLockMode.Locked))
            {
                if (wasOpen && crafting == openCraft) Close();
                else Open(current, player, openCraft);
                return true;
            }
            return wasOpen;
        }

        private void Open(GameWorld current, Player player, bool craft)
        {
            var availableRules = readRules();
            int availableWood = readWood(player);
            var availableBeds = readBedrolls(player);
            if (!IsOpen)
            {
                SurvivalFeedback.Sound(EFT.UI.EUISoundType.MenuInspectorWindowOpen);
                inputTree = GameObject.Find("___Input")?.GetComponent<InputTree>();
                if (inputTree == null) throw new InvalidOperationException("The native game input tree is unavailable.");
                var host = new GameObject("Survival Construction Input");
                input = host.AddComponent<ConstructionMenuInput>();
                input.Blocking = true;
                inputTree.Add(input);
            }
            actor = player; world = current; rules = availableRules; wood = availableWood; crafting = craft;
            bedrolls = availableBeds; managingBedrolls = false; bedrollStatus = null; bedrollDrafts.Clear();
            for (int index = 0; index < bedrolls.Count; index++) bedrollDrafts[bedrolls[index].Id] = bedrolls[index].Name ?? "Bedroll " + (index + 1);
            recipeScroll = Vector2.zero;
        }

        internal void Close()
        {
            if (input != null)
            {
                SurvivalFeedback.Sound(EFT.UI.EUISoundType.MenuInspectorWindowClose);
                input.Blocking = false;
                if (inputTree != null) inputTree.Remove(input);
                UnityEngine.Object.Destroy(input.gameObject);
            }
            input = null; inputTree = null; actor = null; world = null;
            bedrolls = null; bedrollDrafts.Clear(); managingBedrolls = false; bedrollStatus = null;
        }

        internal void Draw()
        {
            if (!IsOpen) return;
            if (textStyle == null)
            {
                textStyle = new GUIStyle(GUI.skin.label) { fontSize = 17, wordWrap = true, richText = false };
                buttonStyle = new GUIStyle(GUI.skin.button) { fontSize = 18 };
                nameStyle = new GUIStyle(GUI.skin.textField) { fontSize = 18 };
            }
            float width = Mathf.Min(680, Screen.width - 32), height = Mathf.Min(760, Screen.height - 32);
            var bounds = new Rect((Screen.width - width) * .5f, (Screen.height - height) * .5f, width, height);
            int depth = GUI.depth; var tint = GUI.color;
            GUI.depth = -1000;
            GUI.color = new Color(.055f, .06f, .055f, 1f);
            GUI.DrawTexture(bounds, Texture2D.whiteTexture);
            GUI.color = tint;
            try { GUI.ModalWindow(0x534c4244, bounds, id => DrawPage(width, height), managingBedrolls ? "Bedrolls" : crafting ? "Crafting" : "Building"); }
            finally { GUI.depth = depth; GUI.color = tint; }
        }

        private GUIStyle tab;
        private GUIStyle Tab => tab ?? (tab = new GUIStyle(SurvivalSkin.Selected) { fontSize = buttonStyle.fontSize });

        private void DrawPage(float width, float height)
        {
            float tabWidth = (width - 56) / 3f;
            if (GUI.Button(new Rect(20, 34, tabWidth, 36), "Crafting", crafting && !managingBedrolls ? Tab : buttonStyle))
            { crafting = true; managingBedrolls = false; recipeScroll = Vector2.zero; }
            if (GUI.Button(new Rect(28 + tabWidth, 34, tabWidth, 36), "Building", !crafting && !managingBedrolls ? Tab : buttonStyle))
            { crafting = false; managingBedrolls = false; recipeScroll = Vector2.zero; }
            if (GUI.Button(new Rect(36 + 2 * tabWidth, 34, tabWidth, 36), "Bedrolls", managingBedrolls ? Tab : buttonStyle))
            { managingBedrolls = true; recipeScroll = Vector2.zero; }
            GUI.Label(new Rect(24, 82, width - 48, 28), "Wood: " + wood, SurvivalSkin.Header);
            if (managingBedrolls)
            {
                DrawBedrolls(width, height);
                if (GUI.Button(new Rect(width * .5f - 100, height - 54, 200, 36), "Back", buttonStyle)) Close();
                return;
            }
            bool buildingAllowed = Rules.AllowsBuilding(world?.LocationId);
            GUI.Label(new Rect(24, 116, width - 48, 64), !buildingAllowed ? Rules.BuildingMapMessage : crafting
                ? "Aim before opening. Craft and place at the current clear ground or aimed-at supported point. Wood is charged only on success."
                : "Select a piece to preview, then aim and build. A door fits an empty doorway frame. The world keeps running while this menu is open.", textStyle);
            float contentWidth = width - 48;
            recipeScroll = GUI.BeginScrollView(new Rect(16, 190, width - 32, height - 266), recipeScroll,
                new Rect(0, 0, contentWidth, crafting ? 138 : Mathf.Max(644, listHeight)));
            float y = 0;
            try
            {
                if (!crafting)
                {
                    Section("Foundations", new Color(.55f, .42f, .28f), ref y, contentWidth);
                    Recipe("Foundation", "foundation", "foundation", ref y, contentWidth, false);
                    Recipe("Triangle foundation", "triangle", "triangle", ref y, contentWidth, false);
                    Recipe("Foundation steps (up onto a raised deck)", "steps", "steps", ref y, contentWidth, false);
                    Section("Walls", new Color(.5f, .36f, .22f), ref y, contentWidth);
                    Recipe("Wall", "wall", "wall", ref y, contentWidth, false);
                    Recipe("Half wall", "halfwall", "halfwall", ref y, contentWidth, false);
                    Recipe("Doorway", "doorway", "doorway", ref y, contentWidth, false);
                    Recipe("Window frame", "window", "window", ref y, contentWidth, false);
                    Recipe("Hatch wall (small lookout hatch)", "hatch", "hatch", ref y, contentWidth, false);
                    Section("Doors & windows", new Color(.42f, .3f, .2f), ref y, contentWidth);
                    Recipe("Door", "door", "door", ref y, contentWidth, false);
                    Recipe("Window shutter / hatch", "shutter", "shutter", ref y, contentWidth, false);
                    Recipe("Window bars (see out, no one climbs in)", "window-bars", "bars", ref y, contentWidth, false);
                    Section("Roofs", new Color(.38f, .32f, .26f), ref y, contentWidth);
                    Recipe("Roof (flat, walkable)", "roof", "roof", ref y, contentWidth, false);
                    Recipe("Pitched roof (on a flat roof)", "pitched-roof", "pitched-roof", ref y, contentWidth, false);
                    Section("Floors & stairs", new Color(.6f, .48f, .32f), ref y, contentWidth);
                    Recipe("Floor", "floor", "floor", ref y, contentWidth, false);
                    Recipe("Ramp", "ramp", "ramp", ref y, contentWidth, false);
                    Recipe("Stairs (U-shape, fills a foundation)", "stairs", "stairs", ref y, contentWidth, false);
                    Section("Furniture", new Color(.58f, .4f, .24f), ref y, contentWidth);
                    foreach (string kind in new[] { "table", "chair", "shelf", "rug", "pillar", "barricade" })
                        Recipe(Deployable.Title(kind), kind, "deploy-" + kind, ref y, contentWidth, false);
                    Section("Outside", new Color(.36f, .3f, .22f), ref y, contentWidth);
                    foreach (string kind in new[] { "palisade", "palisade-gate" })
                        Recipe(Deployable.Title(kind) + (kind == "palisade" ? " (3 m, snaps end to end)" : " (" + EdgeConstruction.DoorKeyName + " opens it)"), kind, "deploy-" + kind, ref y, contentWidth, false);
                    Section("Lights", new Color(.85f, .62f, .25f), ref y, contentWidth);
                    foreach (string kind in new[] { "lantern", "wall-lantern", "campfire" })
                        Recipe(Deployable.Title(kind), kind, "deploy-" + kind, ref y, contentWidth, false);
                    Section("Signs", new Color(.45f, .35f, .25f), ref y, contentWidth);
                    GUI.Label(new Rect(8, y + 6, 120, 28), "Sign text", textStyle);
                    EdgeConstruction.SignText = GUI.TextField(new Rect(132, y, contentWidth - 140, 38), EdgeConstruction.SignText ?? "", Deployable.MaximumSignLength, nameStyle);
                    y += 46;
                    Recipe(Deployable.Title("sign"), "sign", "deploy-sign", ref y, contentWidth, false);
                    Section("Storage & crafting", new Color(.4f, .4f, .36f), ref y, contentWidth);
                }
                Recipe("Bedroll", "bedroll", "bedroll", ref y, contentWidth, true);
                Recipe("Storage box (12×25)", "storage", "storage", ref y, contentWidth, true);
                Recipe("Weapon workbench", "workbench", "workbench", ref y, contentWidth, true);
                if (!crafting)
                {
                    bool enabled = GUI.enabled;
                    GUI.enabled = enabled && buildingAllowed;
                    if (GUI.Button(new Rect(8, y, (contentWidth - 24) * .5f, 36), "Build selected preview", buttonStyle)) Choose("place");
                    GUI.enabled = enabled;
                    if (GUI.Button(new Rect(contentWidth * .5f + 4, y, (contentWidth - 24) * .5f, 36), "Cancel preview", buttonStyle)) Choose("cancel");
                    y += 44;
                    if (GUI.Button(new Rect(8, y, contentWidth - 16, 36), "Demolish a piece (full refund within a minute, half after)", buttonStyle)) Choose("demolish");
                    y += 44;
                }
                if (Event.current.type == EventType.Repaint) listHeight = y + 8;
            }
            finally { GUI.EndScrollView(); }
            if (GUI.Button(new Rect(width * .5f - 100, height - 54, 200, 36), "Back", buttonStyle)) Close();
        }

        private float listHeight = 644;

        // Section header: a small wood-coloured tile (the section's icon) and the title in the shared skin's header style.
        private void Section(string title, Color swatch, ref float y, float width)
        {
            y += 6;
            if (Event.current.type == EventType.Repaint)
            {
                var tint = GUI.color; GUI.color = swatch;
                GUI.DrawTexture(new Rect(10, y + 6, 18, 18), Texture2D.whiteTexture);
                GUI.color = new Color(0, 0, 0, .35f); GUI.DrawTexture(new Rect(10, y + 14, 18, 2), Texture2D.whiteTexture); GUI.color = tint;
            }
            GUI.Label(new Rect(36, y, width - 44, 30), title.ToUpperInvariant(), SurvivalSkin.Header);
            y += 34;
        }

        private void Recipe(string name, string recipe, string action, ref float y, float width, bool requireWood)
        {
            bool valid = rules.WoodCosts.TryGetValue(recipe, out int cost);
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && Rules.AllowsBuilding(world?.LocationId) && valid && (!requireWood || wood >= cost);
            bool chosen = GUI.Button(new Rect(8, y, width - 16, 40), valid ? name + "  —  " + cost + " wood" : name + "  —  unavailable", buttonStyle);
            GUI.enabled = enabled;
            y += 46;
            if (chosen) Choose(action);
        }

        private void DrawBedrolls(float width, float height)
        {
            GUI.Label(new Rect(24, 116, width - 48, 64), bedrollStatus ?? "Name your bedrolls so you can recognize each base. Names save immediately when you click Rename.", textStyle);
            recipeScroll = GUI.BeginScrollView(new Rect(16, 190, width - 32, height - 266), recipeScroll,
                new Rect(0, 0, width - 48, Math.Max(64, bedrolls.Count * 88)));
            try
            {
                if (bedrolls.Count == 0) GUI.Label(new Rect(8, 0, width - 64, 60), "No bedrolls yet. Craft one on Woods, Lighthouse or Shoreline.", textStyle);
                for (int index = 0; index < bedrolls.Count; index++)
                {
                    var bed = bedrolls[index]; float y = index * 88;
                    GUI.Label(new Rect(8, y, width - 64, 28), bed.Position.Map + " — " + (bed.Name ?? "Bedroll " + (index + 1)), textStyle);
                    bedrollDrafts[bed.Id] = GUI.TextField(new Rect(8, y + 30, width - 190, 38), bedrollDrafts[bed.Id], BaseMarkerStore.MaximumBedrollNameLength, nameStyle);
                    if (GUI.Button(new Rect(width - 174, y + 30, 112, 38), "Rename", buttonStyle))
                    {
                        try
                        {
                            string error = renameBedroll(actor, bed.Id, bedrollDrafts[bed.Id]);
                            bedrollStatus = error ?? "Bedroll name saved.";
                            if (error == null)
                            {
                                bedrolls = readBedrolls(actor);
                                for (int other = 0; other < bedrolls.Count; other++)
                                    if (!bedrollDrafts.ContainsKey(bedrolls[other].Id))
                                        bedrollDrafts[bedrolls[other].Id] = bedrolls[other].Name ?? "Bedroll " + (other + 1);
                            }
                        }
                        catch (Exception) { bedrollStatus = "The name could not be saved. Try again."; }
                    }
                }
            }
            finally { GUI.EndScrollView(); }
        }

        private void Choose(string action) { Close(); select(action); }
    }

    internal sealed class ConstructionMenuInput : InputNode
    {
        internal bool Blocking;
        public override ECursorResult ShouldLockCursor() => Blocking ? ECursorResult.ShowCursor : ECursorResult.Ignore;
        public override ETranslateResult TranslateCommand(ECommand command) => Blocking ? ETranslateResult.BlockAll : ETranslateResult.Ignore;
        public override void TranslateAxes(ref float[] axes) { if (Blocking && axes != null) Array.Clear(axes, 0, axes.Length); }
    }
}
