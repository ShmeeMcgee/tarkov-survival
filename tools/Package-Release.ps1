<#
.SYNOPSIS
Builds the PUBLIC Tarkov Survival release ZIP from the lab's installed, verified files.

.DESCRIPTION
Takes the server mod, the gameplay client plugins and their default configs from the installed lab (the build that
was actually tested), the trader models exactly as installed in the lab (the converted game models with their
*.look.json files and the textures those reference, plus the TraderLook plugin; Peacekeeper is the MakeHuman model),
the pinned MIT Redeploy 1.1.2 dependency, the player docs and the installer. Writes manifest.json with SHA-256 for
every file, verifies the ZIP entry by entry and writes a .sha256 sidecar.

Per Shmees (Nov 28, 2026): the real trader models ship; playing requires owning the game. Never included: QA
fixtures (NativePurchaseFixture.dll), Storyteller, _makehuman_backup, profiles, saves, logs, source.

Usage: ./tools/Package-Release.ps1 -LabRoot G:\SPT-Survival-Lab -Version 0.9.0
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $LabRoot,
    [Parameter(Mandatory)] [string] $Version,
    [string] $OutDir,
    # Forge / public build (Claude, Nov 29): no Battlestate meshes or textures at all - the MakeHuman trader models from
    # traders\_makehuman_backup, no TraderLook plugin, no *.look.json, no dumped textures; README and licence reworded.
    [switch] $Public
)
$ErrorActionPreference = 'Stop'
$workspace = Split-Path -Parent $PSScriptRoot
$lab = (Resolve-Path -LiteralPath $LabRoot).Path
if (!$OutDir) { $OutDir = Join-Path $workspace 'dist\release' }
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null

# --- pinned environment checks -------------------------------------------------------------------------------
if ([Reflection.AssemblyName]::GetAssemblyName((Join-Path $lab 'SPT_Runtime\SPTarkov.Server.Core.dll')).Version -ne [version]'4.1.6.0') { throw 'Lab is not SPT 4.1.6.' }
if ((Get-Item (Join-Path $lab 'EscapeFromTarkov.exe')).VersionInfo.ProductVersion -notmatch '^0\.16\.9\.5-40743') { throw 'Lab is not EFT 40743.' }
$redeployZip = Join-Path $workspace '.local\downloads\Redeploy-1.1.2.zip'
if ((Get-FileHash $redeployZip).Hash -ne 'E3A4A5111D36B58AEC61DED39311CE0D5255AB38B8EF8AFB885C0789D6A447D4') { throw 'Redeploy 1.1.2 archive did not verify.' }

