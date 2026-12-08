[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Managed,
    [Parameter(Mandatory)] [string] $BepInExCore,
    [string] $RedeployClient,
    [string] $NativeManaged,
    [string] $Compiler = 'C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\Roslyn\csc.exe'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$managedDir = (Resolve-Path -LiteralPath $Managed).Path
$loaderDir = (Resolve-Path -LiteralPath $BepInExCore).Path
$out = Join-Path $root 'bin/probe/BepInEx/plugins/TarkovSurvival'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$references = foreach ($name in 'mscorlib.dll','System.dll','System.Core.dll','netstandard.dll','Assembly-CSharp.dll','UnityEngine.dll','UnityEngine.CoreModule.dll','UnityEngine.TerrainModule.dll') {
    '/reference:' + (Join-Path $managedDir $name)
}
$references += foreach ($name in 'BepInEx.dll','0Harmony.dll') {
    '/reference:' + (Join-Path $loaderDir $name)
}
& $Compiler /nologo /nostdlib+ /noconfig /deterministic+ /optimize+ /warnaserror+ /target:library @references "/out:$out/TarkovSurvival.LifecycleProbe.dll" (Join-Path $root 'src/Survival.Client/LifecycleProbe.cs')
if ($LASTEXITCODE -ne 0) { throw "Client probe compilation failed ($LASTEXITCODE)." }

if ($NativeManaged) {
    $nativeDir = (Resolve-Path -LiteralPath $NativeManaged).Path
    & (Join-Path $PSScriptRoot 'Build-Core.ps1') -Compiler $Compiler
    $core = Join-Path $root 'bin/TarkovSurvival.Core.dll'
    $nativeReferences = foreach ($name in 'mscorlib.dll','System.dll','System.Core.dll','netstandard.dll','Assembly-CSharp.dll',
        'UnityEngine.dll','UnityEngine.CoreModule.dll','UnityEngine.InputLegacyModule.dll','UnityEngine.PhysicsModule.dll','UnityEngine.AIModule.dll',
        'UnityEngine.IMGUIModule.dll','UnityEngine.AudioModule.dll','UnityEngine.TextRenderingModule.dll','UnityEngine.UIModule.dll','UnityEngine.ImageConversionModule.dll','UnityEngine.UI.dll','Comfort.dll','Comfort.Unity.dll','Newtonsoft.Json.dll','Sirenix.Serialization.dll') {
        '/reference:' + (Join-Path $nativeDir $name)
    }
    $sptCommon = Join-Path (Split-Path -Parent $loaderDir) 'plugins/spt/spt-common.dll'
    if (!(Test-Path -LiteralPath $sptCommon)) { throw 'The matching installed SPT client HTTP library is required.' }
    $nativeReferences += '/reference:' + $sptCommon
    $sources = foreach ($name in 'SurvivalSkin.cs','SurvivalFeedback.cs','SurvivalStory.cs','SurvivalIcons.cs','SurvivalModels.cs','FlatItemRecords.cs','NativeInventorySnapshot.cs','NativeSecurePouch.cs','NativeWorkbench.cs','NativeCrafting.cs','Generator.cs','Salvage.cs','NativeWorkbenchPlacement.cs','NativeQuestObjectiveBridge.cs','NativeMoveProbe.cs','NativeStorageContainer.cs','NativeStorageInventory.cs','NativeStorageProbe.cs','NativeTransitProbe.cs','NativeTransitAccess.cs','NativeCheckpointProbe.cs','NativeCheckpointRestore.cs','NativeQuestProgress.cs','NativeQuestInventoryPrototype.cs','NativeQuestPickupCheckpoint.cs','NativeQuestAvailabilityClient.cs','NativeProgressBoundary.cs','NativeWorldTraderTasks.cs','NativeTraderSafety.cs','NativeCurrencyStacks.cs','NativeTraderFigures.cs','CustomTraderModels.cs','RealTraderLooks.cs','NativeTraderTruce.cs','SurvivalMaterials.cs','NativeTraderShop.cs','TraderBarters.cs','TraderStanding.cs','SeasonClock.cs','SeasonSync.cs','SoftDeathKit.cs','NativeTraderPurchasePrototype.cs','NativeTraderCatalogSnapshot.cs','NativeTraderCatalogClient.cs','NativeTraderPurchaseCoordinator.cs','NativeContinue.cs','SurvivalMenuPages.cs','SurvivalMenuGuard.cs','SurvivalWorldExitGuard.cs','SurvivalTraderLoyalty.cs','SurvivalExitWire.cs','NativeScavSpawnPlanner.cs','NativeScavReplenishmentPrototype.cs','BaseRaid.cs','SupplyDrop.cs','DropLoot.cs','NativeLootRestock.cs','CampDressing.cs','CampGoods.cs','NativeBossSchedule.cs','NativeTraderSale.cs','RaidAim.cs','RoadGuard.cs','RaidArrivalTerrain.cs','SurvivalProfile.cs') {
        Join-Path $root "src/Survival.Client/$name"
    }
    & $Compiler /nologo /nostdlib+ /noconfig /deterministic+ /optimize+ /warnaserror+ /target:library @nativeReferences "/reference:$loaderDir/BepInEx.dll" "/reference:$loaderDir/0Harmony.dll" "/reference:$core" "/out:$out/TarkovSurvival.NativeStorageProbe.dll" @sources
    if ($LASTEXITCODE -ne 0) { throw "Native storage probe compilation failed ($LASTEXITCODE)." }
    Copy-Item -LiteralPath $core -Destination $out -Force
}

if ($RedeployClient) {
    $driver = (Resolve-Path -LiteralPath $RedeployClient).Path
    $redeployCore = Join-Path (Split-Path -Parent $driver) 'maschine-Redeploy.Core.dll'
    $prototype = Join-Path $root 'bin/prototype/BepInEx/plugins/TarkovSurvival'
    New-Item -ItemType Directory -Path $prototype -Force | Out-Null
    $comfort = Join-Path $managedDir 'Comfort.dll'
    & (Join-Path $PSScriptRoot 'Build-Core.ps1') -Compiler $Compiler
    $library = Join-Path $root 'bin/TarkovSurvival.Core.dll'
    $modules = foreach ($name in 'UnityEngine.InputLegacyModule.dll','UnityEngine.PhysicsModule.dll','UnityEngine.TerrainPhysicsModule.dll','UnityEngine.AIModule.dll','UnityEngine.IMGUIModule.dll','UnityEngine.AudioModule.dll','UnityEngine.TextRenderingModule.dll','Sirenix.Serialization.dll','Newtonsoft.Json.dll') {
        '/reference:' + (Join-Path $managedDir $name)
    }
    $sources = foreach ($name in 'SurvivalSkin.cs','SurvivalFeedback.cs','SurvivalStory.cs','SurvivalEnding.cs','HarvestFeedback.cs','SurvivalModels.cs','AutoRespawnPrototype.cs','SoftDeathKit.cs','SeasonClock.cs','SurvivalSeasons.cs','BaseSpawnPrototype.cs','StarterBase.cs','ConstructionMenu.cs','TreeHarvestProbe.cs','FoundationPlacement.cs','EdgeConstruction.cs','BaseBallistics.cs','TargetPractice.cs','CampfireRest.cs','SpikeTrap.cs','UsePrompt.cs','RainBarrel.cs','LightSwitch.cs','PowerGrid.cs','SurvivalMaterials.cs','DeathBedrollChooser.cs','RaidAim.cs','RoadGuard.cs','RaidArrivalTerrain.cs','SurvivalRaidDeadline.cs','SurvivalProfile.cs') {
        Join-Path $root "src/Survival.Client/$name"
    }
    & $Compiler /nologo /nostdlib+ /noconfig /deterministic+ /optimize+ /warnaserror+ /target:library @references @modules "/reference:$driver" "/reference:$redeployCore" "/reference:$comfort" "/reference:$library" "/out:$prototype/TarkovSurvival.AutoRespawnPrototype.dll" @sources
    if ($LASTEXITCODE -ne 0) { throw "Automatic respawn prototype compilation failed ($LASTEXITCODE)." }
    Copy-Item -LiteralPath $library -Destination $prototype -Force
    $config = New-Item -ItemType Directory -Path (Join-Path $root 'bin/prototype/BepInEx/config/TarkovSurvival') -Force
    Copy-Item -LiteralPath (Join-Path $root 'config/survival.json') -Destination $config.FullName -Force
}
