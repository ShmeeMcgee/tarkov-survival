using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using EFT.UI;
using HarmonyLib;
using UnityEngine;

namespace TarkovSurvival.Client
{
    internal sealed class NativeContinue
    {
        private static readonly System.Reflection.FieldInfo MenuOperation =
            AccessTools.Field(typeof(TarkovApplication), "_menuOperation");
        private static NativeContinue homeReturnDriver;
        private readonly ManualLogSource log;
        private MenuScreen menu;
        private string destination;
        private string status;
        private float nextMenuCheck;
        private float retryAt;
        private bool starting;
        private ResumeEntryAdmission resumeAdmission;
        private HomeReturn returning;
        private const string InitialMap = "Woods";
        private static readonly string[] Tips =
        {
            "Six hits on the same tree with any melee weapon gives wood. The hatchet in your scabbard is enough.",
            "The build wheel has three rings. Hold right click in build mode and scroll: structure, furnishing, yard and lights.",
            "Reinforce a wall for 6 wood: log braces go across it and bullets stop there.",
            "Soft edition: stand at one of your bedrolls and press {FastTravel} to go back to any map you have walked to.",
            "Soft edition: at night, the fast travel window at your bedroll lets you sleep until morning.",
            "Build a practice target and shoot it: it tells you what you hit and from how far.",
            "Rest by a campfire you built: stay close and out of trouble, and your wounds slowly mend.",
            "Lost? Under the wood counter you can see how far your bedroll is and which way to walk.",
            "Look at your lantern, torch or campfire and press {UseDoor} to put it out. A dark camp is harder to find at night.",
            "Wooden spikes hurt whoever walks over them - scavs do not see them. Neither will you, in the dark.",
            "The storage box and the workbench are on the build wheel too - scroll to the furnishing ring.",
            "Changed your mind about the workbench? Demolish picks it up for all its wood.",
            "A firewood pile, a banner and a couple of torches cost little wood and make a camp look lived in.",
            "A green ghost means the piece fits and shows the wood cost; red tells you what is in the way.",
            "Your Waist pouch, its contents and your pocket special slots survive death. Everything else you carry does not.",
            "Base storage is never touched by death. Keep spare gear in a storage box at home.",
            "Each trader lives on one map: Therapist and Jaeger on Woods, Peacekeeper on Customs, Mechanic on Factory, Ragman on Interchange, Fence on Streets, Prapor on Reserve, Skier on Shoreline.",
            "Trader camps are neutral ground: ordinary scavs will not start a fight there unless you do.",
            "Containers you empty refill about 25 minutes later while you are away. Leaving and coming back does not reset them.",
            "Walls block scav sight and bullets like Tarkov's own thick wooden walls. Build before dark.",
            "Several bedrolls on several maps means a short walk home wherever you die. Waking on the map you died on is quickest.",
            "Quest hand-ins must be found in raid; bought items do not count. Every hand-in item can be found as loot.",
            "Demolish a piece within a minute of placing it for all the wood back; later you get half.",
            "The way out is at the Lighthouse, after dark, once all 150 tasks are done.",
            "Build mode: press {BuildMode}, left click builds, hold right click for the wheel of pieces. {BuildMode} again puts the plan away.",
            "Four log pillars in the corners of a foundation hold up a roof with no walls at all.",
            "Bots walk around your walls and gates now, and cannot shoot from the far side of one. An open door is still an open door.",
        };
        // {Setting} in a tip becomes the player's own key for it (rebinding shows), worked out once per tip shown.
        private static int shownTip = -1; private static string shownTipText;
        internal static string TipText(int index)
        {
            if (index == shownTip && shownTipText != null) return shownTipText;
            shownTip = index;
            shownTipText = System.Text.RegularExpressions.Regex.Replace(Tips[index], @"\{(\w+)\}", match =>
            {
                string key = SurvivalMenuPages.KeyFor(match.Groups[1].Value);
                if (key != null) return key;
                switch (match.Groups[1].Value)
                {
                    case "BuildMode": return "the build key";
                    case "FastTravel": return "the fast travel key";
                    case "UseDoor": return "the door key";
                    default: return "its key";
                }
            });
            return shownTipText;
        }
        internal static int TipCount => Tips.Length;   // QA
        private bool newCampaign;
        private readonly SurvivalMenuPages pages = new SurvivalMenuPages();

        internal static bool IsSubmittingSurvival => homeReturnDriver?.starting == true;

