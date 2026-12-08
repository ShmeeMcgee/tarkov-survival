using System;
using System.Collections;
using BepInEx;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using Redeploy.Config;
using Redeploy.Services;
using Redeploy.Core.Spawning;
using Redeploy.Core.Inventory;
using Redeploy.UI;
using UnityEngine;

namespace TarkovSurvival.Client
{
    [BepInPlugin("com.shmees.tarkovsurvival.building", "Shmees-TarkovSurvivalBuilding", "0.9.9")]
    [BepInDependency("com.maschine.Redeploy", "1.1.2")]
    public sealed class AutoRespawnPrototype : BaseUnityPlugin
    {
        private static ManualLogSource log;
        private Harmony harmony;
        private BaseSpawnPrototype bases;

        private void Awake()
        {
            log = Logger;
            var version = typeof(RespawnService).Assembly.GetName().Version;
            if (version.Major != 1 || version.Minor != 1 || version.Build != 2)
            {
                log.LogWarning("The automatic respawn prototype requires the pinned Redeploy 1.1.2 driver.");
                return;
            }

            var localGame = typeof(Player).Assembly.GetType("EFT.LocalGame");
            var death = localGame == null ? null : AccessTools.DeclaredMethod(
                typeof(RespawnService), "OnPlayerDied", new[] { localGame });
            if (death == null)
            {
                log.LogError("The pinned Redeploy death callback could not be resolved.");
                return;
            }

            harmony = new Harmony("com.shmees.tarkovsurvival.building");
            harmony.Patch(death, postfix: new HarmonyMethod(typeof(AutoRespawnPrototype), nameof(AfterDeathClaimed)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(RespawnService), nameof(RespawnService.BeginRespawn),
                new[] { typeof(RespawnLocationMode), typeof(bool) }),
                prefix: new HarmonyMethod(typeof(AutoRespawnPrototype), nameof(BeforeProtectedReplacement)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(RespawnService), nameof(RespawnService.GiveUpRaid), Type.EmptyTypes),
                prefix: new HarmonyMethod(typeof(AutoRespawnPrototype), nameof(BeforeProtectedGiveUp)));
            var equipmentSwap = AccessTools.DeclaredMethod(typeof(EquipmentSurgeon), nameof(EquipmentSurgeon.ReplaceEquipment));
            if (equipmentSwap == null)
                throw new MissingMethodException(typeof(EquipmentSurgeon).FullName, nameof(EquipmentSurgeon.ReplaceEquipment));
            // Death bedroll chooser replaces only the Survival content of Redeploy's death panel.
            var panelGui = AccessTools.DeclaredMethod(typeof(RespawnPromptPanel), "OnGUI", Type.EmptyTypes);
            if (panelGui != null) harmony.Patch(panelGui, prefix: new HarmonyMethod(typeof(DeathBedrollChooser), nameof(DeathBedrollChooser.BeforePanelGui)));
            else log.LogWarning("Redeploy's death panel could not be found; deaths use the last bedroll automatically.");
            harmony.Patch(equipmentSwap, postfix: new HarmonyMethod(typeof(AutoRespawnPrototype), nameof(AfterDeathEquipmentSwap)));
            var dogtag = AccessTools.DeclaredMethod(typeof(Profile), "SetUpDogTagSlot",
                new[] { typeof(MongoID), typeof(ItemController) });
            if (dogtag != null)
            {
                try
                {
                    harmony.Patch(dogtag, prefix: new HarmonyMethod(typeof(AutoRespawnPrototype), nameof(BeforeInitialDogtag)));
                }
                catch (Exception error)
                {
                    log.LogWarning("The survival profile's initial dogtag hook could not attach: " + error.Message);
                }
            }
            try
            {
                SurvivalRaidDeadline.Attach(harmony, Config.Bind("Raid", "DisablePmcDeadline", true,
                    "Disable the MIA deadline and its countdown in Survival raids."), Logger);
            }
            catch (Exception error)
            {
                log.LogWarning("The local raid deadline hooks could not attach: " + error.Message);
            }
            var spawn = AccessTools.DeclaredMethod(typeof(InfilSpawnSelector), "Resolve", new[] { localGame });
            if (spawn != null)
            {
                harmony.Patch(spawn, prefix: new HarmonyMethod(typeof(BaseSpawnPrototype), nameof(BaseSpawnPrototype.BeforeResolve)));
                bases = new BaseSpawnPrototype(Logger,
                    OffNumpad(Config.Bind("Controls", "PlaceBedroll", KeyCode.F4, "Craft and place a bedroll on clear ground."), KeyCode.Keypad2),
                    OffNumpad(Config.Bind("Controls", "PreviewFoundation", KeyCode.F3, "Toggle the wood foundation preview."), KeyCode.Keypad3),
                    OffNumpad(Config.Bind("Controls", "PlacePiece", KeyCode.J, "Build the previewed wood piece."), KeyCode.Keypad4),
                    OffNumpad(Config.Bind("Controls", "CycleBuildingPiece", KeyCode.Comma, "Cycle the doorway, wall, roof, ramp and floor previews."), KeyCode.Keypad5),
                    OffNumpad(Config.Bind("Controls", "UseDoor", KeyCode.F6, "Open or close the aimed-at wood door or high gate; also drinks from a water barrel and puts out or lights your lanterns, torches and campfires."), KeyCode.Keypad6),
                    Config.Bind("HUD", "ShowWoodCounter", true, "Show saved carried wood at the top of the screen during Survival gameplay."),
                    OffNumpad(Config.Bind("Controls", "OpenCraftingMenu", KeyCode.F2, "Open the in-world crafting recipe menu."), KeyCode.Keypad1),
                    OffNumpad(Config.Bind("Controls", "OpenBuildingMenu", KeyCode.F1, "Open the in-world building piece menu."), KeyCode.KeypadEnter));
                var rotate = Config.Bind("Controls", "RotatePiece", KeyCode.Period, "Turn the stairs/furniture preview a quarter turn before placing.");
                // Older builds defaulted Rotate to Keypad 7 (PlaceStorage) and then Numpad +; both move to the new default.
                if (rotate.Value == KeyCode.Keypad7) rotate.Value = KeyCode.Period;
                OffNumpad(rotate, KeyCode.KeypadPlus);
                EdgeConstruction.DoorKeyName = KeyLabel.Of(bases.DoorKey);
                bases.RotateKey = rotate;
                bases.WheelKey = Config.Bind("Controls", "BuildMode", KeyCode.H, "Enter or leave build mode. In build mode the left mouse button builds and holding the right one opens the piece wheel.");
                bases.MouseBuilds = Config.Bind("Controls", "MouseBuilds", true, "In build mode the left mouse button builds the piece and holding the right one opens the piece wheel (the weapon does not fire or aim meanwhile).");
                try
                {
                    TreeHarvestProbe.AttachMelee(harmony, bases.StrikeTree);
                    log.LogInfo("Native melee tree harvesting attached.");
                }
                catch (Exception error) { log.LogError("The native melee harvest hook could not attach: " + error.Message); }
            }
            else
                log.LogWarning("Base marker spawn hook unavailable. The regular respawn flow remains active.");
            RoadGuard.Bind(Config);
            LightSwitch.Enabled = Config.Bind("Lights", "Switch", true, "Look at a lantern, torch or campfire you built and press the door key to put it out or light it again (it stays that way across loads; turning this off lights them all).");
            BaseSpawnPrototype.WayHomeEnabled =Config.Bind("HUD", "WayHome", true, "Under the wood counter, show how far your nearest bedroll on this map is and which way to walk (hidden within 40 m of it).");
            UsePrompt.Enabled = Config.Bind("Controls", "KeyPrompts", true, "Show the key to press under the crosshair when you look at your door, gate, workbench, storage box, water barrel or light (and a bedroll's name).");
            RainBarrel.Enabled = Config.Bind("Barrel", "Drinking", true, "Drink from a water barrel you built with the door key. Soft edition: +25 water, ten minutes to fill again. Standard edition: +15 water, fifteen minutes.");
            CampfireRest.Enabled = Config.Bind("Campfire", "RestHealing", true, "Standing by a campfire you built slowly mends your wounds (not bleeding, fractures or lost limbs). Standard edition: slower, and only up to 60% of each body part.");
            SoftDeathKit.Log = Logger;
            SoftDeathKit.Enabled = Config.Bind("Respawn", "SoftKit", true, "Soft edition: after a death you come back with the axe plus a Makarov PM (loaded), a few spare rounds, a Scav Vest and a Scav backpack. Standard edition is unchanged.");
            BaseBallistics.Log = Logger;
            BaseBallistics.Install(harmony);
            log.LogInfo("Automatic same-raid respawn prototype attached.");
        }

