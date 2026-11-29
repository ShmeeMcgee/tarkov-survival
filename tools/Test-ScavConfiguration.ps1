[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $LabRoot,
    [string] $Compiler = 'C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\Roslyn\csc.exe',
    [string] $ReferenceAssemblies = (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.7.2')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$lab = (Resolve-Path -LiteralPath $LabRoot).Path
$client = Join-Path $root 'bin/probe/BepInEx/plugins/TarkovSurvival/TarkovSurvival.NativeStorageProbe.dll'
if (!(Test-Path -LiteralPath $client)) { throw 'Build the native client first.' }
$run = New-Item -ItemType Directory -Path (Join-Path $root ('.local/scav-config-test-' + [guid]::NewGuid().ToString('N')))
$references = foreach ($name in 'mscorlib.dll','System.dll','System.Core.dll') { '/reference:' + (Join-Path $ReferenceAssemblies $name) }
$exe = Join-Path $run.FullName 'ScavConfigurationVerification.exe'
& $Compiler /nologo /noconfig /nostdlib+ /warnaserror+ /target:exe @references "/out:$exe" (Join-Path $root 'tests/ScavConfigurationVerification.cs')
if ($LASTEXITCODE -ne 0) { throw 'Scav configuration verification compilation failed.' }
& $exe $lab $client $run.FullName
if ($LASTEXITCODE -ne 0) { throw 'Scav configuration verification failed.' }
