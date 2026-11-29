[CmdletBinding()]
param([Parameter(Mandatory)] [string] $LabRoot)
$ErrorActionPreference = 'Stop'
$lab = (Resolve-Path -LiteralPath $LabRoot).Path
if ((Get-Item -LiteralPath (Join-Path $lab 'EscapeFromTarkov.exe')).VersionInfo.ProductVersion -notmatch '^0\.16\.9\.5-40743(?:-|$)') {
    throw 'Quest inventory contracts are pinned to EFT 40743.'
}
Add-Type -Path (Join-Path $lab 'SPT_Runtime/Mono.Cecil.dll')
$assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $lab 'EscapeFromTarkov_Data/Managed/Assembly-CSharp.dll'))
function Require-QuestContract([bool] $Valid, [string] $Message) {
    if (!$Valid) { throw "Unsupported native quest inventory contract: $Message" }
}
function Quest-Method($Type, [string] $Name, [string] $Arguments) {
    $found = @($Type.Methods | Where-Object { $_.Name -eq $Name -and ($_.Parameters.ParameterType.FullName -join ',') -eq $Arguments })
    Require-QuestContract ($found.Count -eq 1) "$Name signature"
    return $found[0]
}
function References-QuestField($Method, [string] $Name) {
    return @($Method.Body.Instructions | Where-Object {
        $_.Operand -is [Mono.Cecil.FieldReference] -and $_.Operand.FullName -eq "EFT.InventoryLogic.Stash EFT.InventoryLogic.Inventory::$Name"
    }).Count -gt 0
}
try {
    $item = $assembly.MainModule.Types | Where-Object FullName -eq 'EFT.InventoryLogic.Item'
    $address = Quest-Method $item 'get_CurrentAddress' ''
    Require-QuestContract ($address.IsPublic -and !$address.IsStatic -and $address.ReturnType.FullName -eq 'EFT.InventoryLogic.ItemAddress' -and
        @($address.Body.Instructions | Where-Object { $_.OpCode.Code -in @('Throw','Call','Callvirt') }).Count -eq 0) 'detached roots use the nullable current-address field getter'
    $inventory = $assembly.MainModule.Types | Where-Object FullName -eq 'EFT.InventoryLogic.Inventory'
    foreach ($name in @('QuestRaidItems', 'QuestStashItems')) {
        $field = @($inventory.Fields | Where-Object Name -eq $name)
        Require-QuestContract ($field.Count -eq 1 -and $field[0].IsPublic -and $field[0].FieldType.FullName -eq 'EFT.InventoryLogic.Stash') "$name native root"
    }
    Require-QuestContract (($inventory.Fields | Where-Object Name -eq 'QuestRaidItems').IsInitOnly) 'raid root is fixed before controller construction'
    $controller = $assembly.MainModule.Types | Where-Object FullName -eq 'EFT.InventoryLogic.InventoryController'
    $construct = Quest-Method $controller '.ctor' 'EFT.InventoryLogic.IInventoryProfileInfo,System.Boolean'
    Require-QuestContract ((References-QuestField $construct 'QuestRaidItems') -and (References-QuestField $construct 'QuestStashItems')) 'controller binds both separate quest owners'
    $pickup = Quest-Method $controller 'FindQuestGridToPickUp' 'EFT.InventoryLogic.Item'
    Require-QuestContract ((References-QuestField $pickup 'QuestRaidItems') -and $pickup.ReturnType.FullName -eq 'EFT.InventoryLogic.GridItemAddress') 'raid pickup routes to the separate quest grid'
    $itemController = $assembly.MainModule.Types | Where-Object FullName -eq 'EFT.InventoryLogic.ItemController'
    $transaction = Quest-Method $itemController 'RunNetworkTransaction' 'EFT.InventoryLogic.IOperationResult,Comfort.Common.Callback'
    Require-QuestContract ($transaction.IsPublic -and !$transaction.IsStatic -and $transaction.ReturnType.FullName -eq 'System.Void') 'pickup completion transaction hook'
    $interaction = $assembly.MainModule.Types | Where-Object FullName -eq 'EFT.InteractionContextHelper'
    $take = Quest-Method $interaction 'GetAvailableInteractionState' 'EFT.GamePlayerOwner,EFT.InventoryLogic.Item,EFT.InventoryLogic.ItemController,System.String,System.String,EFT.IPlayer'
    Require-QuestContract ($take.IsStatic -and $take.IsPublic) 'native world Take interaction entry'
    $questController = $assembly.MainModule.Types | Where-Object FullName -eq 'EFT.Quests.QuestControllerClientLocalGame'
    $questSession = $assembly.MainModule.Types | Where-Object FullName -eq 'EFT.IQuestSession'
    $requestTemplates = Quest-Method $questSession 'RequestQuestsTemplates' 'System.Boolean'
    Require-QuestContract ($requestTemplates.ReturnType.FullName -eq 'System.Threading.Tasks.Task`1<System.Collections.Generic.List`1<EFT.Quests.QuestTemplate>>' -and
        $requestTemplates.Parameters[0].Name -eq 'withCompleted') 'native completed-inclusive quest template transport'
    $questBook = $assembly.MainModule.Types | Where-Object FullName -eq 'EFT.Quests.QuestBook'
    $addTemplates = Quest-Method $questBook 'AddTemplates' 'System.Collections.Generic.IEnumerable`1<EFT.Quests.QuestTemplate>'
    Require-QuestContract ($addTemplates.IsPublic -and @($addTemplates.Body.Instructions | Where-Object {
        $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.FullName -eq 'System.Void EFT.Quests.QuestBook::Load()'
    }).Count -eq 1) 'native template insertion uses profile-scoped Load'
    $handover = Quest-Method $questController 'HandoverItem' 'EFT.Quests.Quest,EFT.Quests.ConditionItem,EFT.InventoryLogic.Item[],System.Boolean'
    Require-QuestContract ($handover.IsPublic -and !$handover.IsStatic -and
        $handover.ReturnType.FullName -eq 'System.Threading.Tasks.Task`1<Comfort.Common.IResult>') 'native awaited hand-in completion'
    $getItems = Quest-Method $inventory 'GetPlayerItems' 'EFT.InventoryLogic.EPlayerItems'
    Require-QuestContract ((References-QuestField $getItems 'QuestRaidItems') -and (References-QuestField $getItems 'QuestStashItems')) 'native item selector includes both quest owners'
    $connectors = $assembly.MainModule.Types | Where-Object FullName -eq 'EFT.Quests.ConditionsConnectorsManager`1'
    $iterator = $connectors.NestedTypes | Where-Object Name -like 'CG_GetItemsForConditionIEnumerable*'
    $selector = Quest-Method $iterator 'MoveNext' ''
    $enumerate = @($selector.Body.Instructions | Where-Object {
        $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.FullName -eq
        'System.Collections.Generic.IEnumerable`1<EFT.InventoryLogic.Item> EFT.InventoryLogic.Inventory::GetPlayerItems(EFT.InventoryLogic.EPlayerItems)'
    })
    Require-QuestContract ($enumerate.Count -eq 1) 'single native eligibility enumeration'
    $mask = $selector.Body.Instructions[$selector.Body.Instructions.IndexOf($enumerate[0]) - 1]
    Require-QuestContract ($mask.OpCode.Code -eq 'Ldc_I4_S' -and [int]$mask.Operand -eq 15) 'native eligibility keeps its installed inventory mask; field ownership narrows it separately'
    foreach ($name in @('get_QuestRaidItem','get_QuestStashItem')) {
        $getter = Quest-Method $controller $name ''
        Require-QuestContract ($getter.ReturnType.FullName -eq 'EFT.InventoryLogic.ContainerCollection') "$name registered container collection"
    }
    $descriptor = $assembly.MainModule.Types | Where-Object FullName -eq 'EFT.InventoryDescriptor'
    foreach ($spec in @(@('FillBinaryData',''), @('OnJSONSerializing','System.Runtime.Serialization.StreamingContext'))) {
        $serialize = Quest-Method $descriptor $spec[0] $spec[1]
        Require-QuestContract ((References-QuestField $serialize 'QuestRaidItems') -and (References-QuestField $serialize 'QuestStashItems')) "$($spec[0]) serializes separate quest roots"
    }
    $tasks = $assembly.MainModule.Types | Where-Object FullName -eq 'EFT.UI.TasksScreen'
    $show = Quest-Method $tasks 'Show' 'EFT.InventoryLogic.InventoryController,EFT.Quests.QuestController,EFT.IEftSession,EFT.Notes.NotesManager,System.Boolean'
    Require-QuestContract ((References-QuestField $show 'QuestRaidItems') -and (References-QuestField $show 'QuestStashItems')) 'Tasks displays both separate roots'
    $instructions = $show.Body.Instructions
    $locksTransfer = $false
    for ($index = 1; $index -lt $instructions.Count - 4; $index++) {
        if ($instructions[$index].OpCode.Code -eq 'Ldsfld' -and $instructions[$index].Operand.ToString() -eq 'System.Boolean EFT.InGameStatus::InRaid' -and
            $instructions[$index - 1].Operand.ToString() -eq 'UnityEngine.CanvasGroup EFT.UI.TasksScreen::_transferCanvasGroup' -and
            $instructions[$index + 1].OpCode.Code -eq 'Ldc_I4_0' -and $instructions[$index + 2].OpCode.Code -eq 'Ceq' -and
            $instructions[$index + 4].Operand.ToString().Contains('MyExtensions::SetUnlockStatus')) { $locksTransfer = $true }
    }
    Require-QuestContract $locksTransfer 'native Tasks locks quest-stash transfers in raid'
    $templates = Get-Content (Join-Path $lab 'SPT_Runtime/SPT_Data/database/templates/items.json') -Raw | ConvertFrom-Json -AsHashtable
    $raidRoot = $templates['5963866286f7747bf429b572']
    Require-QuestContract ($raidRoot['_id'] -eq '5963866286f7747bf429b572' -and
        $raidRoot['_parent'] -eq '566abbb64bdc2d144c8b457d' -and @($raidRoot['_props']['Grids']).Count -eq 1) 'pinned intrinsic raid quest stash template'
    Write-Output 'PASS: installed EFT 40743 separate quest roots, pickup/Take/hand-in signatures, native eligibility scope, controller registration, serializers and in-raid Tasks transfer lock.'
    Write-Output 'Assembly audit only: no pickup, inventory mutation, controller replacement, gameplay save or quest-item UI was executed.'
} finally { $assembly.Dispose() }