        private void Update() { bases?.Update(); try { SoftDeathKit.Tick(); } catch (Exception) { } try { SurvivalSeasons.Update(); } catch (Exception error) { log.LogWarning("Seasons: " + error.Message); } try { CampfireRest.Update(); } catch (Exception) { } try { SurvivalStory.Update(); } catch (Exception error) { log.LogWarning("Story intro: " + error.Message); }
            try { SurvivalEnding.Update(); } catch (Exception error) { log.LogWarning("Story ending: " + error.Message); } }
        private void OnGUI()
        {
            using (SurvivalSkin.Use()) { bases?.DrawStatus(); SurvivalStory.Draw(); SurvivalEnding.Draw(); TargetPractice.Draw(); CampfireRest.Draw(); SurvivalSeasons.Draw(); UsePrompt.Draw(); }
        }

        private void OnDestroy()
        {
            bases?.Unload();
            TreeHarvestProbe.DetachMelee();
            harmony?.UnpatchSelf();
        }

                // Controls moved off the numpad (Nov 25: playable without a numpad). A saved value that is still the
        // old numpad default moves to the new default; a key the player chose themselves is kept.
        internal static BepInEx.Configuration.ConfigEntry<KeyCode> OffNumpad(BepInEx.Configuration.ConfigEntry<KeyCode> entry, KeyCode oldDefault)
        {
            if (entry != null && entry.Value == oldDefault) entry.Value = (KeyCode)entry.DefaultValue;
            return entry;
        }

