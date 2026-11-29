[CmdletBinding()]
param([Parameter(Mandatory)] [string] $LabRoot)

$ErrorActionPreference = 'Stop'
$lab = (Resolve-Path -LiteralPath $LabRoot).Path
if ((Get-Item -LiteralPath (Join-Path $lab 'EscapeFromTarkov.exe')).VersionInfo.ProductVersion -notmatch '^0\.16\.9\.5-40743(?:-|$)') {
    throw 'Scav activation contracts are pinned to EFT 40743.'
}
Add-Type -Path (Join-Path $lab 'SPT_Runtime/Mono.Cecil.dll')
$assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $lab 'EscapeFromTarkov_Data/Managed/Assembly-CSharp.dll'))
function Require-Contract([bool] $Condition, [string] $Message) {
    if (!$Condition) { throw "Unsupported native scav contract: $Message" }
}
function Find-Call($Instructions, [string] $Target) {
    for ($index = 0; $index -lt $Instructions.Count; $index++) {
        if ($Instructions[$index].OpCode.Code -in @('Call', 'Callvirt') -and
            $Instructions[$index].Operand.ToString().Contains($Target)) { return $index }
    }
    return -1
}
try {
    $creator = $assembly.MainModule.Types | Where-Object FullName -eq 'BotCreatorClient'
    $spawner = $assembly.MainModule.Types | Where-Object FullName -eq 'EFT.BotSpawner'
    $profileData = $assembly.MainModule.Types | Where-Object FullName -eq 'BotCreationData'
    $factory = @($profileData.Methods | Where-Object Name -eq 'Create')
    Require-Contract ($factory.Count -eq 1 -and
        ($factory[0].Parameters.ParameterType.FullName -join ',') -eq
        'IGetProfileData,IBotCreator,System.Int32,ITokenGetter') 'profile factory token-provider signature'
    Require-Contract ($spawner.Interfaces.InterfaceType.FullName -contains 'ITokenGetter') 'spawner provides the native raid token'
    $tokenMethod = @($spawner.Methods | Where-Object Name -eq 'GetCancelToken')
    Require-Contract ($tokenMethod.Count -eq 1 -and $tokenMethod[0].ReturnType.FullName -eq
        'System.Threading.CancellationToken' -and $tokenMethod[0].Parameters.Count -eq 0) 'raid token getter signature'
    $factoryState = $profileData.NestedTypes | Where-Object Name -eq 'CG_Create'
    $factoryMove = @($factoryState.Methods | Where-Object Name -eq 'MoveNext')
    Require-Contract ($factoryMove.Count -eq 1) 'native asynchronous profile factory'
    $tokenCalls = @($factoryMove[0].Body.Instructions | Where-Object {
        $_.OpCode.Code -eq 'Callvirt' -and $_.Operand.ToString().Contains('ITokenGetter::GetCancelToken')
    })
    Require-Contract ($tokenCalls.Count -eq 2) 'both profile-factory branches require a nonnull token provider'
    $visual = @($creator.Methods | Where-Object Name -eq 'SwitchBotVisual')
    Require-Contract ($visual.Count -eq 1) 'one native visual hook'
    Require-Contract (!$visual[0].IsStatic -and $visual[0].ReturnType.FullName -eq 'System.Void' -and
        ($visual[0].Parameters.ParameterType.FullName -join ',') -eq 'EFT.BotOwner,System.Boolean') 'visual hook signature'
    $callback = @($spawner.Methods | Where-Object Name -eq 'ActivateBotCallback')
    Require-Contract ($callback.Count -eq 1) 'one native activation callback'
    Require-Contract (($callback[0].Parameters.ParameterType.FullName -join ',') -eq
        'EFT.BotOwner,BotCreationData,System.Action`1<EFT.BotOwner>,System.Boolean,System.Diagnostics.Stopwatch') 'activation callback signature'
    $instructions = $callback[0].Body.Instructions
    $stopped = Find-Call $instructions 'BotCreationData::get_SpawnStopped'
    $remove = Find-Call $instructions 'BotLeaveData::RemoveFromMap'
    $register = Find-Call $instructions 'BotsList::Add'
    Require-Contract ($stopped -ge 0 -and $stopped -lt $remove -and $remove -lt $register) 'stopped batch removes before registration'
    Require-Contract ($instructions[$stopped + 1].OpCode.Code -in @('Brfalse', 'Brfalse_S') -and
        $instructions[$stopped + 1].Operand.Offset -gt $instructions[$remove].Offset -and
        $instructions[$stopped + 1].Operand.Offset -lt $instructions[$register].Offset) 'normal admission jumps over the cancellation branch'
    $counterWrites = @($instructions | Select-Object -First $remove | Where-Object {
        $_.OpCode.Code -eq 'Stfld' -and $_.Operand.ToString().Contains('::_inSpawnProcess')
    })
    Require-Contract ($counterWrites.Count -ge 1 -and $instructions[$remove + 1].OpCode.Code -eq 'Ret') 'native stopped branch updates pending count and returns'

    $prepare = @($creator.Methods | Where-Object Name -eq 'method_3')
    Require-Contract ($prepare.Count -eq 1) 'native preactivation path'
    $instructions = $prepare[0].Body.Instructions
    $preactivate = Find-Call $instructions 'EFT.BotOwner::PreActivate'
    $reveal = Find-Call $instructions 'BotCreatorClient::SwitchBotVisual'
    $complete = Find-Call $instructions 'System.Action`1<EFT.BotOwner>::Invoke'
    Require-Contract ($preactivate -ge 0 -and $preactivate -lt $reveal -and $reveal -lt $complete -and
        $instructions[$reveal - 1].OpCode.Code -eq 'Ldc_I4_1') 'preactivation precedes reveal and native completion'

    $state = $creator.NestedTypes | Where-Object Name -eq 'CG_CreateBot'
    $move = @($state.Methods | Where-Object Name -eq 'MoveNext')
    Require-Contract ($move.Count -eq 1) 'native asynchronous creation state machine'
    $instructions = $move[0].Body.Instructions
    $store = Find-Call $instructions 'BotCreatorClient::StoreBotRenderers'
    $hide = Find-Call $instructions 'BotCreatorClient::SwitchBotVisual'
    $created = Find-Call $instructions 'System.Action`1<EFT.BotOwner>::Invoke'
    Require-Contract ($store -ge 0 -and $store -lt $hide -and $hide -lt $created -and
        $instructions[$hide - 1].OpCode.Code -eq 'Ldc_I4_0') 'new native owner hides before its creation callback'
    Write-Output 'PASS: EFT 40743 profile token provider, native hook signatures, hidden-owner callback order and stopped-batch cleanup/bookkeeping contracts.'
    Write-Output 'This checks assembly contracts only; it does not verify rendered visibility, native spawning, memory cleanup or compatibility with other patches.'
} finally { $assembly.Dispose() }
