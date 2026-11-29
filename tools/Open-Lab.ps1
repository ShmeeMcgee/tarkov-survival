[CmdletBinding()]
param([string] $LabRoot = 'G:\SPT-Survival-Lab')

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$lab = (Resolve-Path -LiteralPath $LabRoot).Path
$runtime = Join-Path $lab 'SPT_Runtime'
$launcher = Join-Path $runtime 'SPT.Launcher.exe'
$serverExe = Join-Path $runtime 'SPT.Server.exe'
if (!(Test-Path -LiteralPath $launcher -PathType Leaf) -or !(Test-Path -LiteralPath $serverExe -PathType Leaf)) {
    throw 'The lab installer has not finished.'
}
$http = Get-Content -LiteralPath (Join-Path $runtime 'SPT_Data/configs/http.json') -Raw | ConvertFrom-Json
$listeners = @(Get-NetTCPConnection -LocalPort $http.port -State Listen -ErrorAction SilentlyContinue)
if ($listeners.Count -gt 0) {
    $owners = @($listeners.OwningProcess | Select-Object -Unique | ForEach-Object {
        Get-Process -Id $_ -ErrorAction Stop
    })
    if ($owners.Count -ne 1 -or $owners[0].Path -ne $serverExe) {
        throw "Port $($http.port) is occupied by another process. The lab server was not started."
    }
    if (!(Get-Process -Name SPT.Launcher -ErrorAction SilentlyContinue | Where-Object Path -eq $launcher)) {
        Start-Process -FilePath $launcher -WorkingDirectory $runtime
    }
    Write-Output "Reusing the running SPT lab server (PID $($owners[0].Id))."
    return
}
$logDir = New-Item -ItemType Directory -Force -Path (Join-Path $root '.local/lab-logs')
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$stdout = Join-Path $logDir.FullName "server-$stamp.log"
$stderr = Join-Path $logDir.FullName "server-$stamp-errors.log"
$server = Start-Process -FilePath $serverExe -WorkingDirectory $runtime -WindowStyle Hidden -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
$deadline = [DateTime]::UtcNow.AddSeconds(30)
do {
    if ($server.HasExited) { throw "SPT server exited. See $stdout and $stderr." }
    $output = Get-Content -LiteralPath $stdout -Raw
    if ($output -match 'Failed to start the web server') { throw "SPT could not bind its port. See $stdout." }
    if ($output -match 'Server has started') {
        Start-Process -FilePath $launcher -WorkingDirectory $runtime
        Write-Output "Started the SPT lab server (PID $($server.Id)) and opened the official offline launcher."
        return
    }
    Start-Sleep -Milliseconds 400
} while ([DateTime]::UtcNow -lt $deadline)
throw "SPT server startup exceeded 30 seconds. See $stdout and $stderr."
