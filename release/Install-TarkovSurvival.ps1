<#
Tarkov Survival installer.

Right-click this file > "Run with PowerShell", or from PowerShell:
    .\Install-TarkovSurvival.ps1 -SptFolder "D:\SPT"

It installs into a SEPARATE SPT 4.1.6 folder (never your live Escape from Tarkov install), backs up your profiles
and any earlier Tarkov Survival files first, copies the mod, verifies every file against manifest.json, and keeps
config files you already have (add -ReplaceConfigs to overwrite them with the defaults).
#>
[CmdletBinding()]
param(
    [string] $SptFolder,
    [switch] $ReplaceConfigs
)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
if (!$here) { $here = Split-Path -Parent $MyInvocation.MyCommand.Path }

function Fail([string] $msg) { Write-Host ''; Write-Host "STOPPED: $msg" -ForegroundColor Red; Write-Host ''; if (!$PSBoundParameters.Count -and $Host.Name -eq 'ConsoleHost') { Read-Host 'Press Enter to close' | Out-Null }; exit 1 }

# ---- where is SPT? ---------------------------------------------------------------------------------------
if (!$SptFolder) {
    # If this ZIP was extracted straight into the SPT folder, the game is one level up (or right here).
    foreach ($cand in @($here, (Split-Path $here -Parent))) {
        if ($cand -and (Test-Path (Join-Path $cand 'EscapeFromTarkov.exe')) -and (Test-Path (Join-Path $cand 'SPT_Runtime\SPT.Server.exe'))) { $SptFolder = $cand; break }
    }
}
if (!$SptFolder) {
    Write-Host 'Tarkov Survival installer' -ForegroundColor Green
    Write-Host 'Enter the folder of your SEPARATE SPT 4.1.6 install (the one with EscapeFromTarkov.exe and SPT_Runtime).'
    $SptFolder = Read-Host 'SPT folder'
}
$SptFolder = $SptFolder.Trim('"').TrimEnd('\')
if (!(Test-Path (Join-Path $SptFolder 'EscapeFromTarkov.exe'))) { Fail "No EscapeFromTarkov.exe in $SptFolder" }
if (!(Test-Path (Join-Path $SptFolder 'SPT_Runtime\SPT.Server.exe'))) { Fail "$SptFolder is not an SPT 4.x install (no SPT_Runtime\SPT.Server.exe). Never install into the live game." }
if (Test-Path (Join-Path $SptFolder 'BattlEye')) { Fail 'This looks like the live game folder (BattlEye present). Install SPT separately first.' }

# ---- versions -----------------------------------------------------------------------------------------------
$core = Join-Path $SptFolder 'SPT_Runtime\SPTarkov.Server.Core.dll'
$sptVersion = if (Test-Path $core) { [Reflection.AssemblyName]::GetAssemblyName($core).Version } else { $null }
if ($sptVersion -ne [version]'4.1.6.0') { Fail "Tarkov Survival needs SPT 4.1.6 (found $sptVersion)." }
$eft = (Get-Item (Join-Path $SptFolder 'EscapeFromTarkov.exe')).VersionInfo.ProductVersion
if ($eft -notmatch '^0\.16\.9\.5-40743') { Fail "Tarkov Survival needs EFT client 0.16.9.5.40743 (found $eft)." }
if (!(Test-Path (Join-Path $SptFolder 'BepInEx\core\BepInEx.dll'))) { Fail 'BepInEx is missing; run the SPT launcher once first.' }

# ---- nothing running ----------------------------------------------------------------------------------------
$running = @(Get-Process EscapeFromTarkov, SPT.Server, SPT.Launcher -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($SptFolder, [StringComparison]::OrdinalIgnoreCase) })
if ($running.Count) { Fail ('Close these first: ' + (($running | ForEach-Object ProcessName | Sort-Object -Unique) -join ', ')) }