        internal static void RequestSurvivalEntry()
        {
            var driver = homeReturnDriver;
            if (driver != null && !SurvivalMenuPages.IsOpen && !driver.starting && Time.realtimeSinceStartup >= driver.retryAt &&
                driver.IsPlayMenu() && TryGetMenu(out var app))
                driver.StartContinue(app);
        }

        public NativeContinue(ManualLogSource log)
        {
            this.log = log;
        }

        public void AttachHomeReturn(Harmony harmony)
        {
            var results = AccessTools.DeclaredMethod(typeof(TarkovApplication), nameof(TarkovApplication.ShowSessionResult),
                new[] { typeof(string), typeof(Profile), typeof(JsonType.LocationSettings.Location), typeof(ExitStatus),
                    typeof(TimeSpan), typeof(EFT.Utilities.ClientMetrics) });
            if (results == null)
                throw new MissingMethodException(typeof(TarkovApplication).FullName, nameof(TarkovApplication.ShowSessionResult));
            harmony.Patch(results, prefix: new HarmonyMethod(typeof(NativeContinue), nameof(BeforeDeathResults)));
            var access = AccessTools.DeclaredMethod(typeof(MainMenuShowOperation), "method_54", Type.EmptyTypes);
            var carry = AccessTools.DeclaredMethod(typeof(MainMenuShowOperation), "method_58", Type.EmptyTypes);
            if (access == null || carry == null) throw new MissingMethodException(typeof(MainMenuShowOperation).FullName, "Saved-world entry checks");
            harmony.Patch(access, prefix: new HarmonyMethod(typeof(NativeContinue), nameof(BeforeResumeEntryCheck)));
            harmony.Patch(carry, prefix: new HarmonyMethod(typeof(NativeContinue), nameof(BeforeResumeEntryCheck)));
            homeReturnDriver = this;
            SurvivalMenuGuard.Attach(harmony);
            SurvivalWorldExitGuard.Attach(harmony);
            SurvivalTraderLoyalty.Attach(harmony);
            SurvivalExitWire.Attach(harmony);
        }

        public void DetachHomeReturn()
        {
            pages.Close();
            if (ReferenceEquals(homeReturnDriver, this))
                homeReturnDriver = null;
            returning = null;
            resumeAdmission = null;
        }