        private static bool BeforeInitialDogtag(Profile __instance, ItemController __1) =>
            __1 != null || !SurvivalProfile.Matches(__instance.Id);

        private static void AfterDeathEquipmentSwap(Profile __0, LocalPlayer __1)
        {
            if (__0?.Inventory == null || __1 == null || !__1.IsYourPlayer || !SurvivalProfile.Matches(__0.Id))
                return;
            var previous = __0.Inventory.Equipment;
            var pocketTemplate = previous?.GetSlot(EquipmentSlot.Pockets)?.ContainedItem?.TemplateId;
            if (previous == null || pocketTemplate == null)
                throw new InvalidOperationException("The replacement needs the native equipment and pocket templates.");
            var factory = Singleton<ItemFactory>.Instance;
            var equipment = (InventoryEquipment)factory.CreateItem(factory.NextId, previous.TemplateId, null);
            var pockets = factory.CreateItem(factory.NextId, pocketTemplate.Value, null);
            if (equipment.GetSlot(EquipmentSlot.Pockets).AddWithoutRestrictions(pockets).Failed)
                throw new InvalidOperationException("Could not create empty replacement pockets.");
            // Starter hatchet (Camper axe) in the melee slot - same as NativeSecurePouch.AddStarterHatchet in the probe plugin.
            var axeSlot = equipment.GetSlot(EquipmentSlot.Scabbard);
            if (axeSlot != null && axeSlot.ContainedItem == null)
            {
                var axe = factory.CreateItem(factory.NextId, "5c012ffc0db834001d23f03f", null);
                if (axe == null || axeSlot.AddWithoutRestrictions(axe).Failed)
                    throw new InvalidOperationException("Could not give the starter hatchet.");
            }
            SoftDeathKit.Give(equipment, factory);   // Soft edition only: pistol, chest rig, backpack
            AccessTools.FieldRefAccess<EFT.InventoryLogic.Inventory, InventoryEquipment>(nameof(EFT.InventoryLogic.Inventory.Equipment))(
                __0.Inventory) = equipment;
            __0.Inventory.TotalWeight.SetDirty();
            __0.Inventory.TotalWeightEliteSkill.SetDirty();
            ProfileInventorySanitizer.Sanitize(__0);
            log.LogInfo("Replaced death equipment with fresh empty pockets and a starter hatchet. Carried items are permanently lost.");
        }

        private static void AfterDeathClaimed(MonoBehaviour __0)
        {
            try
            {
                var world = Singleton<GameWorld>.Instance;
                var previous = world?.MainPlayer;
                if (__0 != null && world != null && previous != null && SurvivalProfile.Matches(previous.ProfileId))
                    __0.StartCoroutine(RespawnAfterDeathCallbacks(__0, world, previous));
            }
            catch (Exception error)
            {
                log.LogError("Automatic respawn request failed: " + error);
            }
        }