# --- what ships: (zip path) = (source path) ---------------------------------------------------------------
$files = [ordered]@{}
$serverDir = Join-Path $lab 'SPT_Runtime\user\mods\TarkovSurvival'
foreach ($f in Get-ChildItem $serverDir -File) { $files["SPT_Runtime/user/mods/TarkovSurvival/$($f.Name)"] = $f.FullName }
foreach ($f in Get-ChildItem (Join-Path $serverDir 'quests-native') -File) { $files["SPT_Runtime/user/mods/TarkovSurvival/quests-native/$($f.Name)"] = $f.FullName }
# installed Redeploy (byte-identical to the pinned archive; checked below)
$files['SPT_Runtime/user/mods/Redeploy/maschine-Redeploy.Server.dll'] = Join-Path $lab 'SPT_Runtime\user\mods\Redeploy\maschine-Redeploy.Server.dll'
$files['BepInEx/plugins/maschine-Redeploy.Client.dll'] = Join-Path $lab 'BepInEx\plugins\maschine-Redeploy.Client.dll'
$files['BepInEx/plugins/maschine-Redeploy.Core.dll'] = Join-Path $lab 'BepInEx\plugins\maschine-Redeploy.Core.dll'
# gameplay client plugins (the names are historical: AutoRespawnPrototype = building & respawn, NativeStorageProbe = world, storage & traders)
foreach ($n in 'TarkovSurvival.Core.dll', 'TarkovSurvival.AutoRespawnPrototype.dll', 'TarkovSurvival.NativeStorageProbe.dll', 'TarkovSurvival.LifecycleProbe.dll', 'menu-background.png') {
    $files["BepInEx/plugins/TarkovSurvival/$n"] = Join-Path $lab "BepInEx\plugins\TarkovSurvival\$n"
}
if (!$Public) { $files['BepInEx/plugins/TarkovSurvival-TraderLook/TarkovSurvival.TraderLook.dll'] = Join-Path $lab 'BepInEx\plugins\TarkovSurvival-TraderLook\TarkovSurvival.TraderLook.dll' }
# trader models exactly as installed in the lab, minus Storyteller and the MakeHuman backups
$traderDir = Join-Path $lab 'BepInEx\plugins\TarkovSurvival\traders'
$traders = 'Jaeger', 'Therapist', 'Prapor', 'Skier', 'Mechanic', 'Ragman', 'Fence', 'Peacekeeper'
$lookStage = Join-Path $OutDir 'look-stage'
if (Test-Path $lookStage) { Remove-Item $lookStage -Recurse -Force }
New-Item -ItemType Directory -Path $lookStage -Force | Out-Null
foreach ($f in Get-ChildItem $traderDir -File) {
    if ($f.Name -like 'Storyteller*') { continue }
    $trader = ($f.Name -split '[._]')[0]
    if ($traders -notcontains $trader) { throw "Unexpected trader file: $($f.Name)" }
    if ($Public -and $f.Name -like '*.look.json') { continue }
    if ($Public -and $f.Name -like '*.tsm') {
        $backup = Join-Path $traderDir "_makehuman_backup\$($f.Name)"
        if (!(Test-Path $backup)) { throw "No MakeHuman model for $trader" }
        $files["BepInEx/plugins/TarkovSurvival/traders/$($f.Name)"] = $backup
        continue
    }
    if ($f.Name -like '*.look.json') {
        # the lab points texture_dir at the dump outside the plugin folder; the release keeps the textures inside it.
        # TraderLook resolves texture_dir with Path.GetFullPath(Path.Combine(<traders folder>, texture_dir)).
        $raw = [IO.File]::ReadAllText($f.FullName)
        $look = $raw | ConvertFrom-Json
        $srcTex = [IO.Path]::GetFullPath((Join-Path $traderDir $look.texture_dir))
        $relNew = "textures\\$trader"
        $escapedOld = [regex]::Escape(($look.texture_dir -replace '\\', '\\'))
        $new = [regex]::Replace($raw, '"texture_dir":\s*"[^"]*"', ('"texture_dir": "' + $relNew + '"'), 1)
        if ($new -eq $raw) { throw "texture_dir not rewritten in $($f.Name)" }
        $staged = Join-Path $lookStage $f.Name
        [IO.File]::WriteAllText($staged, $new, (New-Object Text.UTF8Encoding $false))
        $files["BepInEx/plugins/TarkovSurvival/traders/$($f.Name)"] = $staged
        $refs = [regex]::Matches($raw, '"file":\s*"([^"]+)"') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
        foreach ($tex in $refs) {
            $p = Join-Path $srcTex $tex
            if (Test-Path $p) { $files["BepInEx/plugins/TarkovSurvival/traders/textures/$trader/$tex"] = $p }
            else { Write-Warning "$trader references $tex which the lab does not have either; skipped" }
        }
    } else {
        $files["BepInEx/plugins/TarkovSurvival/traders/$($f.Name)"] = $f.FullName
    }
}
$files['BepInEx/plugins/TarkovSurvival/traders/CREDITS.txt'] = Join-Path $workspace 'tools\traders\CREDITS.txt'
# default configs (kept if the player already has them)
$files['BepInEx/config/com.maschine.Redeploy.cfg'] = Join-Path $workspace 'config\com.maschine.Redeploy.cfg'
$files['BepInEx/config/TarkovSurvival/survival.json'] = Join-Path $lab 'BepInEx\config\TarkovSurvival\survival.json'
# docs, licences, installer
$readme = Join-Path $workspace 'release\README.txt'
if ($Public) {
    $txt = [IO.File]::ReadAllText($readme)
    $txt = $txt.Replace("The camp traders use Escape from Tarkov's own trader models, converted for the mod; Peacekeeper's body was built with`nMakeHuman / MPFB from CC0 and CC-BY 4.0 community assets (authors in BepInEx\plugins\TarkovSurvival\traders\CREDITS.txt).", "The camp traders are original characters built with MakeHuman / MPFB from CC0 and CC-BY 4.0 community assets`n(authors in BepInEx\plugins\TarkovSurvival\traders\CREDITS.txt). No Battlestate models or textures are included.")
    if ($txt -match "Tarkov's own trader models") { throw 'README public rewording failed' }
    $readme = Join-Path $OutDir 'README-public.txt'; [IO.File]::WriteAllText($readme, $txt, (New-Object Text.UTF8Encoding $false))
}
$files['README.txt'] = $readme
$files['Install-TarkovSurvival.ps1'] = Join-Path $workspace 'release\Install-TarkovSurvival.ps1'
$files['PLAYER-GUIDE.md'] = Join-Path $workspace 'PLAYER-GUIDE.md'
$files['STORY.md'] = Join-Path $workspace 'STORY.md'
$files['LICENSES/Redeploy-LICENSE.txt'] = Join-Path $workspace 'licenses\Redeploy-LICENSE.txt'
$lic = Join-Path $workspace 'release\TarkovSurvival-LICENSE.txt'
if ($Public) {
    $txt = [IO.File]::ReadAllText($lic)
    $txt = $txt.Replace("Third-party parts keep their own licences: Redeploy by maschine (MIT, see Redeploy-LICENSE.txt) and the`nMakeHuman / MPFB body used for Peacekeeper (CC0 and CC-BY 4.0, see BepInEx\plugins\TarkovSurvival\traders\CREDITS.txt).`nThe trader models and textures are Escape from Tarkov's own, converted for use inside the game you own; they remain`nthe property of Battlestate Games and are provided for personal use with your own copy of the game only.", "Third-party parts keep their own licences: Redeploy by maschine (MIT, see Redeploy-LICENSE.txt) and the`nMakeHuman / MPFB trader bodies and clothing (CC0 and CC-BY 4.0, see BepInEx\plugins\TarkovSurvival\traders\CREDITS.txt).`nThis release contains no Escape from Tarkov models, textures or other Battlestate Games assets.")
    if ($txt -match "Battlestate Games and are provided") { throw 'Licence public rewording failed' }
    $lic = Join-Path $OutDir 'TarkovSurvival-LICENSE-public.txt'; [IO.File]::WriteAllText($lic, $txt, (New-Object Text.UTF8Encoding $false))
}
$files['LICENSES/TarkovSurvival-LICENSE.txt'] = $lic

