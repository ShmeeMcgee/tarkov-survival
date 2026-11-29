[CmdletBinding()]
param(
    [string] $Compiler = 'C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\Roslyn\csc.exe',
    [string] $ReferenceAssemblies = (Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.7.2'),
    [switch] $Test
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root 'bin'
New-Item -ItemType Directory -Path $output -Force | Out-Null
$references = foreach ($name in 'mscorlib.dll','System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Xml.dll') {
    '/reference:' + (Join-Path $ReferenceAssemblies $name)
}
$common = @('/nologo','/noconfig','/nostdlib+','/warnaserror+','/deterministic+','/optimize+') + $references
$library = Join-Path $output 'TarkovSurvival.Core.dll'
$sources = (Get-ChildItem -LiteralPath (Join-Path $root 'src/Survival.Core') -Filter '*.cs' -File).FullName
& $Compiler @common /target:library "/out:$library" @sources
if ($LASTEXITCODE -ne 0) { throw "Core compilation failed ($LASTEXITCODE)." }

if ($Test) {
    $testProgram = Join-Path $output 'CoreVerification.exe'
    & $Compiler @common /target:exe "/reference:$library" "/out:$testProgram" (Join-Path $root 'tests/CoreVerification.cs') (Join-Path $root 'tests/TraderPurchaseVerification.cs') (Join-Path $root 'tests/QuestInventoryVerification.cs') (Join-Path $root 'tests/TransitEntryVerification.cs') (Join-Path $root 'tests/SecurePouchVerification.cs')
    if ($LASTEXITCODE -ne 0) { throw "Test compilation failed ($LASTEXITCODE)." }
    $testDirectory = Join-Path $output ([guid]::NewGuid().ToString('N'))
    & $testProgram $testDirectory (Join-Path $root 'config/survival.json')
    if ($LASTEXITCODE -ne 0) { throw "Core verification failed ($LASTEXITCODE)." }
    $bridgeProgram = Join-Path $output 'QuestObjectiveBridgeVerification.exe'
    & $Compiler @common /target:exe "/reference:$library" "/out:$bridgeProgram" (Join-Path $root 'tests/QuestObjectiveBridgeVerification.cs')
    if ($LASTEXITCODE -ne 0) { throw "Bridge test compilation failed ($LASTEXITCODE)." }
    & $bridgeProgram (Join-Path $output ([guid]::NewGuid().ToString('N'))) (Join-Path $root 'config/survival.json') (Join-Path $root 'config/quests-native/survival-bridges.json')
    if ($LASTEXITCODE -ne 0) { throw "Quest objective bridge verification failed ($LASTEXITCODE)." }
}