        private static IEnumerator RespawnAfterDeathCallbacks(MonoBehaviour game, GameWorld world, Player previous)
        {
            // Redeploy's death-screen guard expects a pending choice during the original
            // death callbacks. BeginRespawn immediately switches it into replacement mode.
            yield return null;
            if (world == null || !ReferenceEquals(world.MainPlayer, previous) ||
                !ReferenceEquals(RespawnSessionState.CurrentLocalGame, game) ||
                !RespawnSessionState.IsInRaid || !RespawnSessionState.PendingRespawnChoice ||
                RespawnSessionState.HasGivenUp || RespawnSessionState.IsRespawnInProgress)
            {
                log.LogWarning("Automatic respawn cancelled because the pending death changed.");
                yield break;
            }

            // Let the player choose a bedroll (or random Woods) before any respawn/loading begins.
            yield return ChooseBedroll(world, previous);
            if (world == null || !ReferenceEquals(world.MainPlayer, previous) || RespawnSessionState.HasGivenUp ||
                RespawnSessionState.IsRespawnInProgress)
            {
                log.LogWarning("Automatic respawn cancelled because the pending death changed during the choice.");
                yield break;
            }

            while (true)
            {
                bool protectedDeath = true, returned = false;
                try
                {
                    protectedDeath = RequiresProtectedReload(previous.ProfileId);
                    if (protectedDeath)
                    {
                        var checkpoint = AccessTools.TypeByName("TarkovSurvival.Client.NativeCheckpointProbe");
                        var retry = checkpoint == null ? null : AccessTools.DeclaredMethod(checkpoint, "RetryProtectedDeath", new[] { typeof(string), typeof(string) });
                        if (retry == null) throw new MissingMethodException("Protected death retry is unavailable.");
                        if (retry.Invoke(null, new object[] { previous.ProfileId, world.LocationId }) is true)
                            returned = TryReturnHome(world, previous);
                    }
                }
                catch (Exception error) { log.LogWarning("Protected death remains pending: " + error.GetBaseException().Message); }
                if (returned) yield break;
                if (!protectedDeath) break;
                log.LogWarning("Protected respawn is waiting for the committed death/loading transition; retrying in five seconds.");
                yield return new WaitForSecondsRealtime(5f);
                if (world == null || !ReferenceEquals(world.MainPlayer, previous) ||
                    !ReferenceEquals(RespawnSessionState.CurrentLocalGame, game) || RespawnSessionState.HasGivenUp ||
                    RespawnSessionState.IsRespawnInProgress || previous.HealthController?.IsAlive != false)
                    yield break;
            }

            try
            {
                if (TryReturnHome(world, previous))
                    yield break;
                if (RequiresProtectedReload(previous.ProfileId))
                    throw new InvalidOperationException("Protected pouch respawn requires the committed automatic loading transition.");
                BaseSpawnPrototype.Prepare(game, world, previous);
                RespawnService.BeginRespawn(RespawnLocationMode.InfilSpawn);
                if (!RespawnSessionState.IsRespawnInProgress)
                {
                    BaseSpawnPrototype.Clear();
                    log.LogWarning("Redeploy declined the automatic respawn. Its normal choices remain available.");
                    yield break;
                }
                log.LogInfo("Requested an automatic replacement through the raid spawn selector.");
            }
            catch (Exception error)
            {
                BaseSpawnPrototype.Clear();
                log.LogError("Automatic respawn request failed: " + error);
                yield break;
            }

            try
            {
                yield return ObserveReplacement(world, previous);
            }
            finally
            {
                BaseSpawnPrototype.Clear();
            }
        }

        private static IEnumerator ChooseBedroll(GameWorld world, Player previous)
        {
            var probe = AccessTools.TypeByName("TarkovSurvival.Client.NativeCheckpointProbe");
            var choices = probe == null ? null : AccessTools.DeclaredMethod(probe, "RespawnChoices", new[] { typeof(string), typeof(string) });
            var select = probe == null ? null : AccessTools.DeclaredMethod(probe, "SelectRespawn", new[] { typeof(string), typeof(string), typeof(string) });
            if (choices == null || select == null) yield break;
            string profile = previous.ProfileId, map = world.LocationId;
            string[] lines = null;
            for (int frame = 0; frame < 120 && lines == null; frame++)
            {
                try { lines = (string[])choices.Invoke(null, new object[] { profile, map }); }
                catch (Exception error) { log.LogWarning("Death chooser unavailable; using the last bedroll: " + error.GetBaseException().Message); yield break; }
                if (lines == null) yield return null;
            }
            if (lines == null) { log.LogInfo("No committed death awaiting a choice; the default respawn stands."); yield break; }
            if (lines.Length == 0)
            {
                // No bedrolls owned: wake at a random native spawn in Woods.
                if (select.Invoke(null, new object[] { profile, map, DeathBedrollChooser.RandomWoods }) is string reason)
                    log.LogWarning("Random Woods respawn not saved; using the default start: " + reason);
                yield break;
            }
            DeathBedrollChooser.Begin(lines);
            try
            {
                var panel = RespawnPromptPanel.Instance;
                if (panel != null && !(bool)AccessTools.Field(typeof(RespawnPromptPanel), "_visible").GetValue(panel)) panel.Show();
            }
            catch (Exception error) { log.LogWarning("Death panel could not be shown: " + error.Message); }
            log.LogInfo("Death chooser opened: " + DeathBedrollChooser.Describe());
            int failures = 0;
            try
            {
                while (true)
                {
                    if (world == null || !ReferenceEquals(world.MainPlayer, previous) || RespawnSessionState.HasGivenUp) yield break;
                    bool take = DeathBedrollChooser.TryTake(out string id);
                    if (!take && DeathBedrollChooser.TimedOut) { id = DeathBedrollChooser.DefaultId; take = true; log.LogInfo("No choice made in time; waking at the default."); }
                    if (take)
                    {
                        DeathBedrollChooser.Busy = true;
                        string error = select.Invoke(null, new object[] { profile, map, id }) as string;
                        if (error == null) { log.LogInfo("Death chooser selected " + id + "."); yield break; }
                        if (++failures >= 3) { log.LogWarning("Choice could not be saved three times; the committed default respawn stands."); yield break; }
                        DeathBedrollChooser.Fail(error);
                    }
                    yield return null;
                }
            }
            finally { DeathBedrollChooser.End(); }
        }

