using System;
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.Matchmaker;
using HarmonyLib;

namespace TarkovSurvival.Client
{
    internal static class SurvivalMenuGuard
    {
        private static readonly EMenuType[] RestrictedRoutes = { EMenuType.Player, EMenuType.Trade,
            EMenuType.RagFair, EMenuType.Hideout, EMenuType.EditBuild, EMenuType.ToggleGameMode,
            EMenuType.Chat, EMenuType.Reconnect };
        // Main menu only: in a raid the Escape menu is Tarkov's own and must work normally.
        private static bool Active => TarkovApplication.Exist(out var app) &&
            SurvivalProfile.Matches(app.Session?.Profile?.Id) &&
            !(Comfort.Common.Singleton<EFT.AbstractGame>.Instantiated && Comfort.Common.Singleton<EFT.AbstractGame>.Instance is EFT.LocalGame);

        public static void Attach(Harmony harmony)
        {
            var patch = typeof(SurvivalMenuGuard);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(MainMenuShowOperation), nameof(MainMenuShowOperation.ShowScreen)),
                prefix: new HarmonyMethod(patch, nameof(BeforeMenuRoute)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(MainMenuShowOperation), "method_27"),
                prefix: new HarmonyMethod(patch, nameof(BeforeRaidSubmission)));
            foreach (var type in new[] { typeof(MatchMakerSideSelectionScreen), typeof(MatchMakerSelectionLocationScreen) })
                foreach (var show in AccessTools.GetDeclaredMethods(type).Where(method => method.Name == "Show"))
                    harmony.Patch(show, prefix: new HarmonyMethod(patch, nameof(BeforeRaidSelection)));
            foreach (var show in AccessTools.GetDeclaredMethods(typeof(InventoryScreen)).Where(method => method.Name == "Show"))
                harmony.Patch(show, prefix: new HarmonyMethod(patch, nameof(BeforeInventory)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(MainMenuShowOperation), nameof(MainMenuShowOperation.OpenHideoutAtAreaSync)),
                prefix: new HarmonyMethod(patch, nameof(BeforeRaidSelection)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(MainMenuShowOperation), nameof(MainMenuShowOperation.ShowTransferItemsScreen)),
                prefix: new HarmonyMethod(patch, nameof(BeforeRaidSelection)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(MenuTaskBar), nameof(MenuTaskBar.OnScreenChanged)),
                postfix: new HarmonyMethod(patch, nameof(RestrictTaskBar)));
        }

        internal static void RestrictMenu(MenuScreen menu)
        {
            if (!Active || menu == null) return;
            // Keep the native primary button, Settings and Exit. Play routes to Survival.
            foreach (var name in new[] { "_playerButton", "_tradeButton", "_hideoutButton", "_toggleGameModeButton" })
            {
                var button = AccessTools.Field(typeof(MenuScreen), name)?.GetValue(menu) as UnityEngine.Component;
                if (button != null) button.gameObject.SetActive(false);
            }
            foreach (var bar in UnityEngine.Object.FindObjectsOfType<MenuTaskBar>())
                RestrictTaskBar(bar);
        }

        private static void RestrictTaskBar(MenuTaskBar __instance)
        {
            if (!Active || !(AccessTools.Field(typeof(MenuTaskBar), "_toggleButtons")?.GetValue(__instance) is IDictionary buttons))
                return;
            foreach (var route in RestrictedRoutes)
                if (buttons[route] is UnityEngine.Component button && button.gameObject.activeSelf)
                    button.gameObject.SetActive(false);
        }

        private static bool BeforeMenuRoute(MainMenuShowOperation __instance, EMenuType __0)
        {
            if (!Active) return true;
            if (SurvivalMenuPages.IsOpen) return false;
            if (__0 == EMenuType.GoInRaid && IsCommittedTransit(__instance)) return true;
            switch (__0)
            {
                case EMenuType.Play:
                case EMenuType.GoInRaid:
                    NativeContinue.RequestSurvivalEntry();
                    return false;
                case EMenuType.Player:
                case EMenuType.Trade:
                case EMenuType.RagFair:
                case EMenuType.Hideout:
                case EMenuType.EditBuild:
                case EMenuType.ToggleGameMode:
                case EMenuType.Chat:
                case EMenuType.Reconnect:
                    return false;
                default:
                    return true;
            }
        }

        private static bool BeforeRaidSelection() => !Active;

        private static bool BeforeRaidSubmission(MainMenuShowOperation __instance, ref Task __result)
        {
            if (!Active || NativeContinue.IsSubmittingSurvival || IsCommittedTransit(__instance)) return true;
            __result = Task.CompletedTask;
            return false;
        }

        private static bool IsCommittedTransit(MainMenuShowOperation operation)
        {
            if (!TarkovApplication.Exist(out var app) || !app.transitionStatus.InTransition ||
                operation?.raidSettings_0?.Side != ESideType.Pmc ||
                operation.raidSettings_0.RaidMode != ERaidMode.Local)
                return false;
            try
            {
                var checkpoint = NativeCheckpointProbe.OpenStore(app.Session.Profile.Id).Load();
                return checkpoint?.IsPendingTransitDestination(app.transitionStatus.Location) == true &&
                    string.Equals(operation.raidSettings_0.SelectedLocation?.Id,
                        checkpoint.PendingArrival.Map, StringComparison.OrdinalIgnoreCase);
            }
            catch (System.IO.IOException) { return false; }
            catch (System.Runtime.Serialization.SerializationException) { return false; }
        }

        private static bool BeforeInventory(object[] __args)
        {
            if (!Active) return true;
            // The raid inventory and Tasks tab remain available. The menu stash does not.
            if (!Singleton<AbstractGame>.Instantiated || !(Singleton<AbstractGame>.Instance is LocalGame) ||
                !Singleton<GameWorld>.Instantiated || Singleton<GameWorld>.Instance.MainPlayer?.IsYourPlayer != true)
                return false;
            var controller = __args.OfType<InventoryController>().FirstOrDefault();
            return controller == null || ReferenceEquals(controller, Singleton<GameWorld>.Instance.MainPlayer.InventoryController);
        }
    }
}