        private static bool BeforeResumeEntryCheck(MainMenuShowOperation __instance, ref bool __result)
        {
            var driver = homeReturnDriver;
            if (driver == null || !driver.starting || __instance == null ||
                driver.resumeAdmission == null || !ReferenceEquals(driver.resumeAdmission.Operation, __instance) ||
                !driver.ValidateResumeAdmission(__instance)) return true;
            // The saved world is already entered (or its paid departure committed).
            // Continuing it is not a second visit purchased through the raid menu.
            // Lobby carry limits also differ from in-world limits: keep legitimately
            // collected loot when resuming; native in-world item restrictions remain.
            __instance.raidSettings_0.KeyId = string.Empty;
            __instance.raidSettings_1.KeyId = string.Empty;
            __result = true;
            return false;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool ValidateResumeAdmission(MainMenuShowOperation operation)
        {
            try
            {
                var scope = resumeAdmission;
                if (scope == null || !NativeCheckpointRestore.CanContinue || !TarkovApplication.Exist(out var app) ||
                    app.Session?.Profile?.Id != scope.ProfileId || !SurvivalProfile.Matches(scope.ProfileId) ||
                    !ReferenceEquals(MenuOperation.GetValue(app), operation) || operation.raidSettings_0?.Local != true ||
                    operation.raidSettings_1?.Local != true || operation.raidSettings_0.Side != ESideType.Pmc ||
                    operation.raidSettings_0.SelectedLocation?.Id != scope.Map ||
                    operation.raidSettings_1.SelectedLocation?.Id != scope.Map) return false;
                var saved = NativeCheckpointProbe.OpenStore(scope.ProfileId).Load();
                return saved != null && saved.Revision == scope.Revision && saved.ResumeMap == scope.Map;
            }
            catch (Exception error) { log.LogWarning("Saved-world entry admission rejected: " + error.Message); return false; }
        }

        public static bool TryQueueHomeReturn(string profileId, string currentMap)
        {
            var driver = homeReturnDriver;
            if (driver == null || driver.returning != null || !NativeCheckpointRestore.CanContinue ||
                !SurvivalProfile.Matches(profileId) || !TarkovApplication.Exist(out var app))
                return false;

            var save = NativeCheckpointProbe.OpenStore(profileId).Load();
            if ((save?.NeedsHomeReturnFrom(currentMap) != true &&
                 !(save?.PendingArrival?.Kind == "respawn" && save.PreservedPouchItems?.Count > 0)) ||
                !app.TryGetLocationById(save.ResumeMap, out _))
                return false;

            driver.returning = new HomeReturn
            {
                ProfileId = profileId, DeathMap = currentMap, HomeMap = save.ResumeMap,
                Revision = save.Revision, DeathId = save.Maps[currentMap].Corpses.Last().Id,
                Deadline = Time.realtimeSinceStartup + 300f, Started = Time.realtimeSinceStartup
            };
            driver.log.LogInfo($"Queued a return from {currentMap} to {save.ResumeMap} for death revision {save.Revision}.");
            return true;
        }

        public static void CancelHomeReturn() { if (homeReturnDriver != null) homeReturnDriver.returning = null; }

        public static bool CanEndProtectedDeath(string profileId, string map)
        {
            var request = homeReturnDriver?.returning;
            if (request == null || request.ProfileId != profileId || request.DeathMap != map ||
                Time.realtimeSinceStartup >= request.Deadline) return false;
            var saved = NativeCheckpointProbe.OpenStore(profileId).Load();
            return saved?.PendingArrival?.Kind == "respawn" && saved.PreservedPouchItems?.Count > 0 &&
                saved.Revision >= request.Revision && saved.ResumeMap == request.HomeMap &&
                saved.Maps[map].Corpses.LastOrDefault()?.Id == request.DeathId;
        }

        public static bool RequiresProtectedReload(string profileId)
        {
            if (!SurvivalProfile.Matches(profileId)) return false;
            var saved = NativeCheckpointProbe.OpenStore(profileId).Load();
            if (saved?.PendingArrival?.Kind == "respawn" && saved.PreservedPouchItems?.Count > 0) return true;
            var player = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.MainPlayer : null;
            return player?.ProfileId == profileId && NativeSecurePouch.PreservationEnabled(player) &&
                player.InventoryController.Inventory.Equipment.GetSlot(EFT.InventoryLogic.EquipmentSlot.SecuredContainer)?.ContainedItem != null;
        }

        private static bool BeforeDeathResults(TarkovApplication __instance, string __0,
                                               JsonType.LocationSettings.Location __2, ExitStatus __3,
                                               ref Task __result)
        {
            if (__3 == ExitStatus.Left && __2 != null && SurvivalWorldExitGuard.TakeLivingExit(__0, __2.Id))
            {
                __result = __instance.ComebackToMainMenu();
                return false;
            }
            var request = homeReturnDriver?.returning;
            if (request == null || Time.realtimeSinceStartup >= request.Deadline || __3 != ExitStatus.Killed || __2 == null ||
                !string.Equals(__0, request.ProfileId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(__2.Id, request.DeathMap, StringComparison.OrdinalIgnoreCase))
                return true;
            request.ResultsSkipped = true;
            // This native operation rebuilds the menu and session state needed to submit
            // the next offline raid. Returning a completed task leaves the client in EmptyScene.
            __result = __instance.ComebackToMainMenu();
            return false;
        }

        public void Update()
        {
            if (Time.realtimeSinceStartup < nextMenuCheck)
                return;
            nextMenuCheck = Time.realtimeSinceStartup + .5f;
            if (returning != null && Time.realtimeSinceStartup >= returning.Deadline)
            {
                log.LogWarning("Automatic home return timed out. The committed death remains available on Continue.");
                returning = null;
            }
            if (returning?.Submitted == true && Singleton<GameWorld>.Instantiated)
            {
                var world = Singleton<GameWorld>.Instance;
                if (world != null && string.Equals(world.LocationId, returning.HomeMap, StringComparison.OrdinalIgnoreCase) &&
                    world.MainPlayer?.HealthController?.IsAlive == true && NativeCheckpointRestore.CanCheckpoint(world))
                    returning = null;
            }
            MuteDuringReturn();
            if (!TryGetMenu(out var app))
            {
                if (Singleton<AbstractGame>.Instantiated && Singleton<AbstractGame>.Instance is LocalGame && !raidMenuCleaned)
                {
                    pages.RemoveNativeButtons();
                    if (menu?._playButton != null && originalPlayText != null) menu._playButton.SetRawText(originalPlayText, menu._playButton.HeaderSize);
                    raidMenuCleaned = true;
                }
                pages.Close();
                menu = null;
                destination = null;
                status = null;
                return;
            }
            if (menu != null && menu.isActiveAndEnabled)
            {
                RefreshMenuControls();
                if (returning?.ResultsSkipped == true && !returning.Submitted && !starting && IsPlayMenu())
                    StartContinue(app, returning);
                return;
            }

            menu = UnityEngine.Object.FindObjectOfType<MenuScreen>();
            if (menu == null || !menu.isActiveAndEnabled)
                return;
            try
            {
                var checkpoint = NativeCheckpointProbe.OpenStore(app.Session.Profile.Id).Load();
                newCampaign = checkpoint == null;
                destination = checkpoint?.ResumeMap ?? InitialMap;
                RefreshMenuControls();
            }
            catch (Exception error)
            {
                status = "Your Survival save could not be read.";
                log.LogWarning("Continue could not read the survival checkpoint: " + error.Message);
            }
        }

        public void Draw()
        {
            if (returning != null)
            {
                pages.Close();
                int depth = GUI.depth;
                var tint = GUI.color;
                GUI.depth = int.MinValue;
                GUI.color = Color.black;
                GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
                // The menu artwork, dimmed, so the wait does not look like a crash to black.
                var art = SurvivalMenuPages.LoadBackground();
                if (art != null) { GUI.color = new Color(1f, 1f, 1f, .35f); GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), art, ScaleMode.ScaleAndCrop); }
                GUI.color = Color.white;
                var centred = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 18 };
                // A gameplay tip, changing every eight seconds while the map loads.
                var tip = new GUIStyle(centred) { fontSize = 15, wordWrap = true, normal = { textColor = new Color(.80f, .76f, .66f) } };
                int tipIndex = ((int)(Time.realtimeSinceStartup - returning.Started) / 8) % Tips.Length;
                GUI.Label(new Rect(Screen.width * .2f, Screen.height * .5f + 80, Screen.width * .6f, 60), "Tip: " + TipText(tipIndex), tip);
                var small = new GUIStyle(centred) { fontSize = 14 };
                int seconds = Mathf.Max(0, (int)(Time.realtimeSinceStartup - returning.Started));
                GUI.Label(new Rect(0, Screen.height * .5f - 20, Screen.width, 30), "Returning to your spawn…", centred);
                GUI.Label(new Rect(0, Screen.height * .5f + 14, Screen.width, 24),
                    (returning.Submitted ? "Loading the map" : "Leaving the raid") + "  ·  " + seconds + " s elapsed. Usually 30–90 s; please wait.", small);
                // Progress bar: an estimate against a 90 s load, so the screen visibly moves even while Tarkov loads.
                float barWidth = Mathf.Min(520f, Screen.width * .5f), barX = (Screen.width - barWidth) * .5f, barY = Screen.height * .5f + 50;
                GUI.color = new Color(.25f, .25f, .22f, 1f); GUI.DrawTexture(new Rect(barX, barY, barWidth, 8), Texture2D.whiteTexture);
                GUI.color = new Color(.80f, .72f, .48f, 1f); GUI.DrawTexture(new Rect(barX, barY, barWidth * Mathf.Clamp01(seconds / 90f), 8), Texture2D.whiteTexture);
                GUI.color = Color.white;
                GUI.color = tint;
                GUI.depth = depth;
                return;
            }
            if (!IsPlayMenu() || !TryGetMenu(out var app))
            {
                pages.Close();
                return;
            }
            if (!starting) pages.Draw(menu);
            if (status != null)
                GUI.Label(new Rect(Screen.width - 304, Screen.height - 128, 268, 52), status);
        }

