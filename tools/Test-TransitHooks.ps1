[CmdletBinding()]
param([Parameter(Mandatory)] [string] $LabRoot)
$ErrorActionPreference = 'Stop'
$lab = (Resolve-Path -LiteralPath $LabRoot).Path
if ((Get-Item -LiteralPath (Join-Path $lab 'EscapeFromTarkov.exe')).VersionInfo.ProductVersion -notmatch '^0\.16\.9\.5-40743(?:-|$)') {
    throw 'Transit contracts are pinned to EFT 40743.'
}
Add-Type -Path (Join-Path $lab 'SPT_Runtime/Mono.Cecil.dll')
$game = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $lab 'EscapeFromTarkov_Data/Managed/Assembly-CSharp.dll'))
$client = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path (Split-Path -Parent $PSScriptRoot) 'bin/probe/BepInEx/plugins/TarkovSurvival/TarkovSurvival.NativeStorageProbe.dll'))
function Require-Transit([bool] $Valid, [string] $Message) { if (!$Valid) { throw "Unsupported transit contract: $Message" } }
function Transit-Method($Type, [string] $Name, [string] $Arguments) {
    $found = @($Type.Methods | Where-Object { $_.Name -eq $Name -and ($_.Parameters.ParameterType.FullName -join ',') -eq $Arguments })
    Require-Transit ($found.Count -eq 1) "$Name signature"
    return $found[0]
}
try {
    $local = $game.MainModule.Types | Where-Object FullName -eq 'EFT.LocalTransitController'
    $base = $game.MainModule.Types | Where-Object FullName -eq 'EFT.ClientTransitController'
    $dispatch = Transit-Method $local 'Transit' 'EFT.Interactive.TransitPoint,System.Int32,System.String,System.Collections.Generic.Dictionary`2<System.String,EFT.ProfileKey>,EFT.Player'
    $access = Transit-Method $base 'TryGetAccessToLocation' 'EFT.Player,System.Int32,System.String&'
    Require-Transit ($access.IsPublic -and $access.ReturnType.FullName -eq 'System.Boolean') 'native final access query'
    $predicate = ($base.NestedTypes | Where-Object Name -eq 'CG_TryGetAccessToLocation').Methods | Where-Object Name -eq 'method_0'
    Require-Transit (@($predicate.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.Name -eq 'Examined' }).Count -eq 1) 'native access requires an examined card'
    $null = Transit-Method $base 'TryGetLocation' 'System.String,JsonType.LocationSettings/Location&'
    $calls = @($dispatch.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] } | ForEach-Object { $_.Operand.Name })
    Require-Transit ($calls -contains 'TryGetAccessToLocation' -and $calls -contains 'Remove' -and $calls -contains 'Stop') 'native final removal/departure path'
    $localBase = $game.MainModule.Types | Where-Object FullName -eq 'EFT.BaseLocalGame`1'
    $startupCost = Transit-Method $localBase 'RemoveUsedLocationKeycard' 'EFT.Profile,System.String'
    Require-Transit ($startupCost.ReturnType.FullName -eq 'System.Void' -and @($startupCost.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.Name -eq 'Remove' }).Count -eq 1) 'independent player-factory key consumption'
    $adapter = $client.MainModule.Types | Where-Object FullName -eq 'TarkovSurvival.Client.NativeTransitAccess'
    Require-Transit ($null -ne $adapter) 'compiled admission adapter'
    $before = $adapter.Methods | Where-Object Name -eq 'BeforeTransit'
    $references = @($before.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] } | ForEach-Object { $_.Operand.Name })
    foreach ($name in 'TryGetAccessToLocation','TryCaptureTransitPreflight','Remove','CommitPaidTransitDeparture','RecordCommittedDeparture','RollBack','VerifyMatch') {
        Require-Transit ($references -contains $name) "adapter $name boundary"
    }
    $card = $adapter.Fields | Where-Object Name -eq 'LabsCard'
    Require-Transit ($card.Constant -eq '5c94bbff86f7747ee735c08f') 'installed Labs single-use card identity'
    $menu = $game.MainModule.Types | Where-Object FullName -eq 'EFT.MainMenuShowOperation'
    $menuAccess = Transit-Method $menu 'method_54' ''
    Require-Transit ($menuAccess.ReturnType.FullName -eq 'System.Boolean' -and @($menuAccess.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.FieldReference] -and $_.Operand.Name -ceq 'AccessKeys' }).Count -eq 1) 'native menu protected-location access boundary'
    $carry = Transit-Method $menu 'method_58' ''
    Require-Transit ($carry.ReturnType.FullName -eq 'System.Boolean' -and @($carry.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.Name -eq 'CheckInRaidItemsRestrictions' }).Count -eq 1) 'native lobby inventory admission boundary'
    $continue = $client.MainModule.Types | Where-Object FullName -eq 'TarkovSurvival.Client.NativeContinue'
    Require-Transit (@($continue.Methods | Where-Object Name -eq 'BeforeResumeEntryCheck').Count -eq 1) 'scoped saved-world continuation hook'
    $gate = $adapter.Methods | Where-Object Name -eq 'BeforeNativeAccess'
    Require-Transit (@($gate.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.FieldReference] -and $_.Operand.Name -eq 'Published' }).Count -eq 1) 'second-card suppression requires a published dispatch'
    Write-Output 'PASS: EFT 40743 final transit/access/location signatures, native removal/stop path, compiled atomic cost/rollback boundaries and Labs card identity.'
    Write-Output 'Assembly contracts only; no travel, native key removal or GUI input was executed.'
} finally { $client.Dispose(); $game.Dispose() }
