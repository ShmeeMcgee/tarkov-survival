using System;
using CommonAssets.Scripts.Game;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.Interactive.SecretExfiltrations;
using EFT.InventoryLogic;
using EFT.Dialogs;
using EFT.UI;
using EFT.Vehicle;
using HarmonyLib;

namespace TarkovSurvival.Client
{
    // Transits have their own TransitPoint/controller path. Stock exfils end the session.
    internal static class SurvivalWorldExitGuard
    {
        private static string leavingProfile, leavingMap;
        private static float leavingUntil;

        internal static bool TakeLivingExit(string profile, string map)
        {
            bool matches = UnityEngine.Time.realtimeSinceStartup < leavingUntil &&
                string.Equals(profile, leavingProfile, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(map, leavingMap, StringComparison.OrdinalIgnoreCase);
            if (matches) { leavingProfile = null; leavingMap = null; leavingUntil = 0; }
            return matches;
        }
        public static void Attach(Harmony harmony)
        {
            var patch = typeof(SurvivalWorldExitGuard);
            foreach (var type in new[] { typeof(ExfiltrationPoint), typeof(ScavExfiltrationPoint),
                typeof(SharedExfiltrationPoint), typeof(SecretExfiltrationPoint) })
                harmony.Patch(AccessTools.DeclaredMethod(type, nameof(ExfiltrationPoint.InfiltrationMatch)),
                    prefix: new HarmonyMethod(patch, nameof(BeforeEligibility)));
            foreach (var type in new[] { typeof(ExfiltrationPoint), typeof(SecretExfiltrationPoint) })
            {
                harmony.Patch(AccessTools.DeclaredMethod(type, nameof(ExfiltrationPoint.Proceed),
                    new[] { typeof(Player), typeof(bool) }),
                    prefix: new HarmonyMethod(patch, nameof(BeforeProceed)));
                harmony.Patch(AccessTools.DeclaredMethod(type, nameof(ExfiltrationPoint.TransferExitItem),
                    new[] { typeof(Player), typeof(Item) }),
                    prefix: new HarmonyMethod(patch, nameof(BeforeEligibility)));
            }
            harmony.Patch(AccessTools.DeclaredMethod(typeof(EndByExitTrigerScenario), nameof(EndByExitTrigerScenario.StartExtraction)),
                prefix: new HarmonyMethod(patch, nameof(BeforeCountdown)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(LocalGame), "Stop",
                new[] { typeof(string), typeof(ExitStatus), typeof(string), typeof(float) }),
                prefix: new HarmonyMethod(patch, nameof(BeforeStop)) { priority = Priority.First });
            harmony.Patch(AccessTools.DeclaredMethod(typeof(ClientTransitController), "OpenTransferItemsScreen",
                new[] { typeof(Player), typeof(int), typeof(string), typeof(JsonType.EDateTime) }),
                prefix: new HarmonyMethod(patch, nameof(BeforeTransitDelivery)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(BTRView), "OpenTransferItemsScreen"),
                prefix: new HarmonyMethod(patch, nameof(BeforeCargoAccess)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(TraderDialogScreen), "HandlePurchaseService"),
                prefix: new HarmonyMethod(patch, nameof(BeforeDialogService)));
            foreach (var show in AccessTools.GetDeclaredMethods(typeof(TransferItemsInRaidScreen)))
                if (show.Name == "Show")
                    harmony.Patch(show, prefix: new HarmonyMethod(patch, nameof(BeforeCargoScreen)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(TransferItemsInRaidScreen), "ApplyTransferHandler"),
                prefix: new HarmonyMethod(patch, nameof(BeforeCargoAccess)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(TransferItemsController),
                nameof(TransferItemsController.MoveItemsFromTempStashToTransferStash)),
                prefix: new HarmonyMethod(patch, nameof(BeforeProceed)));
        }

        private static bool IsSurvivalPlayer(Player player) => player != null && player.IsYourPlayer &&
            SurvivalProfile.Matches(player.ProfileId) && Singleton<AbstractGame>.Instantiated &&
            Singleton<AbstractGame>.Instance is LocalGame;

        private static bool BeforeEligibility(Player __0, ref bool __result)
        {
            if (!IsSurvivalPlayer(__0)) return true;
            __result = false;
            return false;
        }

        private static bool BeforeProceed(Player __0) => !IsSurvivalPlayer(__0);
        private static bool BeforeCountdown(Player __1) => !IsSurvivalPlayer(__1);

        private static bool BeforeCargoScreen() => !Singleton<GameWorld>.Instantiated ||
            !IsSurvivalPlayer(Singleton<GameWorld>.Instance.MainPlayer);

        private static bool BeforeCargoAccess()
        {
            if (BeforeCargoScreen()) return true;
            EFT.Communications.NotificationManager.DisplayMessageNotification("Stash delivery is unavailable in Survival.");
            return false;
        }

        private static bool BeforeDialogService(DialogAction __0) =>
            !(__0 is DialogPurchaseServiceAction service) || service.ServiceType != ETraderServiceType.BtrItemsDelivery ||
            BeforeCargoAccess();

        private static bool BeforeTransitDelivery(ClientTransitController __instance, Player __0, int __1,
                                                  string __2, JsonType.EDateTime __3)
        {
            if (!IsSurvivalPlayer(__0)) return true;
            // Native confirmation has already completed. Continue through the exact
            // operation normally invoked by closing delivery, without offering stash cargo.
            __0.TransitInteraction(__instance, __1, __2, __3);
            return false;
        }

        private static bool BeforeStop(LocalGame __instance, string __0, ExitStatus __1)
        {
            if (__1 == ExitStatus.Left && __instance.Profile?.Id == __0 && SurvivalProfile.Matches(__0))
            {
                try
                {
                    var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
                    var player = __instance.PlayerOwner?.Player;
                    if (world == null || player?.HealthController?.IsAlive != true || world.MainPlayer != player ||
                        !NativeCheckpointProbe.TryCaptureTransitPreflight(world, player))
                        throw new InvalidOperationException("The living player cannot be saved yet.");
                    leavingProfile = __0; leavingMap = world.LocationId;
                    leavingUntil = UnityEngine.Time.realtimeSinceStartup + 120;
                }
                catch (Exception)
                {
                    EFT.Communications.NotificationManager.DisplayMessageNotification("Survival could not save. Finish the current action and try leaving again.");
                    return false;
                }
            }
            // Explicit quitting, death and native transit must still work. Block only
            // the stock successful/run-through exit path, before it stops bot scenarios.
            return (__1 != ExitStatus.Survived && __1 != ExitStatus.Runner) ||
                __instance.Profile?.Id != __0 || !SurvivalProfile.Matches(__0);
        }
    }
}
