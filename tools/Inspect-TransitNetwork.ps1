[CmdletBinding()]
param([Parameter(Mandatory)] [string] $LabRoot, [string] $OutputPath, [Nullable[int]] $PlayerLevel)
$ErrorActionPreference = 'Stop'
$database = Join-Path (Resolve-Path -LiteralPath $LabRoot).Path 'SPT_Runtime/SPT_Data/database/locations'
$maps = @{}
foreach ($directory in Get-ChildItem -LiteralPath $database -Directory) {
    $file = Join-Path $directory.FullName 'base.json'
    if (!(Test-Path -LiteralPath $file)) { continue }
    $map = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
    if ($map.Id) { $maps[$map.Id] = $map }
}
$playable = @($maps.Values | Where-Object { $_.Scene.path -and @($_.SpawnPointParams).Count -gt 0 -and $_.Id -notin @('hideout','develop') })
if ($null -ne $PlayerLevel -and $PlayerLevel -lt 1) { throw 'Use a positive player level or omit level filtering.' }
function In-LevelRange($Map) {
    if ($null -eq $PlayerLevel) { return $true }
    return $PlayerLevel -ge $Map.RequiredPlayerLevelMin -and
        ($Map.RequiredPlayerLevelMax -le 0 -or $PlayerLevel -le $Map.RequiredPlayerLevelMax)
}
$eligible = @($playable | Where-Object { $_.Enabled -and (In-LevelRange $_) })
$reachable = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$predecessors = @{}
$queue = [Collections.Generic.Queue[string]]::new()
$queue.Enqueue('Woods')
while ($queue.Count -gt 0) {
    $id = $queue.Dequeue()
    if ($id -notin $eligible.Id -or !$reachable.Add($id)) { continue }
    foreach ($edge in @($maps[$id].transits)) {
        if ($edge.active -and $edge.location -in $eligible.Id -and $edge.target -eq $maps[$edge.location]._Id) {
            if (!$reachable.Contains($edge.location) -and !$predecessors.ContainsKey($edge.location)) { $predecessors[$edge.location] = $id }
            $queue.Enqueue($edge.location)
        }
    }
}
function Route-To([string] $Id) {
    if (!$reachable.Contains($Id)) { return @() }
    $route = [Collections.Generic.List[string]]::new()
    $route.Add($Id)
    while ($Id -ne 'Woods') { $Id = $predecessors[$Id]; $route.Add($Id) }
    $route.Reverse(); return $route.ToArray()
}
$report = [ordered]@{
    Source = 'Installed active/enabled/level graph and target identities only; keys are listed, not assumed owned. No client scene or arrival verification.'
    PlayerLevel = $PlayerLevel
    Maps = @($playable | Sort-Object Id | ForEach-Object {
        [ordered]@{ Id=$_.Id; Enabled=$_.Enabled; Scene=$_.Scene.path; SpawnCount=@($_.SpawnPointParams).Count;
            RequiredLevelMin=$_.RequiredPlayerLevelMin; RequiredLevelMax=$_.RequiredPlayerLevelMax;
            WithinLevelRange=$(if ($null -eq $PlayerLevel) { $null } else { In-LevelRange $_ });
            RequiredKeys=@($_.AccessKeys); ReachableFromWoods=$reachable.Contains($_.Id);
            RouteFromWoods=@(Route-To $_.Id);
            ActiveDestinations=@($_.transits | Where-Object active | ForEach-Object location) }
    })
    MissingScenes = @($maps.Values | Where-Object { !$_.Scene.path -and $_.Id -notin @('hideout','develop') } | Sort-Object Id | ForEach-Object Id)
    InvalidActiveTargets = @(foreach ($map in $playable) { foreach ($edge in @($map.transits | Where-Object active)) {
        if (!$maps.ContainsKey($edge.location) -or $edge.target -ne $maps[$edge.location]._Id) {
            [ordered]@{Source=$map.Id;Destination=$edge.location;Target=$edge.target}
        }
    } })
}
$json = $report | ConvertTo-Json -Depth 8
if ($OutputPath) { [IO.File]::WriteAllText([IO.Path]::GetFullPath($OutputPath), $json) }
$json
