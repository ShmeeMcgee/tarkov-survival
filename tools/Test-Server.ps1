[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $SptRuntime,
    [string] $Dotnet = 'dotnet'
)

$ErrorActionPreference = 'Stop'
$runtime = (Resolve-Path -LiteralPath $SptRuntime).Path
$workspaceRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$stagedRuntime = (Resolve-Path (Join-Path $workspaceRoot '.local/spt-4.1.6-reference/SPT_Runtime')).Path
if ($runtime -ne $stagedRuntime) { throw 'This test creates disposable profiles. Use the extracted reference runtime.' }
$dotnetExe = (Get-Command $Dotnet).Source
$testRun = New-Item -ItemType Directory -Path (Join-Path $workspaceRoot ('.local/server-test-' + [guid]::NewGuid().ToString('N')))
$stdout = Join-Path $testRun.FullName 'stdout.txt'
$stderr = Join-Path $testRun.FullName 'stderr.txt'
$httpConfig = Join-Path $runtime 'SPT_Data/configs/http.json'
$portFinder = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$portFinder.Start()
try { $port = $portFinder.LocalEndpoint.Port } finally { $portFinder.Stop() }
$start = [Diagnostics.ProcessStartInfo]::new($dotnetExe, 'SPT.Server.dll')
$start.WorkingDirectory = $runtime
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.RedirectStandardInput = $true
$start.RedirectStandardOutput = $true
$start.RedirectStandardError = $true
$server = $null

function Invoke-Spt([string] $route, [hashtable] $body, [string] $session) {
    $responsePath = Join-Path $testRun.FullName 'response.bin'
    $arguments = @('--fail-with-body','--silent','--show-error','--max-time','7','--noproxy','*',
        '--cacert', (Join-Path $runtime 'user/certs/server.crt'), '--output', $responsePath)
    if ($null -ne $body) {
        $requestPath = Join-Path $testRun.FullName 'request.bin'
        $output = [IO.File]::Create($requestPath)
        $encoder = [IO.Compression.ZLibStream]::new($output, [IO.Compression.CompressionLevel]::Fastest)
        $bodyBytes = [Text.Encoding]::UTF8.GetBytes(($body | ConvertTo-Json -Compress))
        try { $encoder.Write($bodyBytes, 0, $bodyBytes.Length) } finally { $encoder.Dispose() }
        $arguments += @('--header','Content-Type: application/json','--data-binary',"@$requestPath")
    }
    if ($session) {
        $arguments += @('--cookie', "PHPSESSID=$session", '--compressed')
    }
    $arguments += "https://127.0.0.1:${port}$route"
    & curl.exe @arguments
    if ($LASTEXITCODE -ne 0) { throw "SPT request failed for $route ($LASTEXITCODE)." }
    $response = [IO.File]::ReadAllBytes($responsePath)
    if ($response.Length -gt 2 -and $response[0] -eq 0x78) {
        $bytes = [IO.MemoryStream]::new($response)
        $zlib = [IO.Compression.ZLibStream]::new($bytes, [IO.Compression.CompressionMode]::Decompress)
        $reader = [IO.StreamReader]::new($zlib)
        try { $json = $reader.ReadToEnd() } finally { $reader.Dispose() }
    } else {
        $json = [Text.Encoding]::UTF8.GetString($response)
    }
    return $json | ConvertFrom-Json -AsHashtable
}

