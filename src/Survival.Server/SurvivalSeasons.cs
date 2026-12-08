using System.Runtime.CompilerServices;
using HarmonyLib;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Weather;
using SPTarkov.Server.Core.Models.Spt.Weather;
using SPTarkov.Common.Models.Logging;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Utils;

namespace TarkovSurvival.Server;

// Seasons & Atmosphere (Dec 7 2026, Shmees: 7 in-game days per season, everyone starts in summer). The client keeps
// the season clock (in-game time spent in the world) and tells the server which season it is; the server sets SPT's
// own weather season override, so the next generated map uses the game's native summer / autumn / winter (real snow) /
// spring look. Weather stays the game's own generated weather, with one optional touch made to the values the
// client is sent (no new effects, so nothing can band or streak): morning fog between 05:00 and 08:00 on some days.
// (Storms were built and then moved to a later update by Shmees, Dec 7.) Survival profiles only;
// any other profile clears the override back to SPT's calendar and gets the weather untouched.
public sealed record SeasonRequest(int Season, bool MorningFog = true) : IRequestData;
public sealed record SeasonResponse(bool Applied, string? Season, string? Reason);

[Injectable]
public sealed class SurvivalSeasonRouter(JsonUtil json, SaveServer saves, WeatherConfig weather, ISptLogger<SurvivalSeasonRouter> logger) : StaticRouter(json,
[
    new RouteAction<SeasonRequest>("/survival/season", (_, request, id, _, cancellation) =>
    {
        cancellation.ThrowIfCancellationRequested();
        SeasonResponse response;
        try
        {
            if (!SurvivalEdition.Matches(saves.GetProfile(id)?.ProfileInfo?.Edition))
            { weather.OverrideSeason = null; SurvivalSeasons.Active = null; response = new(false, null, "Survival profile required."); }
            else if (request.Season is < 0 or > 3)
                response = new(false, null, "Season must be 0-3 (summer, autumn, winter, spring).");
            else
            {
                var season = (Season)request.Season;
                if (weather.OverrideSeason != season) logger.Info("Tarkov Survival season: " + season + ".");
                weather.OverrideSeason = season;
                SurvivalSeasons.Active = new SurvivalSeasons.State(id.ToString(), season, request.MorningFog);
                response = new(true, season.ToString(), null);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        { response = new(false, null, "Season unavailable: " + error.Message); }
        return ValueTask.FromResult(json.Serialize(response)!);
    })
]);

[Injectable(TypePriority = OnLoadOrder.PostLoad + 2)]
public sealed class SurvivalSeasons(ISptLogger<SurvivalSeasons> modLogger) : IOnLoad
{
    public sealed record State(string Profile, Season Season, bool MorningFog);
    internal static volatile State? Active;

    public const double MorningFog = 0.016;      // SPT's clear-day fog is 0.0013-0.006
    public const int FogDaysInTen = 6;           // about six mornings in ten are foggy
    

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var target = AccessTools.DeclaredMethod(typeof(WeatherController), nameof(WeatherController.GenerateLocal), [typeof(MongoId)])
                ?? throw new MissingMethodException(nameof(WeatherController.GenerateLocal));
            new Harmony("com.shmees.tarkovsurvival.seasons").Patch(target, postfix: new HarmonyMethod(typeof(SurvivalSeasons), nameof(AfterWeather)));
            modLogger.Success("Tarkov Survival seasons enabled (morning fog follows the client's setting).");
        }
        catch (Exception error) { modLogger.Warning("Tarkov Survival seasons weather touches unavailable: " + error.Message); }
        return Task.CompletedTask;
    }

    private static void AfterWeather(MongoId __0, GetLocalWeatherResponseData __result)
    {
        var state = Active;
        if (state == null || __result?.Weather == null || state.Profile != __0.ToString()) return;
        foreach (var w in __result.Weather) Touch(w, state);
    }

    // SPT caches generated weather and hands the same entries out again, so each pass starts from the entry's original
    // fog (remembered the first time it is seen): a season or setting change then also takes the morning fog away again.
    private static readonly ConditionalWeakTable<Weather, StrongBox<double?>> OriginalFog = new();

    public static void Touch(Weather w, State state)
    {
        if (w == null) return;
        w.Fog = OriginalFog.GetValue(w, e => new StrongBox<double?>(e.Fog)).Value;
        long stamp = w.Timestamp ?? 0;
        int roll = (int)((stamp / 3600 * 2654435761L) & 0x7fffffff) % 10;   // stable per in-raid hour
        int hour = Hour(w.Time);
        if (state.MorningFog && state.Season != Season.WINTER && hour is >= 5 and < 8 && roll < FogDaysInTen && (w.Rain ?? 1) <= 1)
            w.Fog = Math.Max(w.Fog ?? 0, MorningFog);
    }

    public static int Hour(string? time)
    {
        if (string.IsNullOrEmpty(time)) return -1;
        string clock = time.Length >= 8 ? time[^8..] : time;
        return int.TryParse(clock.Split(':')[0], out int h) ? h : -1;
    }
}
