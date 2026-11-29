[CmdletBinding()]
param([Parameter(Mandatory)][string]$LabRoot,
 [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{24}$')][string]$QaProfileId,
 [string]$Dotnet='dotnet')
$ErrorActionPreference='Stop'
$lab=(Resolve-Path -LiteralPath $LabRoot).Path
$runtime=Join-Path $lab 'SPT_Runtime'
if([Reflection.AssemblyName]::GetAssemblyName((Join-Path $runtime 'SPTarkov.Server.Core.dll')).Version -ne [version]'4.1.6.0'){throw 'Pinned SPT 4.1.6 required.'}
$profile=Join-Path $runtime "user/profiles/$QaProfileId.json"
$campaign=Join-Path $lab "BepInEx/config/TarkovSurvival/player-checkpoints/$QaProfileId.json.latest"
$account=Get-Content -LiteralPath $profile -Raw|ConvertFrom-Json
if($account.info.username -notlike 'SurvQa*' -or $account.info.edition -ne 'Tarkov Survival'){throw 'Existing disposable QA profile required.'}
$before=(Get-FileHash -LiteralPath $profile).Hash
$saved=(Get-FileHash -LiteralPath $campaign).Hash
$root=Split-Path -Parent $PSScriptRoot
$env:DOTNET_CLI_HOME=(New-Item (Join-Path $root '.local/dotnet-state') -ItemType Directory -Force).FullName
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
& $Dotnet run --project (Join-Path $root 'tests/ServerLivingExitVerification.csproj') -c Release --no-launch-profile `
 "-p:SptRuntimeDir=$runtime" -p:NuGetAudit=false -p:UseSharedCompilation=false -- $profile $campaign
if($LASTEXITCODE -ne 0){throw 'Living exit health verification failed.'}
if((Get-FileHash -LiteralPath $profile).Hash -ne $before -or (Get-FileHash -LiteralPath $campaign).Hash -ne $saved){throw 'Read-only QA input changed.'}
