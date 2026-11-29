using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Native item icons for the Survival IMGUI windows (Claude, Nov 24): asks Tarkov's own icon loader
    // (ItemViewFactory.LoadItemIcon) for the item's icon - the same pictures the inventory shows - and draws its sprite.
    // Buy-list offers only have a template, so one item per template is created with the game's item factory just to be
    // pictured (never added to any inventory). Found by reflection once; if anything is missing, no icon is drawn.
    internal static class SurvivalIcons
    {
        private static MethodInfo loadIcon;
        private static PropertyInfo spriteProperty;
        private static bool searched;
        private static readonly Dictionary<string, object> byTemplate = new Dictionary<string, object>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Item> samples = new Dictionary<string, Item>(StringComparer.Ordinal);
        internal static int Drawn;   // QA counter
        internal static string Error;
        internal static string State => "loader=" + (loadIcon == null ? "none" : loadIcon.DeclaringType.Name + "." + loadIcon.Name + "(" + loadIcon.GetParameters().Length + ")") +
            " sprite=" + (spriteProperty?.Name ?? "none") + " icons=" + byTemplate.Count + " nonNull=" + byTemplate.Values.Count(v => v != null) +
            " samples=" + samples.Values.Count(v => v != null) + "/" + samples.Count + " drawn=" + Drawn + (Error == null ? "" : " error=" + Error) +
            " firstIcon=" + (byTemplate.Values.FirstOrDefault(v => v != null)?.GetType().FullName ?? "-");

        private static bool Ready()
        {
            if (searched) return loadIcon != null;
            searched = true;
            try
            {
                Type[] types;
                try { types = typeof(Item).Assembly.GetTypes(); }
                catch (ReflectionTypeLoadException partial) { types = partial.Types.Where(type => type != null).ToArray(); }
                // Any static LoadItemIcon(Item[, optional...]) - the name of its declaring class differs between builds.
                foreach (var type in types)
                {
                    MethodInfo[] methods;
                    try { methods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly); }
                    catch { continue; }
                    loadIcon = methods.FirstOrDefault(method => method.Name == "LoadItemIcon" && method.GetParameters().Length >= 1 &&
                        method.GetParameters()[0].ParameterType.IsAssignableFrom(typeof(Item)) &&
                        method.GetParameters().Skip(1).All(parameter => parameter.IsOptional));
                    if (loadIcon != null) break;
                }
                if (loadIcon == null) Error = "no static LoadItemIcon(Item) among " + types.Length + " types";
            }
            catch (Exception error) { loadIcon = null; Error = "search: " + error.Message; }
            return loadIcon != null;
        }

        private static object IconFor(string template, Func<Item> item)
        {
            if (!Ready() || string.IsNullOrEmpty(template)) return null;
            if (byTemplate.TryGetValue(template, out var cached)) return cached;
            object icon = null;
            try
            {
                var subject = item();
                if (subject != null)
                {
                    var arguments = loadIcon.GetParameters().Select((parameter, index) => index == 0 ? (object)subject : parameter.DefaultValue).ToArray();
                    icon = loadIcon.Invoke(null, arguments);
                    if (icon != null && spriteProperty == null)
                        spriteProperty = icon.GetType().GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).FirstOrDefault(property => property.PropertyType == typeof(Sprite));
                }
            }
            catch (Exception error) { icon = null; Error = "load: " + (error.InnerException ?? error).Message; }
            byTemplate[template] = icon;
            return icon;
        }

        private static Item Sample(string template)
        {
            if (samples.TryGetValue(template, out var item)) return item;
            try
            {
                var factory = Singleton<ItemFactory>.Instance;
                item = factory?.CreateItem(factory.NextId, template, null);
            }
            catch (Exception error) { item = null; Error = "sample: " + error.Message; }
            samples[template] = item;
            return item;
        }

        // QA: load a template's icon outside OnGUI and describe the sprite it resolves to.
        internal static string Probe(string template)
        {
            var icon = IconFor(template, () => Sample(template));
            Sprite sprite = null;
            try { sprite = icon == null || spriteProperty == null ? null : spriteProperty.GetValue(icon) as Sprite; } catch { }
            return State + " | sprite " + (sprite == null ? "null" : sprite.name + " " + sprite.textureRect.width + "x" + sprite.textureRect.height);
        }

        internal static void Draw(Rect area, Item item) { if (item != null) Draw(area, IconFor(item.TemplateId.ToString(), () => item)); }

        internal static void Draw(Rect area, string template) => Draw(area, IconFor(template, () => Sample(template)));

        private static void Draw(Rect area, object icon)
        {
            if (icon == null || spriteProperty == null || Event.current.type != EventType.Repaint) return;
            Sprite sprite;
            try { sprite = spriteProperty.GetValue(icon) as Sprite; } catch { return; }
            if (sprite == null || sprite.texture == null) return;
            var rect = sprite.textureRect; var texture = sprite.texture;
            float scale = Mathf.Min(area.width / rect.width, area.height / rect.height);
            var fit = new Rect(area.x + (area.width - rect.width * scale) * .5f, area.y + (area.height - rect.height * scale) * .5f, rect.width * scale, rect.height * scale);
            GUI.DrawTextureWithTexCoords(fit, texture, new Rect(rect.x / texture.width, rect.y / texture.height, rect.width / texture.width, rect.height / texture.height));
            Drawn++;
        }
    }
}