        private string originalPlayText; private bool raidMenuCleaned;
        private void RefreshMenuControls()
        {
            raidMenuCleaned = false;
            if (originalPlayText == null && menu?._playButton != null) originalPlayText = menu._playButton.HeaderText;
            SurvivalMenuGuard.RestrictMenu(menu);
            if (menu?._playButton != null)
                menu._playButton.SetRawText(newCampaign ? "START SURVIVAL" : "CONTINUE SURVIVAL", menu._playButton.HeaderSize);
            if (menu != null && !starting) pages.EnsureNativeButtons(menu, log);
        }

        private bool IsPlayMenu() => menu != null && menu.isActiveAndEnabled;

        private static bool TryGetMenu(out TarkovApplication app)
        {
            app = null;
            return MenuOperation != null && NativeCheckpointRestore.CanContinue && TarkovApplication.Exist(out app) &&
                SurvivalProfile.Matches(app.Session?.Profile?.Id) &&
                !app.transitionStatus.InTransition &&
                (!Singleton<AbstractGame>.Instantiated || !(Singleton<AbstractGame>.Instance is LocalGame));
        }

        private async void StartContinue(TarkovApplication app, HomeReturn request = null)
        {
            pages.Close();
            starting = true;
            status = null;
            bool submitted = false;
            MainMenuShowOperation operation = null;
            RaidSettings savedMenuSettings = null, savedOfflineSettings = null;
            bool menuTransition = false, offlineTransition = false;
            void ObserveReady() => submitted = true;
            try
            {
                // Read again at the click so a newer pending death or transit takes precedence.
                operation = MenuOperation.GetValue(app) as MainMenuShowOperation;
                var checkpoint = NativeCheckpointProbe.OpenStore(app.Session.Profile.Id).Load();
                destination = checkpoint?.ResumeMap ?? InitialMap;
                if (request != null && (checkpoint?.PendingArrival?.Kind != "respawn" ||
                    checkpoint.Revision < request.Revision || destination != request.HomeMap ||
                    (!checkpoint.NeedsHomeReturnFrom(request.DeathMap) &&
                     !(string.Equals(request.DeathMap, request.HomeMap, StringComparison.OrdinalIgnoreCase) &&
                       checkpoint.PreservedPouchItems?.Count > 0)) ||
                    checkpoint.Maps[request.DeathMap].Corpses.LastOrDefault()?.Id != request.DeathId))
                    throw new InvalidOperationException("The saved death changed before the return could start.");
                if (destination == null || operation == null || !app.TryGetLocationById(destination, out var location) ||
                    operation.raidSettings_0 == null || operation.raidSettings_1 == null)
                    throw new InvalidOperationException("The saved map or native raid options are unavailable.");

                savedMenuSettings = operation.raidSettings_0.Clone();
                savedOfflineSettings = operation.raidSettings_1.Clone();
                menuTransition = operation.raidSettings_0.isInTransition;
                offlineTransition = operation.raidSettings_1.isInTransition;
                PrepareOffline(operation.raidSettings_0, location);
                PrepareOffline(operation.raidSettings_1, location);
                resumeAdmission = checkpoint == null ? null : new ResumeEntryAdmission
                { Operation = operation, ProfileId = app.Session.Profile.Id, Map = destination, Revision = checkpoint.Revision };
                operation.OnReadyToStartMatching += ObserveReady;
                await operation.method_27();
                if (!submitted)
                    throw new InvalidOperationException("Tarkov did not confirm the offline raid request.");
                retryAt = Time.realtimeSinceStartup + 30f;
                if (request != null)
                    request.Submitted = true;
                log.LogInfo($"Continue submitted a native offline raid on {destination}.");
            }
            catch (Exception error)
            {
                status = "Continue could not open the saved map.";
                retryAt = Time.realtimeSinceStartup + 3f;
                if (request != null)
                    returning = null;
                log.LogWarning("Continue could not start the native offline raid: " + error.Message);
            }
            finally
            {
                resumeAdmission = null;
                if (operation != null)
                    operation.OnReadyToStartMatching -= ObserveReady;
                if (!submitted && savedMenuSettings != null && savedOfflineSettings != null)
                {
                    operation.raidSettings_0.Apply(savedMenuSettings);
                    operation.raidSettings_1.Apply(savedOfflineSettings);
                    operation.raidSettings_0.isInTransition = menuTransition;
                    operation.raidSettings_1.isInTransition = offlineTransition;
                }
                starting = false;
            }
        }

