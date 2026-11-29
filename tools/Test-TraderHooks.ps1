[CmdletBinding()]
param([Parameter(Mandatory)] [string] $LabRoot)
$ErrorActionPreference = 'Stop'
$lab = (Resolve-Path -LiteralPath $LabRoot).Path
if ((Get-Item -LiteralPath (Join-Path $lab 'EscapeFromTarkov.exe')).VersionInfo.ProductVersion -notmatch '^0\.16\.9\.5-40743(?:-|$)') {
    throw 'Native purchase operation contracts are pinned to EFT 40743.'
}
Add-Type -Path (Join-Path $lab 'SPT_Runtime/Mono.Cecil.dll')
$assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $lab 'EscapeFromTarkov_Data/Managed/Assembly-CSharp.dll'))
$sptCommon = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $lab 'BepInEx/plugins/spt/spt-common.dll'))
function Require-TradeContract([bool] $Valid, [string] $Message) {
    if (!$Valid) { throw "Unsupported native commerce contract: $Message" }
}
function Exact-TradeMethod($Type, [string] $Name, [string] $Arguments) {
    $found = @($Type.Methods | Where-Object { $_.Name -eq $Name -and ($_.Parameters.ParameterType.FullName -join ',') -eq $Arguments })
    Require-TradeContract ($found.Count -eq 1) "$Name signature"
    return $found[0]
}
try {
    $requestHandler = $sptCommon.MainModule.Types | Where-Object FullName -eq 'SPT.Common.Http.RequestHandler'
    $post = Exact-TradeMethod $requestHandler 'PostJsonAsync' 'System.String,System.String'
    Require-TradeContract ($post.IsStatic -and $post.IsPublic -and $post.ReturnType.FullName -eq 'System.Threading.Tasks.Task`1<System.String>') 'installed SPT asynchronous catalog transport'
    $nativeItem = $assembly.MainModule.Types | Where-Object FullName -eq 'EFT.InventoryLogic.Item'
    $search = $assembly.MainModule.Types | Where-Object FullName -eq 'EFT.ISearchController'
    $observer = Exact-TradeMethod $search 'GetObserverItemState' 'EFT.InventoryLogic.Item,EFT.InventoryLogic.ItemAddress'
    $known = ($assembly.MainModule.Types | Where-Object FullName -eq 'EFT.EObserverItemState').Fields | Where-Object Name -eq 'Known'
    Require-TradeContract ($observer.ReturnType.FullName -eq 'EFT.EObserverItemState' -and $known.Constant -eq 2) 'native payment uses the installed known-item search state'
    $address = Exact-TradeMethod $nativeItem 'get_CurrentAddress' ''
    Require-TradeContract ($address.IsPublic -and $address.ReturnType.FullName -eq 'EFT.InventoryLogic.ItemAddress' -and
        @($address.Body.Instructions | Where-Object { $_.OpCode.Code -in @('Throw','Call','Callvirt') }).Count -eq 0) 'nullable detached-product address accessor'
    $clientPath = Join-Path (Split-Path -Parent $PSScriptRoot) 'bin/probe/BepInEx/plugins/TarkovSurvival/TarkovSurvival.NativeStorageProbe.dll'
    $client = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($clientPath)
    try {
        foreach ($name in @('TarkovSurvival.Client.NativeTraderPurchasePrototype', 'TarkovSurvival.Client.NativeQuestInventoryPrototype')) {
            $type = $client.MainModule.Types | Where-Object FullName -eq $name
            Require-TradeContract ($null -ne $type) "$name compiled adapter"
            $unsafeParentReads = @($type.Methods | Where-Object HasBody | ForEach-Object { $_.Body.Instructions } | Where-Object {
                $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.FullName -eq 'EFT.InventoryLogic.ItemAddress EFT.InventoryLogic.Item::get_Parent()'
            })
            Require-TradeContract ($unsafeParentReads.Count -eq 0) "$name must not dereference Parent on detached roots"
        }
    } finally { $client.Dispose() }
    $manipulator = $assembly.MainModule.Types | Where-Object FullName -eq 'EFT.InventoryLogic.ItemManipulator'
    $remove = Exact-TradeMethod $manipulator 'Remove' 'EFT.InventoryLogic.Item,EFT.InventoryLogic.ItemController,System.Boolean'
    Require-TradeContract ($remove.IsStatic -and $remove.ReturnType.FullName.Contains('<EFT.InventoryLogic.RemoveResult>')) 'whole-item removal result'
    $split = Exact-TradeMethod $manipulator 'SplitToNowhere' 'EFT.InventoryLogic.Item,System.Int32,EFT.InventoryLogic.ItemController,EFT.InventoryLogic.IDatabaseIdGenerator,System.Boolean'
    Require-TradeContract ($split.IsStatic -and $split.ReturnType.FullName.Contains('<EFT.InventoryLogic.SplitToNowhereResult>')) 'partial-stack removal result'
    $place = Exact-TradeMethod $manipulator 'QuickFindAppropriatePlace' 'EFT.InventoryLogic.Item,EFT.InventoryLogic.ItemController,System.Collections.Generic.IEnumerable`1<EFT.InventoryLogic.CompoundItem>,EFT.InventoryLogic.ItemManipulator/EMoveItemOrder,System.Boolean'
    Require-TradeContract ($place.IsStatic -and $place.ReturnType.FullName.Contains('<EFT.InventoryLogic.IItemOperationResult>')) 'native placement result'
    $order = $manipulator.NestedTypes | Where-Object Name -eq 'EMoveItemOrder'
    $ignore = @($order.Fields | Where-Object Name -eq 'IgnoreItemParent')
    Require-TradeContract ($ignore.Count -eq 1 -and $ignore[0].Constant -eq 16) 'native reward placement flag'
    foreach ($name in @('MoveResult', 'RemoveResult', 'InternalSplitResult')) {
        $type = $assembly.MainModule.Types | Where-Object FullName -eq "EFT.InventoryLogic.$name"
        $rollback = Exact-TradeMethod $type 'RollBack' ''
        $events = Exact-TradeMethod $type 'RaiseEvents' 'EFT.InventoryLogic.IItemOwner,EFT.InventoryLogic.CommandStatus'
        Require-TradeContract (!$rollback.IsStatic -and !$events.IsStatic) "$name rollback/event ownership"
    }
    $splitResult = $assembly.MainModule.Types | Where-Object FullName -eq 'EFT.InventoryLogic.SplitToNowhereResult'
    Require-TradeContract ($splitResult.BaseType.FullName -eq 'EFT.InventoryLogic.InternalSplitResult') 'split inherits native rollback'
    $internalSplit = $assembly.MainModule.Types | Where-Object FullName -eq 'EFT.InventoryLogic.InternalSplitResult'
    $rollback = Exact-TradeMethod $internalSplit 'RollBack' ''
    $restoresCount = @($rollback.Body.Instructions | Where-Object { $_.OpCode.Code -eq 'Stfld' -and $_.Operand.ToString().Contains('Item::StackObjectsCount') })
    $restoresIds = @($rollback.Body.Instructions | Where-Object { $_.OpCode.Code -eq 'Callvirt' -and $_.Operand.ToString().Contains('IDatabaseIdGenerator::RollBack') })
    Require-TradeContract ($restoresCount.Count -eq 1 -and $restoresIds.Count -eq 1) 'partial payment restores quantity and generated identity on rollback'
    Write-Output 'PASS: EFT 40743 native purchase placement/removal signatures and split rollback count/identity contracts.'
    Write-Output 'PASS: installed SPT.Common session transport exposes the exact asynchronous JSON request contract.'
    Write-Output 'PASS: detached-root adapters use nullable address access rather than the native throwing Parent getter.'
    Write-Output 'Assembly checks only: no inventory was mutated and native trade, events, cleanup, save-failure rollback or UI behavior was not live-tested.'
} finally { $assembly.Dispose(); $sptCommon.Dispose() }
