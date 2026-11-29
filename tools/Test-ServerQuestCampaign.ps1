[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $SptRuntime,
    [string] $Dotnet = 'dotnet'
)
# Read-only: validates config/quests-native against the installed SPT 4.1.6 database and checks per-profile scoping.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$runtime = (Resolve-Path -LiteralPath $SptRuntime).Path
if ([Reflection.AssemblyName]::GetAssemblyName((Join-Path $runtime 'SPTarkov.Server.Core.dll')).Version -ne [version]'4.1.6.0') {
    throw 'The quest campaign test requires the matching SPT 4.1.6 database and assemblies.'
}
$state = New-Item -ItemType Directory -Force -Path (Join-Path $root '.local/dotnet-state')
$env:DOTNET_CLI_HOME = $state.FullName
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
& $Dotnet run --project (Join-Path $root 'tests/ServerQuestCampaignVerification.csproj') -c Release --no-launch-profile `
    "-p:SptRuntimeDir=$runtime" -p:NuGetAudit=false -p:RestoreIgnoreFailedSources=true -p:UseSharedCompilation=false `
    -- $runtime (Join-Path $root 'config/quests-native')
if ($LASTEXITCODE -ne 0) { throw 'Survival quest campaign verification failed.' }