$configLock = [IO.File]::Open((Join-Path $runtime '.survival-server-test.lock'), 'OpenOrCreate', 'Write', 'None')
$originalConfig = $null
try {
    $originalConfig = [IO.File]::ReadAllBytes($httpConfig)
    $http = [Text.Encoding]::UTF8.GetString($originalConfig) | ConvertFrom-Json -AsHashtable
    $http.ip = '127.0.0.1'
    $http.backendIp = '127.0.0.1'
    $http.port = $port
    $http.backendPort = $port
    [IO.File]::WriteAllText($httpConfig, ($http | ConvertTo-Json -Depth 20))
    $server = [Diagnostics.Process]::Start($start)
    $stdoutTask = $server.StandardOutput.ReadToEndAsync()
    $stderrTask = $server.StandardError.ReadToEndAsync()

    $timeout = [DateTime]::UtcNow.AddSeconds(30)
    $listening = $false
    do {
        if ($server.HasExited) { throw "Server exited before startup. See $stdout and $stderr." }
        $listening = $null -ne (Get-NetTCPConnection -LocalPort $port -OwningProcess $server.Id -State Listen -ErrorAction SilentlyContinue)
        if (!$listening) {
            Start-Sleep -Milliseconds 350
        }
    } while (!$listening -and [DateTime]::UtcNow -lt $timeout)
    if (!$listening) { throw "SPT startup timed out. See $stdout and $stderr." }

    $types = Invoke-Spt '/launcher/v2/types'
    if (!$types.Response.Contains('Tarkov Survival') -or !$types.Response.Contains('SPT Zero to hero')) {
        throw "Expected both the survival and stock profiles in the launcher response."
    }
    Write-Output 'PASS: SPT 4.1.6 loads the mod and advertises a separate Tarkov Survival profile.'

    $fixtures = @(
        @{ Side = 'Bear'; Head = '6574aa9a1b144de18c0fba45'; Voice = '5fc50bddb4965a7a2f48c5af' },
        @{ Side = 'Usec'; Head = '60a6aa8fd559ae040d0d951f'; Voice = '5fc1223595572123ae7384a3' }
    )
    foreach ($fixture in $fixtures) {
        $username = 'surv' + [guid]::NewGuid().ToString('N').Substring(0, 8)
        $registration = Invoke-Spt '/launcher/v2/register' @{username = $username; edition = 'Tarkov Survival'}
        $account = $registration.Profiles | Where-Object username -eq $username | Select-Object -First 1
        if (!$registration.Response -or !$account.profileId) { throw "Launcher registration failed for the $($fixture.Side) fixture." }

        $created = Invoke-Spt '/client/game/profile/create' @{
            side = $fixture.Side
            nickname = $username
            headId = $fixture.Head
            voiceId = $fixture.Voice
        } $account.profileId
        if ($null -eq $created -or $created.err -ne 0) { throw "Profile creation failed for $($fixture.Side)." }

        $profilePath = Join-Path $runtime "user/profiles/$($account.profileId).json"
        $profile = Get-Content -LiteralPath $profilePath -Raw | ConvertFrom-Json -AsHashtable
        $inventory = $profile.characters.pmc.Inventory
        $roots = @($inventory.equipment, $inventory.stash, $inventory.sortingTable,
                   $inventory.questRaidItems, $inventory.questStashItems, $inventory.hideoutCustomizationStashId)
        $equipment = @($inventory.items | Where-Object { $_.parentId -eq $inventory.equipment })
        $remaining = @($inventory.items | Where-Object { $_._id -notin $roots -and $_._id -ne $equipment[0]._id })
        if ($profile.characters.pmc.Info.Side -ne $fixture.Side -or $equipment.Count -ne 1 -or
            $equipment[0].slotId -ne 'Pockets' -or $remaining.Count -ne 0) {
            throw "$($fixture.Side) did not start with only empty intrinsic pockets."
        }
        Write-Output "PASS: $($fixture.Side) profile creation persisted empty pockets, no gear, and an empty stash."
    }
} finally {
    try {
        if ($server) {
            if (!$server.HasExited) {
                $server.StandardInput.Close()
                if (!$server.WaitForExit(5000)) { Stop-Process -Id $server.Id }
            }
            $stdoutTask.GetAwaiter().GetResult() | Set-Content -LiteralPath $stdout
            $stderrTask.GetAwaiter().GetResult() | Set-Content -LiteralPath $stderr
            $server.Dispose()
        }
    } finally {
        try {
            if ($null -ne $originalConfig) {
                [IO.File]::WriteAllBytes($httpConfig, $originalConfig)
            }
        } finally {
            $configLock.Dispose()
        }
    }
}