# --- safety checks ------------------------------------------------------------------------------------------
foreach ($k in $files.Keys) {
    if (!(Test-Path -LiteralPath $files[$k] -PathType Leaf)) { throw "Missing source for $k : $($files[$k])" }
    if ($k -match 'NativePurchaseFixture|Storyteller|_makehuman|\.pdb$|profiles|looted-|base-markers|checkpoints|\.log$') { throw "Refusing to ship $k" }
    if ($Public -and $k -match 'TraderLook|\.look\.json$|/traders/textures/') { throw "Public build must not ship $k" }
}
# installed Redeploy must match the pinned archive
Add-Type -AssemblyName System.IO.Compression.FileSystem
$rz = [IO.Compression.ZipFile]::OpenRead($redeployZip)
try {
    foreach ($e in $rz.Entries) {
        $s = $e.Open(); try { $h = (Get-FileHash -InputStream $s).Hash } finally { $s.Dispose() }
        if ($h -ne (Get-FileHash $files[$e.FullName]).Hash) { throw "Installed $($e.FullName) differs from Redeploy 1.1.2." }
    }
} finally { $rz.Dispose() }
# the server DLL and client DLLs must match the workspace build outputs
$pairs = @{
    'SPT_Runtime/user/mods/TarkovSurvival/TarkovSurvival.Server.dll' = 'bin\package\SPT_Runtime\user\mods\TarkovSurvival\TarkovSurvival.Server.dll'
    'BepInEx/plugins/TarkovSurvival/TarkovSurvival.Core.dll' = 'bin\prototype\BepInEx\plugins\TarkovSurvival\TarkovSurvival.Core.dll'
    'BepInEx/plugins/TarkovSurvival/TarkovSurvival.AutoRespawnPrototype.dll' = 'bin\prototype\BepInEx\plugins\TarkovSurvival\TarkovSurvival.AutoRespawnPrototype.dll'
    'BepInEx/plugins/TarkovSurvival/TarkovSurvival.NativeStorageProbe.dll' = 'bin\probe\BepInEx\plugins\TarkovSurvival\TarkovSurvival.NativeStorageProbe.dll'
}
foreach ($k in $pairs.Keys) {
    if ((Get-FileHash $files[$k]).Hash -ne (Get-FileHash (Join-Path $workspace $pairs[$k])).Hash) { throw "Installed $k differs from the workspace build." }
}

