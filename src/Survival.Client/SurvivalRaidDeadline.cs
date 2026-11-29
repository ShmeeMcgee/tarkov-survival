using System;
using System.Text;
using BepInEx.Configuration;
using BepInEx.Logging;
using EFT;
using EFT.UI.BattleTimer;
using HarmonyLib;

namespace TarkovSurvival.Client
{
    internal static class SurvivalRaidDeadline
    {
        private static ConfigEntry<bool> enabled;
        private static ManualLogSource log;
        private static LocalGame activeGame;

        public static void Attach(Harmony harmony, ConfigEntry<bool> setting, ManualLogSource logger)
        {
            enabled = setting;
            log = logger;
            var create = AccessTools.DeclaredMethod(typeof(EndByTimerScenario), "Create",
                new[] { typeof(EndByTimerScenario.IGame) });
            var show = AccessTools.DeclaredMethod(typeof(MainTimerPanel), "Show",
                new[] { typeof(DateTime), typeof(StringBuilder), typeof(EMainTimerState) });
            var display = AccessTools.DeclaredMethod(typeof(MainTimerPanel), "DisplayTimer", Type.EmptyTypes);
            if (create == null || show == null || display == null)
            {
                log.LogWarning("The 40743 local raid deadline or countdown hooks could not be resolved.");
                return;
            }

            var observer = typeof(SurvivalRaidDeadline);
            harmony.Patch(create, postfix: new HarmonyMethod(observer, nameof(AfterCreate)));
            harmony.Patch(show, postfix: new HarmonyMethod(observer, nameof(AfterShowCountdown)));
            harmony.Patch(display, prefix: new HarmonyMethod(observer, nameof(BeforeDisplayCountdown)));
        }

        private static void AfterCreate(EndByTimerScenario.IGame __0, EndByTimerScenario __result)
        {
            if (!enabled.Value || !(__0 is LocalGame game) || __result == null)
                return;
            var side = game.Profile?.Info?.Side;
            if ((side != EPlayerSide.Usec && side != EPlayerSide.Bear) || !SurvivalProfile.Matches(game.Profile.Id))
                return;

            // The scenario's only Update responsibility is calling StopGame at expiry.
            // The separate elapsed-time source is still used by bots and the environment.
            __result.enabled = false;
            activeGame = game;
            log.LogInfo("Disabled the MIA deadline for this local PMC raid.");
        }

        private static void AfterShowCountdown(MainTimerPanel __instance)
        {
            if (activeGame != null)
                __instance.HideTimer();
        }

        private static bool BeforeDisplayCountdown() => activeGame == null;
    }
}