        private static bool TryReturnHome(GameWorld world, Player previous)
        {
            // The native checkpoint plugin is optional for the same-raid respawn prototype.
            var driver = AccessTools.TypeByName("TarkovSurvival.Client.NativeContinue");
            if (driver == null)
                return false;
            var queue = AccessTools.DeclaredMethod(driver, "TryQueueHomeReturn", new[] { typeof(string), typeof(string) });
            bool queued = false;
            try
            {
                queued = queue?.Invoke(null, new object[] { previous.ProfileId, world.LocationId }) is true;
                if (!queued)
                    return false;
                RespawnService.GiveUpRaid();
                return true;
            }
            catch (Exception error)
            {
                if (queued)
                    AccessTools.DeclaredMethod(driver, "CancelHomeReturn", Type.EmptyTypes)?.Invoke(null, null);
                log.LogWarning("Cross-map respawn could not start: " + error.GetBaseException().Message);
                return false;
            }
        }

        private static bool RequiresProtectedReload(string profileId)
        {
            var driver = AccessTools.TypeByName("TarkovSurvival.Client.NativeContinue");
            return driver != null && AccessTools.DeclaredMethod(driver, "RequiresProtectedReload", new[] { typeof(string) })?
                .Invoke(null, new object[] { profileId }) is true;
        }

        private static bool BeforeProtectedReplacement()
        {
            var player = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.MainPlayer : null;
            if (player == null || !SurvivalProfile.Matches(player.ProfileId)) return true;
            if (DeathBedrollChooser.Active) return false; // choose a bedroll first
            try { return !RequiresProtectedReload(player.ProfileId); }
            catch (Exception error) { log.LogError("Protected respawn admission failed: " + error.GetBaseException().Message); return false; }
        }

        private static bool BeforeProtectedGiveUp()
        {
            var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            var player = world?.MainPlayer;
            if (player == null || !SurvivalProfile.Matches(player.ProfileId)) return true;
            if (DeathBedrollChooser.Active) return false; // choose a bedroll first
            try
            {
                if (!RequiresProtectedReload(player.ProfileId)) return true;
                var driver = AccessTools.TypeByName("TarkovSurvival.Client.NativeContinue");
                return driver != null && AccessTools.DeclaredMethod(driver, "CanEndProtectedDeath", new[] { typeof(string), typeof(string) })?
                    .Invoke(null, new object[] { player.ProfileId, world.LocationId }) is true;
            }
            catch (Exception error) { log.LogWarning("Protected give-up remains blocked: " + error.GetBaseException().Message); return false; }
        }

        private static IEnumerator ObserveReplacement(GameWorld world, Player previous)
        {
            float deadline = Time.realtimeSinceStartup + 35f;
            while (world != null && Time.realtimeSinceStartup < deadline)
            {
                var current = world.MainPlayer;
                if (current != null && !ReferenceEquals(current, previous) &&
                    current.HealthController?.IsAlive == true && current.HasGamePlayerOwner)
                {
                    log.LogInfo($"Observed a living replacement on {world.LocationId} at {current.Position.ToString("F2")}; " +
                                $"owner={current.HasGamePlayerOwner}, playerCamera={current.CameraPosition != null}, " +
                                $"currentCamera={Camera.main != null}, inventory={current.InventoryController != null}.");
                    yield break;
                }
                yield return null;
            }

            log.LogWarning("A living replacement did not become ready during the observation window.");
        }
    }
}