        private static void PrepareOffline(RaidSettings settings, JsonType.LocationSettings.Location location)
        {
            settings.Side = ESideType.Pmc;
            settings.RaidMode = ERaidMode.Local;
            settings.SelectedLocation = location;
            settings.isInTransition = false;
            settings.transitionType = default;
            settings.KeyId = string.Empty;
        }

        private sealed class ResumeEntryAdmission
        {
            internal MainMenuShowOperation Operation;
            internal string ProfileId, Map;
            internal long Revision;
        }

        private sealed class HomeReturn
        {
            public string ProfileId;
            public string DeathMap;
            public string HomeMap;
            public long Revision;
            public string DeathId;
            public float Deadline;
            public bool ResultsSkipped;
            public bool Submitted;
            public float Started;
        }

        // The main menu's music plays under the black "returning" screen (players took it for being stuck in the menu):
        // silence the game while a return is under way, and give the volume back once it ends.
        private bool returnMuted;
        private float volumeBeforeReturn = 1f;
        private void MuteDuringReturn()
        {
            if (returning != null && !returnMuted) { volumeBeforeReturn = AudioListener.volume; AudioListener.volume = 0f; returnMuted = true; }
            else if (returning == null && returnMuted) { AudioListener.volume = volumeBeforeReturn; returnMuted = false; }
        }
    }
}
