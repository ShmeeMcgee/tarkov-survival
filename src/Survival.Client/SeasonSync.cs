using System;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Seasons (Dec 7 2026): tells the server which season the active Survival character is in, so the next generated
    // map uses SPT's native season (winter = real snow). Checked every 20 s and on every new world; sent only when the
    // season or the weather switches change. A season change shows once: it takes effect from the next map you load.
    internal static class SeasonSync
    {
        // The raid takes its season from the client's backend session (EFT.LocalGame reads IEftSession.Season), which
        // the game fills from a weather request at login - before this mod has told the server the season. So the
        // confirmed season is also written into the session, and the next map loads with it (winter = snow).
        internal static string SessionSeason;   // QA
        private static void ApplyToSession(int season, ManualLogSource log)
        {
            try
            {
                // The game registers its app as TarkovApplication, not as ClientApplication<IEftSession>.
                var app = Singleton<TarkovApplication>.Instantiated ? Singleton<TarkovApplication>.Instance : UnityEngine.Object.FindObjectOfType<TarkovApplication>();
                var session = app?.GetClientBackEndSession();
                if (session == null) { log?.LogWarning("Season: no client session yet."); return; }
                const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                for (var type = session.GetType(); type != null; type = type.BaseType)
                {
                    var field = type.GetField("_season", all);
                    if (field != null)
                    {
                        field.SetValue(session, Enum.ToObject(field.FieldType, season));
                        SessionSeason = field.GetValue(session)?.ToString();
                        return;
                    }
                    var property = type.GetProperty("Season", all | System.Reflection.BindingFlags.DeclaredOnly);
                    if (property != null && property.CanWrite)
                    {
                        property.SetValue(session, Enum.ToObject(property.PropertyType, season), null);
                        SessionSeason = property.GetValue(session, null)?.ToString();
                        return;
                    }
                }
                log?.LogWarning("Season: no writable season on " + session.GetType().FullName + ".");
            }
            catch (Exception error) { log?.LogWarning("Season could not be set on the session: " + error.GetBaseException().Message); }
        }

        private static float next; private static string sent; private static bool busy; private static GameWorld lastWorld;
        internal static string LastReply;   // QA
        private static int appliedSeason = -1;

        internal static void Tick(ManualLogSource log)
        {
            var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            if (!ReferenceEquals(world, lastWorld)) { lastWorld = world; next = 0; }
            if (busy || Time.realtimeSinceStartup < next) return;
            next = Time.realtimeSinceStartup + 20f;
            string profile = world?.MainPlayer?.ProfileId ?? SurvivalProfile.ActiveId;
            if (string.IsNullOrEmpty(profile) || !SurvivalProfile.IsActive) return;
            var settings = SeasonClock.Load();
            int season = SeasonClock.Current(profile, out _);
            if (season < 0) return;
            string key = season + "|" + settings.MorningFog;
            // The client session can be missing at boot: keep retrying here (main thread) until it holds our season.
            if (sent != null && sent.StartsWith(season + "|", StringComparison.Ordinal) && appliedSeason != season)
            {
                ApplyToSession(season, null);
                if (SessionSeason != null) { appliedSeason = season; log?.LogInfo("Season set on the client session: " + SessionSeason + "."); }
            }
            if (key == sent) return;
            Send(season, settings, key, log, sent != null && world != null);
        }

        private static async void Send(int season, SeasonClock.Settings settings, string key, ManualLogSource log, bool announce)
        {
            busy = true;
            try
            {
                string body = "{\"Season\":" + season + ",\"MorningFog\":" + (settings.MorningFog ? "true" : "false") + "}";
                LastReply = await SPT.Common.Http.RequestHandler.PostJsonAsync("/survival/season", body);
                bool changed = sent != null && !sent.StartsWith(season + "|", StringComparison.Ordinal);
                sent = key;
                appliedSeason = -1; SessionSeason = null;   // Tick applies it to the client session on the main thread
                log?.LogInfo("Season sent: " + SeasonClock.Names[season] + " (" + LastReply + ").");
                if (announce && changed)
                    SurvivalFeedback.Report(season == 2 ? "Winter has come. Snow arrives with the next map you load - keep a fire going."
                        : SeasonClock.Names[season] + " has come. You'll see it from the next map you load.");
            }
            catch (Exception error) { log?.LogWarning("Season could not be sent: " + error.GetBaseException().Message); }
            finally { busy = false; }
        }
    }
}
