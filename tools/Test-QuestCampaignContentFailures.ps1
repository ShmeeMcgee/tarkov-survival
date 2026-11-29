[CmdletBinding()]
param([Parameter(Mandatory)][string]$LabRoot)
$ErrorActionPreference='Stop'
$workspace=Split-Path -Parent $PSScriptRoot
$source=Get-Content (Join-Path $workspace 'config/quests/therapist.json') -Raw
$fixture=New-Item -ItemType Directory -Path (Join-Path $workspace ('.local/quest-content-negative-'+[guid]::NewGuid().ToString('N')))
$file=Join-Path $fixture.FullName 'therapist.json'
foreach($other in Get-ChildItem (Join-Path $workspace 'config/quests') -File -Filter '*.json'){
 Copy-Item -LiteralPath $other.FullName -Destination (Join-Path $fixture.FullName $other.Name)
}
# Prove the complete unmodified fixture is accepted before testing rejection.
& (Join-Path $PSScriptRoot 'Test-QuestCampaignContent.ps1') -LabRoot $LabRoot -QuestDirectory $fixture.FullName|Out-Null
$cases=@(
 @{Name='cycle';Mutate={param($line)$line.unlockGroups[0].after=@('a-place-to-recover')}},
 @{Name='unknown prerequisite';Mutate={param($line)$line.unlockGroups[0].after=@('retired-vanilla-quest')}},
 @{Name='insufficient reputation';Mutate={param($line)$line.rewards.reputationPerQuest=.001}},
 @{Name='forbidden building map';Mutate={param($line)($line.quests|Where-Object id -eq 'dry-ground').objectives[0].map='laboratory'}},
 @{Name='missing hand-in item';Mutate={param($line)$line.quests[0].objectives[0].template='missing-item'}},
 @{Name='negative cash';Mutate={param($line)$line.rewards.cashBaseRubles=-1}},
 @{Name='missing visit map';Mutate={param($line)($line.quests.objectives|Where-Object type -eq 'visit_map'|Select-Object -First 1).map=$null}},
 @{Name='unknown base kind';Mutate={param($line)($line.quests.objectives|Where-Object type -eq 'own_base'|Select-Object -First 1).requiredKinds=@('unbuildable-kind')}},
 @{Name='fractional objective';Mutate={param($line)$line.quests[0].objectives[0].count=1.5}},
 @{Name='missing combat map';Mutate={param($line)($line.quests.objectives|Where-Object type -eq 'scav_kills'|Select-Object -First 1).map=$null}}
)
foreach($case in $cases){
 $line=$source|ConvertFrom-Json
 & $case.Mutate $line
 [IO.File]::WriteAllText($file,($line|ConvertTo-Json -Depth 25))
 $refused=$false
 try{& (Join-Path $PSScriptRoot 'Test-QuestCampaignContent.ps1') -LabRoot $LabRoot -QuestDirectory $fixture.FullName|Out-Null}
 catch{$refused=$true}
 if(!$refused){throw "Invalid content accepted: $($case.Name)"}
}
Write-Output 'PASS: quest content audit refuses cycles, missing prerequisites/items, insufficient trader rep, forbidden building maps and invalid cash curves. Synthetic content fixtures only; game files unchanged.'
