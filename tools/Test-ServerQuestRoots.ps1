[CmdletBinding()]
param([Parameter(Mandatory)][string]$LabRoot,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{24}$')][string]$QaProfileId,
    [string]$ProfileFixture, [string]$Dotnet='dotnet')
$ErrorActionPreference='Stop'
$lab=(Resolve-Path $LabRoot).Path
$runtime=Join-Path $lab 'SPT_Runtime'
if([Reflection.AssemblyName]::GetAssemblyName((Join-Path $runtime 'SPTarkov.Server.Core.dll')).Version -ne [version]'4.1.6.0'){throw 'Pinned SPT 4.1.6 assemblies required.'}
$profile=Join-Path $runtime "user/profiles/$QaProfileId.json"
$account=Get-Content $profile -Raw|ConvertFrom-Json
if($account.info.username -notlike 'SurvQa*' -or $account.info.edition -ne 'Tarkov Survival'){throw 'Use an existing disposable Survival QA account.'}
if(!$ProfileFixture){$ProfileFixture=$profile}
$fixture=Get-Content $ProfileFixture -Raw|ConvertFrom-Json
if($fixture.info.username -notlike 'SurvQa*' -or $fixture.info.edition -ne 'Tarkov Survival' -or $fixture.info.id -ne $QaProfileId){throw 'Fixture is not the same existing disposable QA identity.'}
$before=(Get-FileHash $profile).Hash;$fixtureBefore=(Get-FileHash $ProfileFixture).Hash
$root=Split-Path -Parent $PSScriptRoot
$env:DOTNET_CLI_HOME=(New-Item (Join-Path $root '.local/dotnet-state') -ItemType Directory -Force).FullName
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
& $Dotnet run --project (Join-Path $root 'tests/ServerQuestRootVerification.csproj') -c Release --no-launch-profile `
    "-p:SptRuntimeDir=$runtime" -p:NuGetAudit=false -p:UseSharedCompilation=false -- $runtime $ProfileFixture
if($LASTEXITCODE -ne 0){throw 'Server quest-root verification failed.'}
if((Get-FileHash $profile).Hash -ne $before -or (Get-FileHash $ProfileFixture).Hash -ne $fixtureBefore){throw 'Read-only test input changed.'}
