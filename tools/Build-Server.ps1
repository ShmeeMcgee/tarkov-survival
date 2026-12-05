[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $SptRuntime,
    [string] $Dotnet = 'dotnet'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$runtime = (Resolve-Path -LiteralPath $SptRuntime).Path
$core = Join-Path $runtime 'SPTarkov.Server.Core.dll'
if ([Reflection.AssemblyName]::GetAssemblyName($core).Version -ne [version]'4.1.6.0') {
    throw 'Build against SPT 4.1.6.0 server assemblies.'
}

$dotnetState = New-Item -Path (Join-Path $root '.local/dotnet-state') -ItemType Directory -Force
$env:DOTNET_CLI_HOME = $dotnetState.FullName
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$project = Join-Path $root 'src/Survival.Server/TarkovSurvival.Server.csproj'
$package = Join-Path $root 'bin/package/SPT_Runtime/user/mods/TarkovSurvival'
& $Dotnet build $project -c Release -p:SptRuntimeDir="$runtime" -p:NuGetAudit=false --ignore-failed-sources -o $package --disable-build-servers
if ($LASTEXITCODE -ne 0) { throw "Server mod build failed ($LASTEXITCODE)." }
Copy-Item -LiteralPath (Join-Path $root 'config/economy.json') -Destination $package -Force
Copy-Item -LiteralPath (Join-Path $root 'config/world-traders.json') -Destination $package -Force
Get-ChildItem -LiteralPath (Join-Path $root 'config') -Filter 'world-traders-*.json' | Copy-Item -Destination $package -Force
Copy-Item -LiteralPath (Join-Path $root 'config/balance.json') -Destination $package -Force
Copy-Item -LiteralPath (Join-Path $root 'config/wanted-board.json') -Destination $package -Force
Copy-Item -LiteralPath (Join-Path $root 'config/trader-builds.json') -Destination $package -Force
$questPackage = New-Item -ItemType Directory -Force -Path (Join-Path $package 'quests-native')
foreach ($name in 'survival-quests.json','survival-locales-en.json','survival-bridges.json','quest-campaign.json') {
    Copy-Item -LiteralPath (Join-Path $root "config/quests-native/$name") -Destination $questPackage.FullName -Force
}
