using System;
using System.Linq;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // One Tarkov-style look for every Survival IMGUI window (shop, workbench, crafting/building, death chooser, menu
    // pages, status notices): near-black olive panels with a thin amber rim, warm beige text, muted-gold accents and
    // clear hover / pressed / selected / disabled button states. Uses Tarkov's own UI font (Bender) when the game has
    // it loaded; nothing is shipped. Wrap drawing in `using (SurvivalSkin.Use())` inside OnGUI.
    internal static class SurvivalSkin
    {
        internal static readonly Color Text = new Color(.86f, .83f, .74f);
        internal static readonly Color DimText = new Color(.60f, .58f, .52f);
        internal static readonly Color Gold = new Color(.95f, .84f, .52f);
        internal static readonly Color Amber = new Color(.52f, .43f, .26f);
        internal static readonly Color Good = new Color(.62f, .80f, .48f);
        internal static readonly Color Bad = new Color(.90f, .42f, .36f);
        private static readonly Color PanelFill = new Color(.055f, .06f, .052f, .97f);
        private static readonly Color RowFill = new Color(.085f, .09f, .078f, .95f);

        private static GUISkin skin;
        private static GUIStyle title, header, hint, row, notice, selected, price, good, bad;
        internal static Font Font { get; private set; }
        internal static string FontName => Font != null ? Font.name : "default";

        internal static GUIStyle Title { get { Build(); return title; } }
        internal static GUIStyle Header { get { Build(); return header; } }
        internal static GUIStyle Hint { get { Build(); return hint; } }
        internal static GUIStyle Row { get { Build(); return row; } }
        internal static GUIStyle Notice { get { Build(); return notice; } }
        internal static GUIStyle Selected { get { Build(); return selected; } }
        internal static GUIStyle Price { get { Build(); return price; } }
        internal static GUIStyle GoodText { get { Build(); return good; } }
        internal static GUIStyle BadText { get { Build(); return bad; } }

        internal struct Scope : IDisposable
        {
            private readonly GUISkin old;
            internal Scope(GUISkin previous) { old = previous; }
            public void Dispose() { if (old != null) GUI.skin = old; }
        }

        // Only valid inside OnGUI.
        internal static Scope Use()
        {
            var previous = GUI.skin;
            Build();
            GUI.skin = skin;
            return new Scope(previous);
        }

        // Full-screen dim behind a modal Survival window.
        internal static void Dim(float alpha = .45f)
        {
            if (Event.current.type != EventType.Repaint) return;
            var old = GUI.color; GUI.color = new Color(0, 0, 0, alpha);
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
            GUI.color = old;
        }

        private static void Build()
        {
            if (skin != null) return;
            var source = GUI.skin;
            skin = ScriptableObject.Instantiate(source);
            skin.name = "Tarkov Survival skin";
            skin.hideFlags = HideFlags.HideAndDontSave;
            try
            {
                Font = Resources.FindObjectsOfTypeAll<Font>()
                    .Where(f => f != null && f.name.IndexOf("bender", StringComparison.OrdinalIgnoreCase) >= 0)
                    .OrderBy(f => f.name.IndexOf("bold", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0).ThenBy(f => f.name.Length)
                    .FirstOrDefault();
            }
            catch { Font = null; }
            if (Font != null) skin.font = Font;

            var face = Tex(new Color(.11f, .115f, .10f, 1f), new Color(.22f, .21f, .17f, 1f));
            var hover = Tex(new Color(.18f, .17f, .13f, 1f), Amber);
            var pressed = Tex(new Color(.26f, .22f, .14f, 1f), Gold);
            var on = Tex(new Color(.20f, .18f, .12f, 1f), Gold);
            var panel = Tex(PanelFill, Amber, 3);
            var box = Tex(new Color(.07f, .075f, .065f, .96f), Amber);
            var field = Tex(new Color(.03f, .035f, .03f, 1f), new Color(.30f, .28f, .22f, 1f));
            var fieldFocus = Tex(new Color(.04f, .045f, .035f, 1f), Gold);
            var track = Tex(new Color(.05f, .055f, .048f, 1f), new Color(.12f, .12f, .10f, 1f));
            var thumb = Tex(new Color(.30f, .27f, .20f, 1f), new Color(.40f, .35f, .24f, 1f));

            Set(skin.label, null, Text); skin.label.fontSize = 15;
            skin.button.normal.background = face; skin.button.hover.background = hover; skin.button.active.background = pressed;
            skin.button.focused.background = hover;
            skin.button.onNormal.background = on; skin.button.onHover.background = on; skin.button.onActive.background = pressed;
            skin.button.normal.textColor = Text; skin.button.hover.textColor = Color.white; skin.button.active.textColor = Gold;
            skin.button.focused.textColor = Color.white; skin.button.onNormal.textColor = Gold; skin.button.onHover.textColor = Gold; skin.button.onActive.textColor = Gold;
            skin.button.border = new RectOffset(2, 2, 2, 2); skin.button.fontSize = 15; skin.button.fontStyle = FontStyle.Bold;
            skin.toggle.normal.textColor = Text; skin.toggle.onNormal.textColor = Gold; skin.toggle.hover.textColor = Color.white;
            Set(skin.box, box, Text); skin.box.border = new RectOffset(2, 2, 2, 2); skin.box.fontSize = 15; skin.box.wordWrap = true;
            skin.box.alignment = TextAnchor.MiddleCenter; skin.box.padding = new RectOffset(12, 12, 6, 6);
            skin.window.normal.background = panel; skin.window.onNormal.background = panel;
            skin.window.normal.textColor = Gold; skin.window.onNormal.textColor = Gold;
            skin.window.border = new RectOffset(3, 3, 5, 3); skin.window.fontSize = 17; skin.window.fontStyle = FontStyle.Bold;
            skin.window.alignment = TextAnchor.UpperCenter;
            foreach (var style in new[] { skin.textField, skin.textArea })
            {
                style.normal.background = field; style.hover.background = field; style.focused.background = fieldFocus;
                style.onNormal.background = field; style.onFocused.background = fieldFocus;
                style.normal.textColor = Text; style.hover.textColor = Text; style.focused.textColor = Color.white;
                style.border = new RectOffset(2, 2, 2, 2); style.padding = new RectOffset(8, 8, 5, 5);
            }
            skin.settings.cursorColor = Gold; skin.settings.selectionColor = new Color(.52f, .43f, .26f, .7f);
            skin.verticalScrollbar.normal.background = track; skin.horizontalScrollbar.normal.background = track;
            skin.verticalScrollbar.border = new RectOffset(2, 2, 2, 2); skin.horizontalScrollbar.border = new RectOffset(2, 2, 2, 2);
            foreach (var style in new[] { skin.verticalScrollbarThumb, skin.horizontalScrollbarThumb })
            { style.normal.background = thumb; style.hover.background = Tex(new Color(.40f, .35f, .24f, 1f), Gold); style.active.background = style.hover.background; style.border = new RectOffset(2, 2, 2, 2); }
            skin.scrollView.normal.background = null;

            title = new GUIStyle(skin.label) { fontSize = 22, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = Gold } };
            header = new GUIStyle(skin.label) { fontSize = 15, fontStyle = FontStyle.Bold, normal = { textColor = Gold } };
            hint = new GUIStyle(skin.label) { fontSize = 13, wordWrap = true, normal = { textColor = DimText } };
            price = new GUIStyle(skin.label) { fontSize = 15, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleRight, normal = { textColor = Gold } };
            good = new GUIStyle(skin.label) { fontSize = 15, wordWrap = true, normal = { textColor = Good } };
            bad = new GUIStyle(skin.label) { fontSize = 15, wordWrap = true, normal = { textColor = Bad } };
            row = new GUIStyle(skin.box) { normal = { background = Tex(RowFill, new Color(.16f, .155f, .13f, 1f)) } };
            notice = new GUIStyle(skin.box) { fontSize = 15, normal = { background = Tex(new Color(.06f, .065f, .055f, .94f), Amber, 2), textColor = Text } };
            selected = new GUIStyle(skin.button) { normal = { background = on, textColor = Gold } };
        }

        private static void Set(GUIStyle style, Texture2D background, Color color)
        {
            if (background != null) style.normal.background = background;
            style.normal.textColor = color; style.hover.textColor = color; style.active.textColor = color;
        }

        // 16x16 nine-slice texture: fill, a 1 px rim, and an optional thicker top accent.
        private static Texture2D Tex(Color fill, Color rim, int top = 1)
        {
            const int size = 16;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Point };
            var pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    bool edge = x == 0 || x == size - 1 || y == 0 || y >= size - top;
                    pixels[y * size + x] = edge ? rim : fill;
                }
            texture.SetPixels(pixels); texture.Apply(false, true);
            return texture;
        }
    }

    // Readable key names for hints and How to Play (both plugins compile this file).
    internal static class KeyLabel
    {
        internal static string Of(KeyCode key)
        {
            switch (key)
            {
                case KeyCode.None: return "Unbound";
                case KeyCode.Comma: return ", (comma)";
                case KeyCode.Period: return ". (period)";
                case KeyCode.KeypadPlus: return "Numpad +";
                case KeyCode.KeypadEnter: return "Numpad Enter";
                case KeyCode.KeypadMultiply: return "Numpad *";
                default: return key.ToString().Replace("Keypad", "Numpad ").Replace("Alpha", "");
            }
        }
        internal static string Of(BepInEx.Configuration.ConfigEntry<KeyCode> entry) => entry == null ? "Unbound" : Of(entry.Value);
    }
}
