[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $LabRoot,
    [string] $Compiler = 'C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\Roslyn\csc.exe',
    [string] $ReferenceAssemblies = (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.7.2')
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$lab = (Resolve-Path -LiteralPath $LabRoot).Path
& (Join-Path $PSScriptRoot 'Build-Core.ps1') -Compiler $Compiler -ReferenceAssemblies $ReferenceAssemblies
$run = New-Item -ItemType Directory -Path (Join-Path $root ('.local/native-items-test-' + [guid]::NewGuid().ToString('N')))
$references = foreach ($name in 'mscorlib.dll','System.dll','System.Core.dll','Facades/netstandard.dll') {
    '/reference:' + (Join-Path $ReferenceAssemblies $name)
}
foreach ($source in (Join-Path $root 'bin/TarkovSurvival.Core.dll'), (Join-Path $lab 'EscapeFromTarkov_Data/Managed/Newtonsoft.Json.dll'),
    (Join-Path $lab 'BepInEx/core/BepInEx.dll')) {
    Copy-Item -LiteralPath $source -Destination $run.FullName
    $references += '/reference:' + (Join-Path $run.FullName (Split-Path -Leaf $source))
}
$exe = Join-Path $run.FullName 'NativeInventoryVerification.exe'
& $Compiler /nologo /noconfig /nostdlib+ /warnaserror+ /target:exe @references "/out:$exe" (Join-Path $root 'src/Survival.Client/FlatItemRecords.cs') (Join-Path $root 'src/Survival.Client/SurvivalProfile.cs') (Join-Path $root 'tests/NativeInventoryVerification.cs')
if ($LASTEXITCODE -ne 0) { throw 'Native inventory verification build failed.' }
& $exe (Join-Path $lab 'SPT_Runtime/SPT_Data/database/templates/defaultEquipmentPresets.json') (Join-Path $root 'config/survival.json') $run.FullName
if ($LASTEXITCODE -ne 0) { throw 'Native inventory verification failed.' }