# --- stage, manifest, zip -------------------------------------------------------------------------------------
$name = "TarkovSurvival-$Version-SPT4.1.6" + $(if ($Public) { '-public' } else { '' })
$stage = Join-Path $OutDir $name
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage -Force | Out-Null
$manifest = @()
foreach ($k in $files.Keys) {
    $dest = Join-Path $stage ($k -replace '/', '\')
    New-Item -ItemType Directory -Path (Split-Path $dest -Parent) -Force | Out-Null
    Copy-Item -LiteralPath $files[$k] -Destination $dest
    $h = (Get-FileHash $dest).Hash
    if ($h -ne (Get-FileHash $files[$k]).Hash) { throw "Copy failed: $k" }
    $manifest += [ordered]@{ Path = $k; SHA256 = $h; Length = (Get-Item $dest).Length }
}
$meta = [ordered]@{
    Name = 'Tarkov Survival'; Version = $Version; Kind = $(if ($Public) { 'Public beta (Forge build, MakeHuman traders)' } else { 'Public beta' }); CreatedUtc = [DateTime]::UtcNow.ToString('o')
    SptVersion = '4.1.6'; EftBuild = '0.16.9.5.40743'; RedeployVersion = '1.1.2'
    Website = 'https://shmees.dev/tarkov-survival.html'; Files = $manifest
}
$manifestPath = Join-Path $stage 'manifest.json'
[IO.File]::WriteAllText($manifestPath, ($meta | ConvertTo-Json -Depth 6), (New-Object Text.UTF8Encoding $false))
$zipPath = Join-Path $OutDir "$name.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
$za = [IO.Compression.ZipFile]::Open($zipPath, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($m in $manifest) { [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($za, (Join-Path $stage ($m.Path -replace '/', '\')), $m.Path, [IO.Compression.CompressionLevel]::Optimal) | Out-Null }
    [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($za, $manifestPath, 'manifest.json', [IO.Compression.CompressionLevel]::Optimal) | Out-Null
} finally { $za.Dispose() }
$zip = [IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    if ($zip.Entries.Count -ne $manifest.Count + 1) { throw 'Archive entry count mismatch.' }
    foreach ($m in $manifest) {
        $e = $zip.GetEntry($m.Path); if ($null -eq $e -or $e.Length -ne $m.Length) { throw "Archive entry missing: $($m.Path)" }
        $s = $e.Open(); try { $h = (Get-FileHash -InputStream $s).Hash } finally { $s.Dispose() }
        if ($h -ne $m.SHA256) { throw "Archive checksum mismatch: $($m.Path)" }
    }
} finally { $zip.Dispose() }
$hash = (Get-FileHash $zipPath).Hash
[IO.File]::WriteAllText("$zipPath.sha256", "$hash  $name.zip`n")
Write-Output "Release: $zipPath"
Write-Output ("Files: {0}; size: {1:N1} MB; SHA256: {2}" -f $manifest.Count, ((Get-Item $zipPath).Length / 1MB), $hash)
