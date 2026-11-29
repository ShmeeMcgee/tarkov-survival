[CmdletBinding()]
param([string] $LabRoot)

$ErrorActionPreference = 'Stop'
$workspace = Split-Path -Parent $PSScriptRoot
$files = [Collections.Generic.List[string]]::new()
$extensions = @('.cs', '.csproj', '.props', '.ps1', '.json', '.cfg', '.md', '.txt')
foreach ($directory in @('src', 'tests', 'tools', 'config', 'licenses')) {
    foreach ($file in Get-ChildItem -LiteralPath (Join-Path $workspace $directory) -File -Recurse) {
        $relative = $file.FullName.Substring($workspace.Length + 1).Replace('\', '/')
        if ($relative -match '(^|/)(bin|obj)(/|$)' -or $file.Extension -notin $extensions) { continue }
        $files.Add($relative)
    }
}
foreach ($name in @('README.md', 'PLAYTEST.md', 'MODLOG.md', 'MODDING_PLAN.md', 'QUESTS.md', 'INSTALL-DEVELOPMENT.md', 'CLAUDE-HANDOFF.txt', 'SURVIVAL-STATUS.txt')) {
    $files.Add($name)
}
$binaries = @(
    'bin/package/SPT_Runtime/user/mods/TarkovSurvival/TarkovSurvival.Server.dll',
    'bin/package/SPT_Runtime/user/mods/TarkovSurvival/economy.json',
    'bin/package/SPT_Runtime/user/mods/TarkovSurvival/world-traders.json',
    'bin/probe/BepInEx/plugins/TarkovSurvival/TarkovSurvival.Core.dll',
    'bin/probe/BepInEx/plugins/TarkovSurvival/TarkovSurvival.LifecycleProbe.dll',
    'bin/probe/BepInEx/plugins/TarkovSurvival/TarkovSurvival.NativeStorageProbe.dll',
    'bin/prototype/BepInEx/plugins/TarkovSurvival/TarkovSurvival.Core.dll',
    'bin/prototype/BepInEx/plugins/TarkovSurvival/TarkovSurvival.AutoRespawnPrototype.dll'
)
foreach ($relative in $binaries) { $files.Add($relative) }
$dependency = '.local/downloads/Redeploy-1.1.2.zip'
if ((Get-FileHash -LiteralPath (Join-Path $workspace $dependency)).Hash -ne 'E3A4A5111D36B58AEC61DED39311CE0D5255AB38B8EF8AFB885C0789D6A447D4') {
    throw 'The pinned Redeploy 1.1.2 archive did not verify.'
}
$files.Add($dependency)
$coreCopies = @($binaries | Where-Object { $_ -like '*/TarkovSurvival.Core.dll' })
if ((Get-FileHash (Join-Path $workspace $coreCopies[0])).Hash -ne (Get-FileHash (Join-Path $workspace $coreCopies[1])).Hash) {
    throw 'The client packages contain different Core builds.'
}
if ($LabRoot) {
    $lab = (Resolve-Path -LiteralPath $LabRoot).Path
    if ([Reflection.AssemblyName]::GetAssemblyName((Join-Path $lab 'SPT_Runtime/SPTarkov.Server.Core.dll')).Version -ne [version]'4.1.6.0' -or
        (Get-Item -LiteralPath (Join-Path $lab 'EscapeFromTarkov.exe')).VersionInfo.ProductVersion -notmatch '^0\.16\.9\.5-40743(?:-|$)') {
        throw 'The lab is not the pinned SPT 4.1.6 / EFT 40743 installation.'
    }
    foreach ($relative in $binaries | Where-Object { $_ -like '*.dll' }) {
        $installed = if ($relative -like 'bin/package/*') {
            Join-Path $lab $relative.Substring('bin/package/'.Length)
        } else { Join-Path $lab ('BepInEx/plugins/TarkovSurvival/' + (Split-Path -Leaf $relative)) }
        if ((Get-FileHash -LiteralPath $installed).Hash -ne (Get-FileHash -LiteralPath (Join-Path $workspace $relative)).Hash) {
            throw "Staged/installed mismatch: $(Split-Path -Leaf $relative)"
        }
    }
}

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$name = 'Survival-Lab-Development-' + $stamp + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
$distribution = New-Item -ItemType Directory -Path (Join-Path $workspace 'dist') -Force
$stage = New-Item -ItemType Directory -Path (Join-Path $distribution.FullName $name)
$manifestFiles = @()
foreach ($relative in $files | Sort-Object -Unique) {
    $source = Join-Path $workspace $relative
    $destination = Join-Path $stage.FullName $relative
    New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
    Copy-Item -LiteralPath $source -Destination $destination
    $hash = (Get-FileHash -LiteralPath $source).Hash
    if ((Get-FileHash -LiteralPath $destination).Hash -ne $hash) { throw "Package copy failed: $relative" }
    $manifestFiles += [ordered]@{ Path = $relative; SHA256 = $hash; Length = (Get-Item -LiteralPath $source).Length }
}
$manifest = [ordered]@{
    Schema = 1
    Kind = 'Private incomplete development snapshot'
    CreatedUtc = [DateTime]::UtcNow.ToString('o')
    SptVersion = '4.1.6'
    EftBuild = '0.16.9.5.40743'
    RedeployVersion = '1.1.2'
    VerificationRecord = 'MODLOG.md'
    PlayerGuide = 'PLAYTEST.md'
    Files = $manifestFiles
}
$manifestPath = Join-Path $stage.FullName 'manifest.json'
$manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifestPath -Encoding UTF8
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zipPath = Join-Path $distribution.FullName ($name + '.zip')
[IO.Compression.ZipFile]::CreateFromDirectory($stage.FullName, $zipPath, [IO.Compression.CompressionLevel]::Optimal, $false)
$zip = [IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    if ($zip.Entries.Count -ne $manifestFiles.Count + 1 -or @($zip.Entries.FullName | Sort-Object -Unique).Count -ne $zip.Entries.Count) {
        throw 'The archive has missing, duplicate or unexpected entries.'
    }
    foreach ($entry in $manifestFiles) {
        $stored = $zip.GetEntry($entry.Path)
        if ($null -eq $stored -or $stored.Length -ne $entry.Length) { throw "Archive entry missing or truncated: $($entry.Path)" }
        $stream = $stored.Open()
        try { $hash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash } finally { $stream.Dispose() }
        if ($hash -ne $entry.SHA256) { throw "Archive checksum mismatch: $($entry.Path)" }
    }
    $stream = $zip.GetEntry('manifest.json').Open()
    try { $hash = (Get-FileHash -InputStream $stream).Hash } finally { $stream.Dispose() }
    if ($hash -ne (Get-FileHash -LiteralPath $manifestPath).Hash) { throw 'Archive manifest verification failed.' }
} finally { $zip.Dispose() }
$archiveHash = (Get-FileHash -LiteralPath $zipPath).Hash
[IO.File]::WriteAllText($zipPath + '.sha256', $archiveHash + '  ' + (Split-Path -Leaf $zipPath) + [Environment]::NewLine)
Set-Content -LiteralPath (Join-Path $distribution.FullName 'latest-development-package.txt') -Value $zipPath
Write-Output "Verified private development archive: $zipPath"
Write-Output "Payload files: $($manifestFiles.Count); SHA256: $archiveHash"
