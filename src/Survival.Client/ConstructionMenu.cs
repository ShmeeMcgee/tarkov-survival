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
                    Recipe("Reinforce a wall (log braces, stops bullets)", "reinforce", "reinforce", ref y, contentWidth, false);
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
                    foreach (string kind in new[] { "table", "chair", "stool", "bench", "shelf", "crate", "rack", "rug", "pillar", "barricade", "target" })
                        Recipe(Deployable.Title(kind), kind, "deploy-" + kind, ref y, contentWidth, false);
                    Section("Outside", new Color(.36f, .3f, .22f), ref y, contentWidth);
                    foreach (string kind in new[] { "palisade", "palisade-gate" })
                        Recipe(Deployable.Title(kind) + (kind == "palisade" ? " (3 m, snaps end to end)" : " (" + EdgeConstruction.DoorKeyName + " opens it)"), kind, "deploy-" + kind, ref y, contentWidth, false);
                    Recipe(Deployable.Title("fence") + " (2 m of pickets)", "fence", "deploy-fence", ref y, contentWidth, false);
                    Recipe(Deployable.Title("canopy") + " (shade on four posts)", "canopy", "deploy-canopy", ref y, contentWidth, false);
                    Recipe(Deployable.Title("woodpile") + " (stacked between stakes)", "woodpile", "deploy-woodpile", ref y, contentWidth, false);
                    Recipe(Deployable.Title("banner") + " (pole and canvas)", "banner", "deploy-banner", ref y, contentWidth, false);
                    Recipe(Deployable.Title("spikes") + " (hurt whoever walks over them)", "spikes", "deploy-spikes", ref y, contentWidth, false);
                    Recipe(Deployable.Title("barrel") + " (drink from it with " + EdgeConstruction.DoorKeyName + ")", "barrel", "deploy-barrel", ref y, contentWidth, false);
                    Recipe(Deployable.Title("chopblock") + " (stump, split logs and an axe)", "chopblock", "deploy-chopblock", ref y, contentWidth, false);
                    Section("Lights", new Color(.85f, .62f, .25f), ref y, contentWidth);
                    foreach (string kind in new[] { "lantern", "wall-lantern", "torch", "campfire" })
                        Recipe(Deployable.Title(kind), kind, "deploy-" + kind, ref y, contentWidth, false);
                    Section("Power", new Color(.3f, .4f, .26f), ref y, contentWidth);
                    Recipe(Deployable.Title("generator") + " (runs on fuel tanks, powers lamps and recipes nearby)", "generator", "deploy-generator", ref y, contentWidth, false);
                    Recipe(Deployable.Title("lamp") + " (lit while a running generator is near)", "lamp", "deploy-lamp", ref y, contentWidth, false);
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

    // Build mode and its wheel (Dec 1), as in Rust. One key puts you in build mode with the piece you
    // used last; there the left mouse button builds and holding the right one brings up this wheel: point at a piece
    // and let go - that piece is selected, exactly as if it had been picked in the Building menu. Letting go in the
    // middle keeps the current piece.
    internal sealed class BuildWheel
    {
        // Three rings: structure first; the mouse wheel turns to furniture, then to lights and yard pieces.
        private static int ring;
        private static (string Label, string Recipe, string Action)[] Slots => ring == 0 ? Structure : ring == 1 ? Furnishing : Yard;
        private static readonly string[] RingNames = { "STRUCTURE", "FURNISHING", "YARD & LIGHTS" };
        private static readonly (string Label, string Recipe, string Action)[] Yard =
        {
            ("Campfire", "campfire", "deploy-campfire"), ("Torch", "torch", "deploy-torch"), ("Lantern", "lantern", "deploy-lantern"), ("Wall lantern", "wall-lantern", "deploy-wall-lantern"),
            ("Picket fence", "fence", "deploy-fence"), ("Canopy", "canopy", "deploy-canopy"), ("Firewood pile", "woodpile", "deploy-woodpile"), ("Banner", "banner", "deploy-banner"),
            ("Barricade", "barricade", "deploy-barricade"), ("High wall", "palisade", "deploy-palisade"), ("High gate", "palisade-gate", "deploy-palisade-gate"), ("Spikes", "spikes", "deploy-spikes"), ("Barrel", "barrel", "deploy-barrel"), ("Chopping block", "chopblock", "deploy-chopblock"),
            ("Generator", "generator", "deploy-generator"), ("Electric lamp", "lamp", "deploy-lamp"), ("Demolish", null, "demolish")
        };
        private static readonly (string Label, string Recipe, string Action)[] Furnishing =
        {
            ("Table", "table", "deploy-table"), ("Chair", "chair", "deploy-chair"), ("Stool", "stool", "deploy-stool"), ("Bench", "bench", "deploy-bench"),
            ("Shelves", "shelf", "deploy-shelf"), ("Supply crate", "crate", "deploy-crate"), ("Weapon rack", "rack", "deploy-rack"), ("Rug", "rug", "deploy-rug"),
            ("Practice target", "target", "deploy-target"),
            // Built by the world plugin; in build mode they are aimed with the same green/red ghost as furniture.
            ("Storage box", "storage", "deploy-" + Deployable.GhostStorage), ("Workbench", "workbench", "deploy-" + Deployable.GhostWorkbench), ("Demolish", null, "demolish")
        };
        private static readonly (string Label, string Recipe, string Action)[] Structure =
        {
            ("Foundation", "foundation", "foundation"), ("Triangle", "triangle", "triangle"), ("Steps", "steps", "steps"),
            ("Wall", "wall", "wall"), ("Half wall", "halfwall", "halfwall"), ("Doorway / door", "doorway", "doorway"),
            ("Window / shutter", "window", "window"), ("Hatch wall", "hatch", "hatch"), ("Window bars", "window-bars", "bars"),
            ("Pillar", "pillar", "deploy-pillar"), ("Roof", "roof", "roof"), ("Pitched roof", "pitched-roof", "pitched-roof"),
            ("Floor", "floor", "floor"), ("Stairs", "stairs", "stairs"), ("Ramp", "ramp", "ramp"), ("Reinforce wall", "reinforce", "reinforce"), ("Demolish", null, "demolish")
        };
        internal static int SlotCount => Slots.Length;
        internal static string SlotAction(int index) => Slots[index].Action;
        private readonly Action<string> select;
        private readonly Func<Rules> readRules;
        private readonly Func<Player, int> readWood;
        private readonly string menuKeyName;
        private InputTree inputTree;
        private ConstructionMenuInput input;
        private Player actor;
        private GameWorld world;
        private Rules rules;
        private int wood;
        private bool held;
        private int hovered = -1;
        private GUIStyle slotStyle, hotStyle, centreStyle, smallStyle, currentStyle;
        // The piece in hand when the wheel opened: drawn in gold so you can see where you are.
        internal string Current;
        internal static string LabelOf(string action)
        {
            foreach (var slot in Structure) if (slot.Action == action) return slot.Label;
            foreach (var slot in Furnishing) if (slot.Action == action) return slot.Label;
            foreach (var slot in Yard) if (slot.Action == action) return slot.Label;
            return null;
        }
        private float nextRing;
        internal bool IsOpen => input != null;
        internal int Hovered => hovered;
        internal static int Picks;   // QA

        internal BuildWheel(Action<string> select, Func<Rules> readRules, Func<Player, int> readWood, string menuKeyName)
        { this.select = select; this.readRules = readRules; this.readWood = readWood; this.menuKeyName = menuKeyName; }

        private static float Scale => Mathf.Clamp(Screen.height / 1080f, .7f, 2f);

        // Centre of slot index on the wheel (an ellipse: wider than tall so the labels never overlap), GUI coordinates.
        internal static Vector2 SlotCentre(int index)
        {
            float angle = index * Mathf.PI * 2f / Slots.Length, scale = Scale;
            return new Vector2(Screen.width * .5f + Mathf.Sin(angle) * 430f * scale, Screen.height * .5f - Mathf.Cos(angle) * 300f * scale);
        }

        internal static int SlotAt(Vector2 gui)
        {
            float scale = Scale, x = (gui.x - Screen.width * .5f) / (430f * scale), y = (gui.y - Screen.height * .5f) / (300f * scale);
            if (x * x + y * y < .3f * .3f) return -1;   // the middle: nothing
            float turn = Mathf.Atan2(x, -y) / (Mathf.PI * 2f);
            return Mathf.RoundToInt((turn < 0 ? turn + 1f : turn) * Slots.Length) % Slots.Length;
        }

        // True while the wheel is open (the caller hides previews and skips its own keys meanwhile).
        internal bool Update(GameWorld current, Player player)
        {
            if (!IsOpen) return false;
            if (world != current || actor != player || player.HealthController?.IsAlive != true || Input.GetKeyDown(KeyCode.Escape)) { Close(); return true; }
            if (Mathf.Abs(Input.mouseScrollDelta.y) > .01f && Time.realtimeSinceStartup >= nextRing)
            { ring = (ring + (Input.mouseScrollDelta.y < 0f ? 1 : 2)) % 3; nextRing = Time.realtimeSinceStartup + .25f; SurvivalFeedback.Sound(EFT.UI.EUISoundType.MenuInspectorWindowOpen); }
            var mouse = Input.mousePosition;
            hovered = SlotAt(new Vector2(mouse.x, Screen.height - mouse.y));
            if (held)
            {
                // Opened by holding the right mouse button: letting go picks what the mouse points at. Losing the
                // focus (alt-tab) just closes the wheel.
                if (!Application.isFocused) Close();
                else if (!Input.GetMouseButton(1) || Input.GetMouseButtonDown(0)) Pick(hovered);
                return true;
            }
            if (!Application.isFocused) return true;
            if (Input.GetMouseButtonDown(0)) { Pick(hovered); return true; }
            if (Input.GetMouseButtonDown(1)) { Close(); return true; }
            return true;
        }

        internal void Open(GameWorld current, Player player) => Open(current, player, false);

        // heldOpen: the right mouse button is down and closes the wheel when it comes up; otherwise a click picks.
        internal void Open(GameWorld current, Player player, bool heldOpen)
        {
            if (IsOpen) return;
            rules = readRules(); wood = readWood(player);
            inputTree = GameObject.Find("___Input")?.GetComponent<InputTree>();
            if (inputTree == null) throw new InvalidOperationException("The native game input tree is unavailable.");
            var host = new GameObject("Survival Build Wheel Input");
            input = host.AddComponent<ConstructionMenuInput>();
            input.Blocking = true;
            inputTree.Add(input);
            actor = player; world = current; held = heldOpen; hovered = -1;
            ring = 0;
            if (Current != null && Current != "demolish")
            {
                foreach (var slot in Furnishing) if (slot.Action == Current) ring = 1;
                foreach (var slot in Yard) if (slot.Action == Current) ring = 2;
            }
            SurvivalFeedback.Sound(EFT.UI.EUISoundType.MenuInspectorWindowOpen);
        }

        internal void Pick(int index)
        {
            Close();
            if (index < 0 || index >= Slots.Length) return;
            Picks++;
            select(Slots[index].Action);
        }

        internal void Close()
        {
            if (input != null)
            {
                input.Blocking = false;
                if (inputTree != null) inputTree.Remove(input);
                UnityEngine.Object.Destroy(input.gameObject);
            }
            input = null; inputTree = null; actor = null; world = null; hovered = -1;
        }

        internal void Draw()
        {
            if (!IsOpen || rules == null) return;
            float scale = Scale;
            if (slotStyle == null)
            {
                slotStyle = new GUIStyle(SurvivalSkin.Notice) { alignment = TextAnchor.MiddleCenter, wordWrap = false };
                hotStyle = new GUIStyle(SurvivalSkin.Selected) { alignment = TextAnchor.MiddleCenter, wordWrap = false, fontStyle = FontStyle.Bold };
                centreStyle = new GUIStyle(SurvivalSkin.Title) { alignment = TextAnchor.MiddleCenter, wordWrap = false };
                smallStyle = new GUIStyle(SurvivalSkin.Hint) { alignment = TextAnchor.MiddleCenter, wordWrap = true };
                currentStyle = new GUIStyle(slotStyle) { fontStyle = FontStyle.Bold };
                currentStyle.normal.textColor = SurvivalSkin.Gold;
            }
            slotStyle.fontSize = hotStyle.fontSize = currentStyle.fontSize = Mathf.RoundToInt(15 * scale);
            centreStyle.fontSize = Mathf.RoundToInt(24 * scale); smallStyle.fontSize = Mathf.RoundToInt(16 * scale);
            int depth = GUI.depth; var tint = GUI.color;
            GUI.depth = -1000;
            try
            {
                if (Event.current.type == EventType.Repaint)
                {
                    GUI.color = new Color(0f, 0f, 0f, .5f);
                    GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
                    GUI.color = tint;
                }
                float width = 156f * scale, height = 50f * scale;
                for (int index = 0; index < Slots.Length; index++)
                {
                    var slot = Slots[index]; var centre = SlotCentre(index);
                    int price = 0;
                    string cost = slot.Recipe == null ? "wood back" : rules.WoodCosts.TryGetValue(slot.Recipe, out price) ? price + " wood" : "unavailable";
                    bool hot = index == hovered, tooDear = slot.Recipe != null && price > wood;
                    var box = new Rect(centre.x - width * .5f, centre.y - height * .5f, width, height);
                    if (hot) box = new Rect(box.x - 6f * scale, box.y - 4f * scale, box.width + 12f * scale, box.height + 8f * scale);
                    // A piece you cannot pay for yet is dimmed and says how much wood is missing.
                    if (tooDear) { GUI.color = new Color(1f, 1f, 1f, .5f); cost = "need " + (price - wood) + " more"; }
                    GUI.Box(box, slot.Label + "\n" + (slot.Action == Current && !hot && !tooDear ? "in hand" : cost), hot ? hotStyle : slot.Action == Current ? currentStyle : slotStyle);
                    GUI.color = tint;
                }
                float cx = Screen.width * .5f, cy = Screen.height * .5f;
                if (Event.current.type == EventType.Repaint)
                {
                    // A dark plate behind the centre text so it reads over bright grass and snow.
                    GUI.color = new Color(0f, 0f, 0f, .55f);
                    GUI.DrawTexture(new Rect(cx - 215f * scale, cy - 96f * scale, 430f * scale, 196f * scale), Texture2D.whiteTexture);
                    GUI.color = tint;
                }
                GUI.color = SurvivalSkin.Gold;
                GUI.Label(new Rect(cx - 205f * scale, cy - 90f * scale, 410f * scale, 24f * scale), RingNames[ring] + "  -  " + (ring + 1) + " / 3", smallStyle);
                GUI.color = tint;
                GUI.Label(new Rect(cx - 205f * scale, cy - 62f * scale, 410f * scale, 40f * scale), hovered >= 0 ? Slots[hovered].Label : "Build", centreStyle);
                GUI.Label(new Rect(cx - 205f * scale, cy - 18f * scale, 410f * scale, 26f * scale), "Wood: " + wood, smallStyle);
                GUI.Label(new Rect(cx - 205f * scale, cy + 12f * scale, 410f * scale, 26f * scale),
                    held ? "Let go on a piece to pick it." : "Click a piece. Click here to close.", smallStyle);
                GUI.Label(new Rect(cx - 205f * scale, cy + 40f * scale, 410f * scale, 26f * scale),
                    "Scroll: " + RingNames[(ring + 1) % 3].ToLowerInvariant() + " / " + RingNames[(ring + 2) % 3].ToLowerInvariant(), smallStyle);
                if (ring == 2) GUI.Label(new Rect(cx - 205f * scale, cy + 68f * scale, 410f * scale, 26f * scale), "Signs: Building menu (" + menuKeyName + ")", smallStyle);
            }
            finally { GUI.depth = depth; GUI.color = tint; }
        }
    }

    // Build mode (a piece is being previewed): the mouse builds, Rust-style - left button places the piece, holding the
    // right button brings up the wheel. Firing and aiming are swallowed meanwhile so the weapon does neither; every
    // other control is untouched, and outside build mode the node is not in the input tree at all.
    internal sealed class PreviewMouseInput : InputNode
    {
        // The reload key turns the piece in build mode (stairs, furniture, high walls), as R does in Rust.
        internal bool Rotate;
        public override ECursorResult ShouldLockCursor() => ECursorResult.Ignore;
        public override ETranslateResult TranslateCommand(ECommand command)
        {
            switch (command)
            {
                case ECommand.ReloadWeapon:
                case ECommand.QuickReloadWeapon: Rotate = true; return ETranslateResult.Block;
                case ECommand.ToggleShooting:
                case ECommand.EndShooting:
                case ECommand.ToggleAlternativeShooting:
                case ECommand.EndAlternativeShooting: return ETranslateResult.Block;
                default: return ETranslateResult.Ignore;
            }
        }
        public override void TranslateAxes(ref float[] axes) { }
    }

    internal sealed class PreviewMouse
    {
        private InputTree inputTree;
        private PreviewMouseInput input;
        internal bool Active => input != null;

        internal void Sync(bool previewing)
        {
            if (previewing == Active) return;
            if (previewing)
            {
                inputTree = GameObject.Find("___Input")?.GetComponent<InputTree>();
                if (inputTree == null) return;
                input = new GameObject("Survival Preview Mouse Input").AddComponent<PreviewMouseInput>();
                inputTree.Add(input);
                since = Time.frameCount;
            }
            else
            {
                if (inputTree != null) inputTree.Remove(input);
                UnityEngine.Object.Destroy(input.gameObject);
                input = null; inputTree = null;
            }
        }

        // Read only once the node has been in place for a frame, so the click that picked the piece never also builds it.
        private int since;
        // Only while the game has the focus: clicks made in another window never build.
        internal bool Place => input != null && Application.isFocused && Time.frameCount > since && Input.GetMouseButtonDown(0);
        internal bool Wheel => input != null && Application.isFocused && Time.frameCount > since && Input.GetMouseButtonDown(1);
        internal bool TakeRotate() { if (input == null || !input.Rotate) return false; input.Rotate = false; return true; }
    }

    internal sealed class ConstructionMenuInput : InputNode
    {
        internal bool Blocking;
        public override ECursorResult ShouldLockCursor() => Blocking ? ECursorResult.ShowCursor : ECursorResult.Ignore;
        public override ETranslateResult TranslateCommand(ECommand command) => Blocking ? ETranslateResult.BlockAll : ETranslateResult.Ignore;
        public override void TranslateAxes(ref float[] axes) { if (Blocking && axes != null) Array.Clear(axes, 0, axes.Length); }
    }
}