# ---- manifest -----------------------------------------------------------------------------------------------
$manifestPath = Join-Path $here 'manifest.json'
if (!(Test-Path $manifestPath)) { Fail 'manifest.json is missing; extract the whole ZIP first.' }
$manifest = Get-Content $manifestPath -Raw | ConvertFrom-Json
$payload = @($manifest.Files | Where-Object { $_.Path -like 'BepInEx/*' -or $_.Path -like 'SPT_Runtime/*' })
foreach ($f in $payload) {
    $src = Join-Path $here ($f.Path -replace '/', '\')
    if (!(Test-Path $src)) { Fail "Missing file in the extracted ZIP: $($f.Path)" }
    if ((Get-FileHash $src).Hash -ne $f.SHA256) { Fail "Damaged file in the extracted ZIP: $($f.Path). Download it again." }
}
Write-Host "Installing Tarkov Survival $($manifest.Version) into $SptFolder" -ForegroundColor Green

# ---- backup ----------------------------------------------------------------------------------------------------
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$backup = Join-Path $SptFolder "TarkovSurvival-backups\$stamp"
$toBackup = @()
$profiles = Join-Path $SptFolder 'SPT_Runtime\user\profiles'
if (Test-Path $profiles) { $toBackup += Get-ChildItem $profiles -File -Filter *.json }
foreach ($d in 'BepInEx\plugins\TarkovSurvival', 'BepInEx\config\TarkovSurvival', 'SPT_Runtime\user\mods\TarkovSurvival') {
    $p = Join-Path $SptFolder $d; if (Test-Path $p) { $toBackup += Get-ChildItem $p -File -Recurse }
}
foreach ($f in $payload) { $p = Join-Path $SptFolder ($f.Path -replace '/', '\'); if (Test-Path $p) { $toBackup += Get-Item $p } }
$toBackup = @($toBackup | Sort-Object FullName -Unique)
if ($toBackup.Count) {
    $hashes = @()
    foreach ($f in $toBackup) {
        $rel = $f.FullName.Substring($SptFolder.Length + 1)
        $dest = Join-Path $backup $rel
        New-Item -ItemType Directory -Path (Split-Path $dest -Parent) -Force | Out-Null
        Copy-Item -LiteralPath $f.FullName -Destination $dest
        $h = (Get-FileHash $dest).Hash
        if ($h -ne (Get-FileHash $f.FullName).Hash) { Fail "Backup copy failed for $rel; nothing was changed." }
        $hashes += "$h  $rel"
    }
    [IO.File]::WriteAllLines((Join-Path $backup 'hashes.txt'), $hashes)
    Write-Host "Backed up $($toBackup.Count) files to $backup"
}

# ---- copy ---------------------------------------------------------------------------------------------------------
$keepIfPresent = @('economy.json', 'balance.json', 'survival.json', 'com.maschine.Redeploy.cfg', 'quest-campaign.json', 'trader-builds.json')
$installed = 0; $kept = 0
foreach ($f in $payload) {
    $rel = $f.Path -replace '/', '\'
    $src = Join-Path $here $rel
    $dest = Join-Path $SptFolder $rel
    $leaf = Split-Path $rel -Leaf
    $isConfig = ($keepIfPresent -contains $leaf) -or ($leaf -like 'world-traders*.json')
    if ($isConfig -and !$ReplaceConfigs -and (Test-Path $dest)) { $kept++; continue }
    New-Item -ItemType Directory -Path (Split-Path $dest -Parent) -Force | Out-Null
    Copy-Item -LiteralPath $src -Destination $dest -Force
    if ((Get-FileHash $dest).Hash -ne $f.SHA256) { Fail "Install checksum failed for $rel. Restore from $backup." }
    $installed++
}
# files from earlier builds that must not stay
foreach ($old in 'BepInEx\plugins\TarkovSurvival\NativePurchaseFixture.dll') {
    $p = Join-Path $SptFolder $old; if (Test-Path $p) { Remove-Item $p -Recurse -Force; Write-Host "Removed old file: $old" }
}

Write-Host ''
# 0.9.1: the plugin ids changed (private.tarkov.survival.* -> com.shmees.tarkovsurvival.*), so BepInEx keeps the key
# bindings under new file names. Carry an older install's bindings across once.
foreach ($pair in @(@('private.tarkov.survival.autorespawn.cfg', 'com.shmees.tarkovsurvival.building.cfg'), @('private.tarkov.survival.storageprobe.cfg', 'com.shmees.tarkovsurvival.world.cfg'))) {
    $old = Join-Path $SptFolder "BepInEx\config\$($pair[0])"; $new = Join-Path $SptFolder "BepInEx\config\$($pair[1])"
    if ((Test-Path $old) -and !(Test-Path $new)) { Copy-Item $old $new; Write-Host "Carried your key bindings over to $($pair[1])" }
}
Write-Host "Done. $installed files installed, $kept existing config files kept." -ForegroundColor Green
Write-Host ''
Write-Host 'Next:'
Write-Host '  1. Start SPT_Runtime\SPT.Server.exe, then SPT.Launcher.exe.'
Write-Host '  2. Create a new profile with the edition  Tarkov Survival  and start the game.'
Write-Host '  3. Press  Start Survival  on the main menu. Controls / How to Play is on that screen.'
Write-Host ''
Write-Host 'Help and updates: https://shmees.dev/tarkov-survival.html   Discord: https://discord.gg/yPWMqtwACm'
if (!$PSBoundParameters.ContainsKey('SptFolder') -and $Host.Name -eq 'ConsoleHost') { Read-Host 'Press Enter to close' | Out-Null }
