using System;
using System.Reflection;
using System.Linq;
using BepInEx;
using BepInEx.Logging;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TarkovSurvival.Client
{
    [BepInPlugin("com.shmees.tarkovsurvival.diagnostics", "Shmees-TarkovSurvivalDiagnostics", "0.9.1")]
    [BepInDependency("com.SPT.core", "4.1.6")]
    public sealed class LifecycleProbe : BaseUnityPlugin
    {
        private const string Id = "com.shmees.tarkovsurvival.diagnostics";
        private static ManualLogSource log;
        private Harmony harmony;

        private void Awake()
        {
            log = Logger;
            harmony = new Harmony(Id);
            try
            {
                // These signatures are present in the managed 40743 client supplied by the matched patch.
                ObservePrefix(typeof(LocalPlayer), "OnDead", new[] { typeof(EDamageType) }, nameof(BeforeDeath));
                ObservePrefix(typeof(Player).Assembly.GetType("EFT.LocalGame", throwOnError: true), "Stop",
                    new[] { typeof(string), typeof(ExitStatus), typeof(string), typeof(float) }, nameof(BeforeStop));
                var started = AccessTools.DeclaredMethod(typeof(GameWorld), nameof(GameWorld.OnGameStarted), Type.EmptyTypes);
                if (started == null)
                    throw new MissingMethodException(typeof(GameWorld).FullName, nameof(GameWorld.OnGameStarted));
                harmony.Patch(started, postfix: new HarmonyMethod(typeof(LifecycleProbe), nameof(AfterStart)));
                SceneManager.activeSceneChanged += OnSceneChanged;
                log.LogInfo("Lifecycle probe attached to GameWorld.OnGameStarted, LocalPlayer.OnDead and LocalGame.Stop.");
            }
            catch (Exception error)
            {
                harmony.UnpatchSelf();
                log.LogError("Lifecycle probe could not attach to this client build: " + error);
            }
        }

        private void OnDestroy()
        {
            SceneManager.activeSceneChanged -= OnSceneChanged;
            harmony?.UnpatchSelf();
        }

        private void ObservePrefix(Type owner, string method, Type[] parameters, string callback)
        {
            MethodInfo target = AccessTools.DeclaredMethod(owner, method, parameters);
            if (target == null)
                throw new MissingMethodException(owner.FullName, method);
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(LifecycleProbe), callback));
        }

        private static void BeforeDeath(Player __instance, EDamageType __0)
        {
            try
            {
                if (!__instance.IsYourPlayer)
                    return;
                log.LogInfo($"Local player death {__0} on {__instance.Location}. " +
                            $"owner={__instance.HasGamePlayerOwner}, health={__instance.HealthController != null}, " +
                            $"inventory={__instance.InventoryController != null}, playerCamera={__instance.CameraPosition != null}, " +
                            $"mainCamera={Camera.main != null}");
            }
            catch (Exception error)
            {
                log.LogWarning("Could not inspect local death: " + error.Message);
            }
        }

        private static void BeforeStop(ExitStatus __1)
        {
            log.LogInfo($"LocalGame.Stop status={__1}, scene={SceneManager.GetActiveScene().name}");
        }

        private static void AfterStart(GameWorld __instance)
        {
            try
            {
                var player = __instance.MainPlayer;
                var equipment = player?.Profile?.Inventory?.Equipment;
                string slots = equipment == null ? "unavailable" : string.Join(",",
                    InventoryEquipment.AllSlotNames.Where(slot => equipment.GetSlot(slot)?.ContainedItem != null));
                var terrains = Terrain.activeTerrains.Where(terrain => terrain.terrainData != null).ToArray();
                int trees = terrains.Sum(terrain => terrain.terrainData.treeInstanceCount);
                int renderingTerrainTrees = terrains.Count(terrain => terrain.drawTreesAndFoliage);
                string prototypes = string.Join(",", terrains.SelectMany(terrain => terrain.terrainData.treePrototypes)
                    .Where(tree => tree.prefab != null).Select(tree => tree.prefab.name).Distinct().Take(20));
                log.LogInfo($"World started map={__instance.LocationId}, localPlayer={player != null}, " +
                            $"camera={Camera.main != null}, occupiedSlots=[{slots}], terrains={terrains.Length}, " +
                            $"terrainsDrawingFoliage={renderingTerrainTrees}, terrainTrees={trees}, treePrototypes=[{prototypes}].");
            }
            catch (Exception error)
            {
                log.LogWarning("Could not inspect raid start: " + error.Message);
            }
        }

        private static void OnSceneChanged(Scene previous, Scene next)
        {
            log.LogInfo($"Active scene {previous.name} -> {next.name}");
        }
    }
}
