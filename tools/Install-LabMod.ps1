[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)] [string] $LabRoot,
    [switch] $IncludeLifecycleProbe,
    [switch] $IncludeAutoRespawnPrototype,
    [switch] $IncludeNativeStorageProbe,
    [switch] $ClientOnly
)

$ErrorActionPreference = 'Stop'
$workspace = Split-Path -Parent $PSScriptRoot
$lab = (Resolve-Path -LiteralPath $LabRoot).Path
$runtime = Join-Path $lab 'SPT_Runtime'
$core = Join-Path $runtime 'SPTarkov.Server.Core.dll'
if ([Reflection.AssemblyName]::GetAssemblyName($core).Version -ne [version]'4.1.6.0') {
    throw 'The mod requires an isolated SPT 4.1.6 installation.'
}
$gameExe = Join-Path $lab 'EscapeFromTarkov.exe'
$serverExe = Join-Path $runtime 'SPT.Server.exe'
if ((Get-Process EscapeFromTarkov -ErrorAction SilentlyContinue | Where-Object Path -eq $gameExe) -and !$WhatIfPreference) {
    throw 'Close the isolated client before replacing its mod files.'
}
if (!$ClientOnly -and (Get-Process SPT.Server -ErrorAction SilentlyContinue | Where-Object Path -eq $serverExe) -and !$WhatIfPreference) {
    throw 'Close the isolated server for a full install, or use -ClientOnly to update the client plugins.'
}
if ($ClientOnly -and !$IncludeLifecycleProbe -and !$IncludeAutoRespawnPrototype -and !$IncludeNativeStorageProbe) {
    throw 'Select at least one built client plugin for -ClientOnly.'
}
$dll = Join-Path $workspace 'bin/package/SPT_Runtime/user/mods/TarkovSurvival/TarkovSurvival.Server.dll'
if (!$ClientOnly -and !(Test-Path -LiteralPath $dll -PathType Leaf)) { throw 'Build the server mod before installing.' }
$probe = Join-Path $workspace 'bin/probe/BepInEx/plugins/TarkovSurvival/TarkovSurvival.LifecycleProbe.dll'
if ($IncludeLifecycleProbe -and !(Test-Path -LiteralPath $probe -PathType Leaf)) { throw 'Build the diagnostic probe before installing.' }
$autoRespawn = Join-Path $workspace 'bin/prototype/BepInEx/plugins/TarkovSurvival/TarkovSurvival.AutoRespawnPrototype.dll'
$clientCore = Join-Path (Split-Path -Parent $autoRespawn) 'TarkovSurvival.Core.dll'
$nativeProbe = Join-Path (Split-Path -Parent $probe) 'TarkovSurvival.NativeStorageProbe.dll'
$nativeCore = Join-Path (Split-Path -Parent $nativeProbe) 'TarkovSurvival.Core.dll'
if ($IncludeNativeStorageProbe -and (!(Test-Path -LiteralPath $nativeProbe -PathType Leaf) -or
        !(Test-Path -LiteralPath $nativeCore -PathType Leaf))) { throw 'Build the native storage probe before installing.' }
$redeployArchive = Join-Path $workspace '.local/downloads/Redeploy-1.1.2.zip'
if ($IncludeAutoRespawnPrototype) {
    if (!(Test-Path -LiteralPath $autoRespawn -PathType Leaf) -or !(Test-Path -LiteralPath $clientCore -PathType Leaf)) { throw 'Build the automatic respawn prototype before installing.' }
    if ((Get-FileHash -LiteralPath $redeployArchive).Hash -ne 'E3A4A5111D36B58AEC61DED39311CE0D5255AB38B8EF8AFB885C0789D6A447D4') {
        throw 'Redeploy 1.1.2 did not match the published release hash.'
    }
    if ($ClientOnly) {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive = [IO.Compression.ZipFile]::OpenRead($redeployArchive)
        try {
            foreach ($driver in $archive.Entries) {
                $installedDriver = Join-Path $lab $driver.FullName
                $stream = $driver.Open()
                try { $expected = (Get-FileHash -InputStream $stream).Hash } finally { $stream.Dispose() }
                if (!(Test-Path -LiteralPath $installedDriver -PathType Leaf) -or
                    (Get-FileHash -LiteralPath $installedDriver).Hash -ne $expected) {
                    throw 'A client-only update of automatic respawn requires the installed Redeploy 1.1.2 set.'
                }
            }
        } finally {
            $archive.Dispose()
        }
    }
}

