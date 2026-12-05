using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using EFT.UI;
using HarmonyLib;
using UnityEngine;

namespace TarkovSurvival.Client
{
    internal sealed class SurvivalMenuPages
    {
        private string page;
        private MenuScreen owner;
        private CanvasGroup inputGroup;
        private bool originalInteractable;
        private bool addedGroup;
        private GameObject inputBlocker;
        private Vector2 scroll;
        private GUIStyle textStyle, buttonStyle, windowStyle, headerStyle;
        private Texture2D panel, buttonFace, buttonHover;
        // Native main-menu buttons cloned from MenuScreen._playerButton: same Tarkov font, frame, hover and sounds as
        // the CONTINUE SURVIVAL button. Runtime UnityEvent listeners are not copied by Instantiate, so a clone only
        // opens our page; the original (hidden for Survival) buttons stay untouched for every other edition.
        private readonly List<KeyValuePair<DefaultUIButton, string>> nativeButtons = new List<KeyValuePair<DefaultUIButton, string>>();
        private MenuScreen nativeOwner;
        private GameObject background;
        private static Texture2D backgroundTexture;
        // The menu artwork, also used as the backdrop of the "Returning to your spawn" screen.
        internal static Texture2D LoadBackground()
        {
            if (backgroundTexture != null) return backgroundTexture;
            string file = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(SurvivalMenuPages).Assembly.Location), "menu-background.png");
            if (!System.IO.File.Exists(file)) return null;
            var texture = new Texture2D(2, 2, TextureFormat.RGB24, false) { name = "Shmees Survival menu background", hideFlags = HideFlags.DontUnloadUnusedAsset };
            if (!ImageConversion.LoadImage(texture, System.IO.File.ReadAllBytes(file))) return null;
            backgroundTexture = texture;
            return backgroundTexture;
        }

        private static readonly string[][] Entries =
        {
            new[] { "HOW TO PLAY", "Controls / How to Play" }, new[] { "CONTROLS", "Customize Controls" },
            new[] { "CREDITS", "Credits" }, new[] { "ABOUT", "About" }
        };
        private ConfigEntryBase awaitingKey;
        private string bindingStatus;
        internal static bool IsOpen { get; private set; }

        internal void Close()
        {
            if (inputBlocker != null) UnityEngine.Object.Destroy(inputBlocker);
            inputBlocker = null;
            if (inputGroup != null)
            {
                inputGroup.interactable = originalInteractable;
                if (addedGroup) UnityEngine.Object.Destroy(inputGroup);
            }
            inputGroup = null;
            owner = null;
            page = null;
            awaitingKey = null;
            bindingStatus = null;
            addedGroup = false;
            IsOpen = false;
        }

        private void Open(MenuScreen menu, string title)
        {
            Close();
            owner = menu;
            inputGroup = menu.GetComponent<CanvasGroup>();
            addedGroup = inputGroup == null;
            if (addedGroup) inputGroup = menu.gameObject.AddComponent<CanvasGroup>();
            originalInteractable = inputGroup.interactable;
            inputGroup.interactable = false;
            inputBlocker = new GameObject("Survival Menu Input Blocker", typeof(RectTransform), typeof(Canvas),
                typeof(UnityEngine.UI.GraphicRaycaster), typeof(UnityEngine.UI.Image));
            var canvas = inputBlocker.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = short.MaxValue;
            var image = inputBlocker.GetComponent<UnityEngine.UI.Image>();
            image.color = Color.clear;
            image.raycastTarget = true;
            page = title;
            scroll = Vector2.zero;
            IsOpen = true;
        }

        internal void Draw(MenuScreen menu)
        {
            if (menu == null || !menu.isActiveAndEnabled) { Close(); return; }
            if (owner != null && owner != menu) Close();
            if (textStyle == null) BuildStyles();
            bool native = nativeOwner == menu && nativeButtons.Count == Entries.Length && nativeButtons.TrueForAll(pair => pair.Key != null);
            int depth = GUI.depth;
            GUI.depth = -1000;
            try
            {
                if (page == null)
                {
                    if (native) return;   // native buttons are live; IMGUI only as a fallback
                    float y = Screen.height - 208;
                    if (GUI.Button(new Rect(32, y, 260, 40), "Controls / How to Play", buttonStyle)) Open(menu, "Controls / How to Play");
                    if (GUI.Button(new Rect(32, y + 48, 260, 40), "Credits", buttonStyle)) Open(menu, "Credits");
                    if (GUI.Button(new Rect(32, y + 96, 260, 40), "About", buttonStyle)) Open(menu, "About");
                    return;
                }
                if (awaitingKey != null && Event.current.type == EventType.KeyDown)
                {
                    var key = Event.current.keyCode;
                    if (key == KeyCode.Escape) { awaitingKey = null; bindingStatus = "Key change cancelled."; }
                    else if (key != KeyCode.None)
                    {
                        if (Event.current.alt || Event.current.control || Event.current.command || Event.current.shift)
                            bindingStatus = "Choose one key without modifier combinations, or press Escape to cancel.";
                        else if (SetBinding(awaitingKey, key)) awaitingKey = null;
                    }
                    Event.current.Use();
                }
                else if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
                {
                    Event.current.Use(); Close(); return;
                }
                float width = Mathf.Min(800, Screen.width - 40), height = Mathf.Min(760, Screen.height - 40);
                GUI.Box(new Rect(0, 0, Screen.width, Screen.height), GUIContent.none);
                var bounds = new Rect((Screen.width - width) * .5f, (Screen.height - height) * .5f, width, height);
                var tint = GUI.color;
                GUI.color = new Color(.055f, .06f, .055f, 1f);
                GUI.DrawTexture(bounds, Texture2D.whiteTexture);
                GUI.color = tint;
                GUI.ModalWindow(0x534c4142, bounds,
                    id => DrawPage(width, height), page.ToUpperInvariant(), windowStyle);
            }
            finally { GUI.depth = depth; }
        }

        private void BuildStyles()
        {
            // Tarkov menu palette: near-black olive panels, warm beige text, muted gold accents.
            panel = Solid(new Color(.055f, .06f, .052f, .97f));
            buttonFace = Solid(new Color(.11f, .115f, .10f, 1f));
            buttonHover = Solid(new Color(.20f, .19f, .15f, 1f));
            var beige = new Color(.86f, .83f, .74f);
            textStyle = new GUIStyle(GUI.skin.label) { fontSize = 16, wordWrap = true, normal = { textColor = new Color(.78f, .76f, .69f) } };
            headerStyle = new GUIStyle(textStyle) { fontSize = 15, fontStyle = FontStyle.Bold, normal = { textColor = new Color(.80f, .72f, .48f) } };
            buttonStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 15, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, border = new RectOffset(1, 1, 1, 1),
                normal = { background = buttonFace, textColor = beige }, hover = { background = buttonHover, textColor = Color.white },
                active = { background = buttonHover, textColor = new Color(.95f, .86f, .55f) }
            };
            windowStyle = new GUIStyle(GUI.skin.window)
            {
                fontSize = 22, fontStyle = FontStyle.Bold, alignment = TextAnchor.UpperCenter, padding = new RectOffset(16, 16, 14, 16),
                normal = { background = panel, textColor = beige }, onNormal = { background = panel, textColor = beige }
            };
        }

        private static Texture2D Solid(Color color)
        {
            var texture = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
            texture.SetPixel(0, 0, color); texture.Apply(); return texture;
        }

        private string lastNativeError;

        // In a raid Tarkov reuses the same MenuScreen for the Escape menu: take our buttons and artwork off it there, or they
        // pile up over the raid menu's own buttons.
        internal void RemoveNativeButtons()
        {
            foreach (var pair in nativeButtons) if (pair.Key != null) UnityEngine.Object.Destroy(pair.Key.gameObject);
            nativeButtons.Clear(); nativeOwner = null;
            if (background != null) { UnityEngine.Object.Destroy(background); background = null; }
        }

        // Called from the menu driver's Update (not OnGUI) every half second while the Survival play menu is shown.
        internal bool EnsureNativeButtons(MenuScreen menu, BepInEx.Logging.ManualLogSource log)
        {
            try
            {
                if (nativeOwner != menu)
                {
                    foreach (var pair in nativeButtons) if (pair.Key != null) UnityEngine.Object.Destroy(pair.Key.gameObject);
                    nativeButtons.Clear(); nativeOwner = null;
                    var template = AccessTools.Field(typeof(MenuScreen), "_playerButton").GetValue(menu) as DefaultUIButton;
                    if (template == null || template.transform.parent == null) return false;
                    int index = template.transform.GetSiblingIndex();
                    foreach (var entry in Entries)
                    {
                        var clone = UnityEngine.Object.Instantiate(template.gameObject, template.transform.parent, false);
                        clone.name = "Survival " + entry[0];
                        var button = clone.GetComponent<DefaultUIButton>();
                        button.OnClick.RemoveAllListeners();
                        string target = entry[1];
                        button.OnClick.AddListener(() => { if (!IsOpen) Open(menu, target); });
                        clone.transform.SetSiblingIndex(++index);
                        // The parent is not a layout group: stack the clones below the template's slot
                        // (verified with a rendered menu: between CONTINUE SURVIVAL and EXIT).
                        var slot = (RectTransform)template.transform;
                        ((RectTransform)clone.transform).anchoredPosition = slot.anchoredPosition + new Vector2(0, -54f * nativeButtons.Count);
                        clone.SetActive(true);
                        nativeButtons.Add(new KeyValuePair<DefaultUIButton, string>(button, entry[0]));
                    }
                    nativeOwner = menu;
                    AttachBackground(menu, log);
                }
                foreach (var pair in nativeButtons)
                {
                    if (pair.Key == null) { nativeOwner = null; return false; }
                    if (!pair.Key.gameObject.activeSelf) pair.Key.gameObject.SetActive(true);
                    if (pair.Key.HeaderText != pair.Value) pair.Key.SetRawText(pair.Value, pair.Key.HeaderSize); // localisation may reset it
                }
                return nativeButtons.Count == Entries.Length;
            }
            catch (Exception error)
            {
                if (lastNativeError != error.Message) { lastNativeError = error.Message; log?.LogWarning("Native Survival menu buttons unavailable; using fallback buttons: " + error); }
                return false;
            }
        }

        // "Shmees Survival Mod" artwork (tools/make_menu_background.py, original art) behind the native menu.
        private void AttachBackground(MenuScreen menu, BepInEx.Logging.ManualLogSource log)
        {
            try
            {
                foreach (var name in new[] { "_warningGameObject", "_alphaWarningGameObject" })   // hide the beta banner for Survival
                    (AccessTools.Field(typeof(MenuScreen), name)?.GetValue(menu) as GameObject)?.SetActive(false);
                if (LoadBackground() == null) return;
                if (background != null) UnityEngine.Object.Destroy(background);
                background = new GameObject("Shmees Survival background", typeof(RectTransform), typeof(UnityEngine.UI.RawImage));
                background.transform.SetParent(menu.transform, false);
                background.transform.SetAsFirstSibling();
                var rect = (RectTransform)background.transform;
                rect.anchorMin = Vector2.zero; rect.anchorMax = Vector2.one; rect.offsetMin = rect.offsetMax = Vector2.zero;
                var image = background.GetComponent<UnityEngine.UI.RawImage>();
                image.texture = backgroundTexture; image.raycastTarget = false;
                // Fill the whole screen even if the menu rect is inset; keep 16:9 by cropping (AspectRatioFitter envelope).
                var fitter = background.AddComponent<UnityEngine.UI.AspectRatioFitter>();
                fitter.aspectMode = UnityEngine.UI.AspectRatioFitter.AspectMode.EnvelopeParent; fitter.aspectRatio = 16f / 9f;
            }
            catch (Exception error) { log?.LogWarning("Survival menu background unavailable: " + error.Message); }
        }

        private void DrawPage(float width, float height)
        {
            GUILayout.BeginArea(new Rect(24, 48, width - 48, height - 118));
            scroll = GUILayout.BeginScrollView(scroll);
            if (page == "Controls / How to Play")
            {
                if (GUILayout.Button("Customize Survival keys", buttonStyle, GUILayout.Height(38)))
                { page = "Customize Controls"; scroll = Vector2.zero; }
                GUILayout.Space(12);
                GUILayout.Label("STORY", headerStyle);
                SurvivalStory.DrawPage(headerStyle, textStyle);
                GUILayout.Space(12);
                GUILayout.Label("GETTING STARTED", headerStyle);
                GUILayout.Label("Two editions in the launcher: Tarkov Survival (empty pockets, the hard start) and Tarkov Survival (Soft): the standard kit, every skill at level 10 and a small starter cabin with a bedroll and a storage box near your first spawn on Woods. Same world and rules after that.", textStyle);
                GUILayout.Label("Soft edition only - fast travel: stand by one of your bedrolls and press " + Key("FastTravel") + ". You can go straight back to any map you have already walked to (never Labs) and you wake at your bedroll there if you have one. You take what you carry, packing up takes a few seconds (moving or losing health - a hit or a bleed - cancels it) and you rest ten minutes between trips. At night (21:00 - 05:00) the same window lets you sleep until morning: five seconds lying down, then you wake at 07:00.", textStyle);
                GUILayout.Space(8);
                GUILayout.Label("You start with empty pockets, a hatchet (Camper axe) and a 2x2 Waist pouch. Land six hits with a melee weapon on the same tree to gather wood. Bare hands cannot harvest. Every time you wake up after a death you have a fresh hatchet (everything else outside the pouch is lost); any Tarkov melee weapon chops.", textStyle);
                GUILayout.Space(12);
                GUILayout.Label("BASES", headerStyle);
                foreach (var line in new[]
                {
                    "Where: Woods, Shoreline and Lighthouse. Everything is wood: press " + Key("BuildMode") + " for build mode - left click builds, hold right click for the wheel to switch piece, " + Key("BuildMode") + " again leaves. The Building menu (" + Key("OpenBuildingMenu") + ") has every piece including furniture; " + Key("PlacePiece") + " builds too. Keys can be changed under Controls.",
                    "Placing: the ghost turns green when a spot is valid and shows the piece's stability and wood cost; red says why not. " + Key("RotatePiece") + " turns stairs and furniture; " + Key("CycleBuildingPiece") + " cycles pieces.",
                    "Floors: foundations (on log legs over slopes, up to 1.5 m; one placed beside another is built level with it), triangle foundations on foundation edges (or aim at the wall on that edge), short bridge floors, foundation steps up onto a raised deck. Shallow water doesn't get in the way.",
                    "Walls: walls, half walls, doorways and doors, window frames with shutters or wooden bars, hatch walls; walls and half walls also fit triangle edges.",
                    "Roofs: a flat roof rests on two opposite sides - each side a wall, doorway or window, or a log pillar in both of its corners (aim a pillar near a corner and it stands there; four pillars carry a roof with no walls). A wall or doorway between two rooms holds both roofs. Triangle roofs (two full walls, or corner pillars on those sides), pitched roofs on a finished flat roof; aim at a finished roof to build a second storey.",
                    "Getting up: U-shaped stairs fill a roofless foundation next to your house and arrive on its roof; a doorway between the house and the stairwell is built extra wide and tall so you can walk straight onto the stairs. Also ramps to a roof, and foundation steps.",
                    "Furnishing: table, chair, stool, bench, shelves, supply crate, weapon rack, rug, pillar, barricade, practice target (they back onto a wall when aimed near one; shoot the target and it calls the hit and the distance), lanterns, wall lanterns, standing torches and campfires for light (rest by your campfire and your wounds slowly mend - in the Standard edition more slowly, and only up to 60% of each body part; look at a light and press " + Key("UseDoor") + " to put it out or light it - a light you put out stays out until you light it again), a hanging sign with your own text. Outside: wooden spikes (they wound the legs of anyone who walks over them - bots do not avoid them, and they do not spare you), picket fences, a canvas canopy on four posts, a firewood pile and a camp banner. The build wheel has three rings - scroll the mouse wheel while it is open: structure, furnishing, yard and lights. The storage box and workbench are on the furnishing ring too.",
                    "Outside: high wooden walls (3 m log sections that snap end to end or round a corner) and a high wooden gate that opens and closes with the door key (" + Key("UseDoor") + "). Scavs and PMCs walk around your walls and closed doors and cannot shoot from the far side of one. Wooden spikes hurt whoever walks over them. A water barrel gives you a drink (" + Key("UseDoor") + ") - Soft edition +25 water every ten minutes, Standard +15 every fifteen; the chopping block is camp dressing.",
                    "Keeping things: bedrolls (several, named), storage boxes (12x25, real Tarkov items), a weapon workbench.",
                    "Demolish (Building > Demolish): all the wood back within a minute of placing a piece, half after; pieces something rests on come down last. Furniture, lights, signs, high walls/gates and the workbench are picked up whole at any time. A storage box can be picked up (full refund) once it is empty.",
                    "Finding home: more than 40 m from your nearest bedroll on the map, a line under the wood counter tells you how far your base is and which way to turn.",
                })
                    GUILayout.Label("• " + line, textStyle);
                GUILayout.Space(12);
                GUILayout.Label("WEAPON WORKBENCH", headerStyle);
                GUILayout.Label("Build a workbench from the Building menu (30 wood) at your base. Stand at it, aim at it and press the workbench key to swap or remove attachments on a gun you carry, using only parts you carry. Examine unfamiliar parts first, keep room in a bag or rig for the gun and for removed parts. Modding never repairs the gun.", textStyle);
                GUILayout.Space(12);
                GUILayout.Label("DEATH", headerStyle);
                GUILayout.Label("When you die, everything you carried is gone — except your Waist pouch (and whatever is inside it) and the items in your pockets' special slots. Base storage survives, and you wake up with a fresh hatchet. Choose where to wake up: any of your bedrolls, or a random spot in Woods.", textStyle);
                GUILayout.Space(12);
                GUILayout.Label("TRADERS", headerStyle);
                GUILayout.Label("Each trader lives on one map, so travel with a purpose: Therapist and Jaeger on Woods (where you start), Peacekeeper on Customs, Mechanic on Factory, Ragman on Interchange, Fence on Streets of Tarkov, Prapor on Reserve and Skier on Shoreline. Lighthouse has no trader - it is where the story ends. Walk up, aim at a trader and press the trader key: every trader sells a few supplies and some basic gear (complete with plates and parts, restocked every hour), buys your loose items for roubles, and has their own tasks. Camps are neutral ground: ordinary scavs won't start a fight there — but if you shoot one, that camp's truce is broken for a while. Bosses, Raiders and PMCs don't respect it. While a trader window is open you are completely safe: you take no damage and any bots near that camp are removed.", textStyle);
                GUILayout.Space(14);
                GUILayout.Label("The world renews while you stay: ordinary scavs return over time, and containers you empty slowly refill (about 25 minutes later, while you're away and out of sight). Search them again for fresh loot. Leaving the map and coming back does not reset containers you looted or loot you picked up; only rooms behind locked doors re-roll when you return. Bosses you take down stay gone for about 4 hours before they return.", textStyle);
                GUILayout.Space(12);
                GUILayout.Label("SKILLS", headerStyle);
                GUILayout.Label("Skills level up faster than in normal Tarkov (about 2.5x, weapon skills 2x) and never tire out during a long session. Health, stamina, food, water, medicine and combat are normal Tarkov.", textStyle);
                GUILayout.Space(12);
                GUILayout.Label("TRAVEL AND SAVING", headerStyle);
                GUILayout.Label("Travel through in-world transit points. Labs needs an access card. The game saves automatically and on important changes; leave through the pause menu and use Continue Survival next time. Tarkov's own combat, inventory, food and medical controls stay the same.", textStyle);
                GUILayout.Space(16);
                GUILayout.Label("CURRENT SURVIVAL BINDINGS", headerStyle);
                foreach (var entry in Bindings())
                    GUILayout.Label(BindingName(entry) + "  —  " + KeyName((KeyCode)entry.BoxedValue), textStyle);
                GUILayout.Space(12);
                GUILayout.Label("Use Customize Survival keys to change keyboard shortcuts. Crafting and Building open separate in-world menus; choose a recipe or preview there. This is a public beta: please report anything odd on the Discord (About page) with your BepInEx\\LogOutput.log.", textStyle);
            }
            else if (page == "Customize Controls")
            {
                GUILayout.Label("Select a key button, then press a single keyboard key. Escape cancels capture. Changes save immediately. Unbind disables that shortcut; Reset restores its default.", textStyle);
                GUILayout.Space(10);
                GUILayout.Label("These are Survival shortcuts. Choose keys that are unused in your Tarkov Settings; Tarkov combat and inventory bindings stay separate.", textStyle);
                GUILayout.Space(12);
                foreach (var entry in Bindings())
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(BindingName(entry), textStyle, GUILayout.Width(270));
                    if (GUILayout.Button(ReferenceEquals(awaitingKey, entry) ? "Press a key…" : KeyName((KeyCode)entry.BoxedValue), buttonStyle, GUILayout.Width(160), GUILayout.Height(34)))
                    { awaitingKey = entry; bindingStatus = "Press a keyboard key for " + BindingName(entry) + ". Escape cancels."; }
                    if (GUILayout.Button("Reset", buttonStyle, GUILayout.Width(90), GUILayout.Height(34)))
                    { awaitingKey = null; SetBinding(entry, (KeyCode)entry.DefaultValue); }
                    if (GUILayout.Button("Unbind", buttonStyle, GUILayout.Width(90), GUILayout.Height(34)))
                    { awaitingKey = null; SetBinding(entry, KeyCode.None); }
                    GUILayout.EndHorizontal();
                    GUILayout.Space(8);
                }
                if (awaitingKey != null && GUILayout.Button("Cancel key change", buttonStyle, GUILayout.Height(36)))
                { awaitingKey = null; bindingStatus = "Key change cancelled."; }
                if (bindingStatus != null) { GUILayout.Space(12); GUILayout.Label(bindingStatus, textStyle); }
            }
            else if (page == "Credits")
            {
                GUILayout.Label("Survival concept and project direction\nShmees", textStyle);
                GUILayout.Space(20);
                GUILayout.Label("Respawn engine\nRedeploy 1.1.2 — maschine\nMIT License, copyright 2026 maschine", textStyle);
                GUILayout.Space(20);
                GUILayout.Label("Offline framework\nSPT / SP-Tushonka contributors\n\nMod runtime\nBepInEx and Harmony contributors\n\nOriginal game\nEscape from Tarkov — Battlestate Games", textStyle);
                GUILayout.Space(20);
                GUILayout.Label("Trader models\nMade with MakeHuman / MPFB (CC0)\nClothing by Elvaerwyn, Mindfront, DredNicolson and punkduck (CC-BY 4.0)\nand CC0 MakeHuman community assets", textStyle);
            }
            else if (page == "About")
            {
                GUILayout.Label("Tarkov Survival " + ModVersion() + " - public beta", headerStyle);
                GUILayout.Label("A single-player survival mod for SPT 4.1.6 by Shmees. Bugs and ideas: the Discord below (attach BepInEx\\LogOutput.log).", textStyle);
                GUILayout.Space(16);
                if (GUILayout.Button("https://shmees.dev", buttonStyle, GUILayout.Height(48)))
                    Application.OpenURL("https://shmees.dev");
                GUILayout.Space(16);
                if (GUILayout.Button("https://www.youtube.com/@Shmees14", buttonStyle, GUILayout.Height(48)))
                    Application.OpenURL("https://www.youtube.com/@Shmees14");
                GUILayout.Space(16);
                if (GUILayout.Button("https://discord.gg/yPWMqtwACm", buttonStyle, GUILayout.Height(48)))
                    Application.OpenURL("https://discord.gg/yPWMqtwACm");
            }
            GUILayout.EndScrollView();
            GUILayout.EndArea();
            if (GUI.Button(new Rect(width * .5f - 100, height - 56, 200, 38), "Back", buttonStyle)) Close();
        }

        private static string ModVersion() => Chainloader.PluginInfos.TryGetValue("com.shmees.tarkovsurvival.world", out var info) ? info.Metadata.Version.ToString() : "";

        private static IEnumerable<ConfigEntryBase> SurvivalKeys() => Chainloader.PluginInfos.Values
            .Where(info => info.Metadata.GUID.StartsWith("com.shmees.tarkovsurvival.", StringComparison.Ordinal))
            .SelectMany(info => info.Instance.Config.Keys.Select(key => info.Instance.Config[key]))
            .Where(entry => entry.BoxedValue is KeyCode);

        private static IEnumerable<ConfigEntryBase> Bindings() => SurvivalKeys()
            .Where(entry => entry.Definition.Section == "Controls")
            .OrderBy(BindingName, StringComparer.Ordinal);

        private bool SetBinding(ConfigEntryBase entry, KeyCode key)
        {
            if (key == KeyCode.Escape || !Enum.IsDefined(typeof(KeyCode), key))
            { bindingStatus = "Escape is reserved for closing and cancelling."; return false; }
            var conflict = key == KeyCode.None ? null : SurvivalKeys().FirstOrDefault(other =>
                !ReferenceEquals(other, entry) && (KeyCode)other.BoxedValue == key);
            if (conflict != null)
            {
                bindingStatus = KeyName(key) + " is already assigned to " + BindingName(conflict) + ". Choose another key or unbind that action first.";
                return false;
            }
            var old = entry.BoxedValue;
            var config = entry.ConfigFile;
            bool automatic = config.SaveOnConfigSet;
            try
            {
                config.SaveOnConfigSet = false;
                entry.BoxedValue = key;
                config.Save();
                bindingStatus = BindingName(entry) + " saved: " + KeyName(key) + ".";
                return true;
            }
            catch (Exception)
            {
                entry.BoxedValue = old;
                bindingStatus = "Could not save this key. The previous binding is still active.";
                return false;
            }
            finally { config.SaveOnConfigSet = automatic; }
        }

        private static string KeyName(KeyCode key) => KeyLabel.Of(key);
        // The player's key for a Survival control, or null when it is unbound or unknown (loading tips use it).
        internal static string KeyFor(string setting)
        {
            try
            {
                var entry = Bindings().FirstOrDefault(candidate => candidate.Definition.Key == setting);
                if (entry == null || (KeyCode)entry.BoxedValue == KeyCode.None) return null;
                return KeyName((KeyCode)entry.BoxedValue);
            }
            catch (Exception) { return null; }
        }
        // The player's current key for a Survival control (How to Play text follows rebinding).
        private static string Key(string setting)
        {
            var entry = Bindings().FirstOrDefault(candidate => candidate.Definition.Key == setting);
            return entry == null ? "Unbound" : KeyName((KeyCode)entry.BoxedValue);
        }

        private static string BindingName(ConfigEntryBase entry)
        {
            switch (entry.Definition.Key)
            {
                case "CycleBuildingPiece": return "Cycle building piece";
                case "PlaceBedroll": return "Place bedroll";
                case "PlacePiece": return "Build selected piece";
                case "PreviewFoundation": return "Preview foundation";
                case "UseDoor": return "Use wooden door";
                case "InteractWithStorage": return "Open base storage";
                case "InteractWithWorkbench": return "Use base weapon workbench";
                case "InteractWithTraderTasks": return "Trader supplies / tasks";
                case "PlaceStorage": return "Place storage box";
                case "SaveCampaign": return "Save now";
                case "RegistrationKey": return "Storage diagnostic";
                case "OpenCraftingMenu": return "Open crafting menu";
                case "OpenBuildingMenu": return "Open building menu";
                case "BuildMode": return "Build mode on / off";
                case "FastTravel": return "Fast travel (Soft edition)";
                default: return entry.Definition.Key;
            }
        }
    }
}
