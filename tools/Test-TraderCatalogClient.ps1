[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $LabRoot,
    [Parameter(Mandatory)] [string] $CatalogResponse,
    [string] $Compiler = 'C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\Roslyn\csc.exe',
    [string] $ReferenceAssemblies = (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.7.2')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$lab = (Resolve-Path -LiteralPath $LabRoot).Path
$response = (Resolve-Path -LiteralPath $CatalogResponse).Path
$run = New-Item -ItemType Directory -Path (Join-Path $root ('.local/client-catalog-' + [guid]::NewGuid().ToString('N')))
$references = foreach ($name in 'mscorlib.dll','System.dll','System.Core.dll','Facades/netstandard.dll') { '/reference:' + (Join-Path $ReferenceAssemblies $name) }
foreach ($source in (Join-Path $root 'bin/TarkovSurvival.Core.dll'), (Join-Path $lab 'EscapeFromTarkov_Data/Managed/Newtonsoft.Json.dll')) {
    Copy-Item -LiteralPath $source -Destination $run.FullName
    $references += '/reference:' + (Join-Path $run.FullName (Split-Path -Leaf $source))
}
$exe = Join-Path $run.FullName 'TraderCatalogVerification.exe'
& $Compiler /nologo /noconfig /nostdlib+ /warnaserror+ /target:exe @references "/out:$exe" (Join-Path $root 'src/Survival.Client/NativeTraderCatalogSnapshot.cs') (Join-Path $root 'tests/TraderCatalogVerification.cs')
if ($LASTEXITCODE -ne 0) { throw 'Client catalog test compilation failed.' }
& $exe $response
if ($LASTEXITCODE -ne 0) { throw 'Client catalog verification failed.' }