$action = if ($ClientOnly) { 'Back up profiles and update the selected client plugins' } else { 'Back up profiles and install the selected survival mods' }
if (!$PSCmdlet.ShouldProcess($lab, $action)) { return }

function Copy-VerifiedModFile([string] $Source, [string] $Directory) {
    $destination = Join-Path $Directory (Split-Path -Leaf $Source)
    Copy-Item -LiteralPath $Source -Destination $destination -Force
    if ((Get-FileHash -LiteralPath $Source).Hash -ne (Get-FileHash -LiteralPath $destination).Hash) {
        throw "Install checksum failed for $(Split-Path -Leaf $Source)."
    }
}

$profiles = Join-Path $runtime 'user/profiles'
if (Test-Path -LiteralPath $profiles -PathType Container) {
    $files = @(Get-ChildItem -LiteralPath $profiles -File -Filter '*.json')
    if ($files.Count -gt 0) {
        $backup = Join-Path $workspace ('.local/profile-backups/' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $backup -Force | Out-Null
        foreach ($file in $files) {
            $destination = Join-Path $backup $file.Name
            Copy-Item -LiteralPath $file.FullName -Destination $destination
            if ((Get-FileHash -LiteralPath $destination).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) {
                throw 'Profile backup verification failed. The mod was not copied.'
            }
        }
        Write-Output "Verified profile backup at $backup"
    } else {
        Write-Output 'No existing profile files in the lab.'
    }
}
if (!$ClientOnly) {
    $target = Join-Path $runtime 'user/mods/TarkovSurvival'
    New-Item -Path $target -ItemType Directory -Force | Out-Null
    Copy-VerifiedModFile $dll $target
    $economy = Join-Path (Split-Path -Parent $dll) 'economy.json'
    if ((Test-Path -LiteralPath $economy -PathType Leaf) -and !(Test-Path -LiteralPath (Join-Path $target 'economy.json'))) {
        Copy-VerifiedModFile $economy $target
    }
    $traders = Join-Path (Split-Path -Parent $dll) 'world-traders.json'
    if ((Test-Path -LiteralPath $traders -PathType Leaf) -and !(Test-Path -LiteralPath (Join-Path $target 'world-traders.json'))) {
        Copy-VerifiedModFile $traders $target
    }
    # Per-trader camp catalogs and the balance settings; like economy.json, an existing (possibly edited) copy is kept.
    foreach ($extra in @(Get-ChildItem -LiteralPath (Split-Path -Parent $dll) -Filter 'world-traders-*.json' -File) + @(Get-Item -LiteralPath (Join-Path (Split-Path -Parent $dll) 'balance.json') -ErrorAction SilentlyContinue)) {
        if ($extra -and !(Test-Path -LiteralPath (Join-Path $target $extra.Name))) { Copy-VerifiedModFile $extra.FullName $target }
    }
    $questSource = Join-Path (Split-Path -Parent $dll) 'quests-native'
    if (Test-Path -LiteralPath $questSource -PathType Container) {
        # Generated campaign content is always replaced; the local enable/QA-scope settings are preserved.
        $questTarget = Join-Path $target 'quests-native'
        New-Item -Path $questTarget -ItemType Directory -Force | Out-Null
        foreach ($name in 'survival-quests.json','survival-locales-en.json','survival-bridges.json') { Copy-VerifiedModFile (Join-Path $questSource $name) $questTarget }
        if (!(Test-Path -LiteralPath (Join-Path $questTarget 'quest-campaign.json'))) { Copy-VerifiedModFile (Join-Path $questSource 'quest-campaign.json') $questTarget }
    }
    Write-Output "Installed the empty-start mod at $target"
}
$plugins = Join-Path $lab 'BepInEx/plugins/TarkovSurvival'
if (Test-Path -LiteralPath $plugins -PathType Container) {
    $currentPlugins = @(Get-ChildItem -LiteralPath $plugins -Filter 'TarkovSurvival.*.dll' -File)
    if ($currentPlugins.Count -gt 0) {
        $pluginBackup = New-Item -ItemType Directory -Force -Path (Join-Path $workspace ('.local/client-plugin-backups/' + [guid]::NewGuid().ToString('N')))
        foreach ($plugin in $currentPlugins) {
            $previous = Join-Path $pluginBackup.FullName $plugin.Name
            Copy-Item -LiteralPath $plugin.FullName -Destination $previous
            if ((Get-FileHash -LiteralPath $previous).Hash -ne (Get-FileHash -LiteralPath $plugin.FullName).Hash) {
                throw 'Client plugin backup verification failed.'
            }
        }
        Write-Output "Verified client plugin backup at $($pluginBackup.FullName)"
    }
}
if ($IncludeLifecycleProbe) {
    $plugins = Join-Path $lab 'BepInEx/plugins/TarkovSurvival'
    New-Item -Path $plugins -ItemType Directory -Force | Out-Null
    Copy-VerifiedModFile $probe $plugins
    Write-Output "Installed the read-only lifecycle probe at $plugins"
}
if ($IncludeAutoRespawnPrototype) {
    if (!$ClientOnly) {
        Expand-Archive -LiteralPath $redeployArchive -DestinationPath $lab -Force
    }
    $plugins = Join-Path $lab 'BepInEx/plugins/TarkovSurvival'
    New-Item -Path $plugins -ItemType Directory -Force | Out-Null
    Copy-VerifiedModFile $autoRespawn $plugins
    Copy-VerifiedModFile $clientCore $plugins
    $configDir = Join-Path $lab 'BepInEx/config'
    New-Item -Path $configDir -ItemType Directory -Force | Out-Null
    $config = Join-Path $configDir 'com.maschine.Redeploy.cfg'
    if (!(Test-Path -LiteralPath $config)) {
        Copy-Item -LiteralPath (Join-Path $workspace 'config/com.maschine.Redeploy.cfg') -Destination $config
    }
    Write-Output 'Installed the Survival construction and automatic respawn prototype for Redeploy 1.1.2.'
}
if ($IncludeNativeStorageProbe) {
    $plugins = Join-Path $lab 'BepInEx/plugins/TarkovSurvival'
    New-Item -Path $plugins -ItemType Directory -Force | Out-Null
    Copy-VerifiedModFile $nativeCore $plugins
    Copy-VerifiedModFile $nativeProbe $plugins
    # Main-menu background and the custom trader characters (runtime files only; previews and the sheet stay in config).
    $background = Join-Path $workspace 'config/branding/menu-background.png'
    if (Test-Path -LiteralPath $background) { Copy-VerifiedModFile $background $plugins }
    $traderModels = Join-Path $workspace 'config/traders'
    if (Test-Path -LiteralPath $traderModels -PathType Container) {
        $traderTarget = Join-Path $plugins 'traders'
        New-Item -Path $traderTarget -ItemType Directory -Force | Out-Null
        foreach ($file in Get-ChildItem -LiteralPath $traderModels -File | Where-Object { $_.Name -notlike '*_preview.png' -and $_.Name -ne 'traders-sheet.png' }) { Copy-VerifiedModFile $file.FullName $traderTarget }
    }
    # Real trader looks converter (Dec 3, 2026): built into bin/trader-looks by tools/trader-looks/build_runtime.py.
    $looks = Join-Path $workspace 'bin/trader-looks'
    if (Test-Path -LiteralPath (Join-Path $looks 'python/python.exe')) {
        $looksTarget = Join-Path $plugins 'trader-looks'
        if (Test-Path -LiteralPath $looksTarget) { Remove-Item -LiteralPath $looksTarget -Recurse -Force }
        Copy-Item -LiteralPath $looks -Destination $looksTarget -Recurse
        Write-Output 'Installed the real trader looks converter.'
    }
    else { Write-Warning 'bin/trader-looks is missing (run tools/trader-looks/build_runtime.py); real trader looks will not convert.' }
    Write-Output 'Installed native storage, campaign saving and continuous-world client guards.'
}
if ($IncludeAutoRespawnPrototype -or $IncludeNativeStorageProbe) {
    $survivalConfig = Join-Path $lab 'BepInEx/config/TarkovSurvival'
    New-Item -Path $survivalConfig -ItemType Directory -Force | Out-Null
    if (!(Test-Path -LiteralPath (Join-Path $survivalConfig 'survival.json'))) {
        Copy-Item -LiteralPath (Join-Path $workspace 'config/survival.json') -Destination $survivalConfig
    }
}
