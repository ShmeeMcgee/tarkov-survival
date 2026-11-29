[CmdletBinding()]
param([Parameter(Mandatory)][string]$LabRoot,[string]$QuestDirectory)
$ErrorActionPreference='Stop'
$workspace=Split-Path -Parent $PSScriptRoot
$runtime=Join-Path (Resolve-Path -LiteralPath $LabRoot).Path 'SPT_Runtime'
if([Reflection.AssemblyName]::GetAssemblyName((Join-Path $runtime 'SPTarkov.Server.Core.dll')).Version -ne [version]'4.1.6.0'){throw 'Pinned SPT4.1.6 required.'}
$database=Join-Path $runtime 'SPT_Data/database'
$items=Get-Content (Join-Path $database 'templates/items.json') -Raw|ConvertFrom-Json -AsHashtable
$handbook=Get-Content (Join-Path $database 'templates/handbook.json') -Raw|ConvertFrom-Json
$prices=@{};foreach($item in $handbook.Items){$prices[$item.Id]=[double]$item.Price}
$globals=Get-Content (Join-Path $database 'globals.json') -Raw|ConvertFrom-Json -AsHashtable
$plan=Get-Content (Join-Path $workspace 'config/quest-campaign-plan.json') -Raw|ConvertFrom-Json
if(($plan.traders|Measure-Object quests -Sum).Sum -ne $plan.targetOriginalQuests -or $plan.traders.Count -ne 9){throw 'Campaign allocation mismatch.'}
$knownMaps=@{};foreach($location in Get-ChildItem (Join-Path $database 'locations') -Directory){
 $base=Join-Path $location.FullName 'base.json';if(Test-Path $base){$map=Get-Content $base -Raw|ConvertFrom-Json;if($map.Id){$knownMaps[$map.Id]=($map.Enabled -eq $true)}}
}
if(!$QuestDirectory){$QuestDirectory=Join-Path $workspace 'config/quests'}
$reports=@();$ids=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach($file in Get-ChildItem -LiteralPath $QuestDirectory -File -Filter '*.json'){
 $line=Get-Content -LiteralPath $file.FullName -Raw|ConvertFrom-Json
 $traderPlan=@($plan.traders|Where-Object id -eq $line.traderId)
 if($traderPlan.Count -ne 1 -or $line.quests.Count -ne $traderPlan[0].quests){throw "Wrong trader or line length: $($file.Name)"}
 $trader=Get-Content (Join-Path $database "traders/$($line.traderId)/base.json") -Raw|ConvertFrom-Json
 if($line.rewards.cashBaseRubles -le 0 -or $line.rewards.cashStepRubles -lt 0 -or
    $line.rewards.minimumHandInValueMultiplier -lt 2 -or $line.rewards.reputationPerQuest -le 0 -or
    $line.rewards.experienceBase -lt 0 -or $line.rewards.experienceStep -lt 0){throw 'Invalid cash-heavy reward curve.'}
 $dependencies=@{}
 foreach($group in $line.unlockGroups){foreach($id in $group.quests){
  if($id -notin $line.quests.id -or $dependencies.ContainsKey($id) -or @($group.after|Where-Object {$_ -notin $line.quests.id}).Count -gt 0){throw 'Unknown/duplicate quest or retired prerequisite.'}
  $dependencies[$id]=@($group.after)
 }}
 if($dependencies.Count -ne $line.quests.Count){throw 'Every quest must belong to one unlock group.'}
 $resolved=[Collections.Generic.HashSet[string]]::new()
 while($resolved.Count -lt $dependencies.Count){
  $ready=@($dependencies.Keys|Where-Object {!$resolved.Contains($_) -and @($dependencies[$_]|Where-Object {!$resolved.Contains($_)}).Count -eq 0})
  if($ready.Count -eq 0){throw 'Circular or unreachable quest progression.'}
  foreach($id in $ready){[void]$resolved.Add($id)}
 }
 $required=[double](($trader.loyaltyLevels|Measure-Object minStanding -Maximum).Maximum)
 $rep=[math]::Round($line.quests.Count*[double]$line.rewards.reputationPerQuest,4)
 if($rep -lt $required){throw "Insufficient total trader reputation: $($file.Name)"}
 $cash=0L;$bridgeTypes=[Collections.Generic.HashSet[string]]::new();$index=0
 foreach($quest in $line.quests){
  if($quest.id -notmatch '^[a-z0-9]+(?:-[a-z0-9]+)*$' -or !$ids.Add("$($line.traderId):$($quest.id)") -or
     [string]::IsNullOrWhiteSpace($quest.title) -or [string]::IsNullOrWhiteSpace($quest.brief) -or [string]::IsNullOrWhiteSpace($quest.finish) -or $quest.objectives.Count -lt 1){throw 'Invalid or duplicate authored quest.'}
  $handInCost=0.0
  foreach($objective in $quest.objectives){
   if($objective.type -ne 'own_base' -and ($null -eq $objective.count -or [double]$objective.count -ne [math]::Truncate([double]$objective.count))){throw 'Objective count must be an integer.'}
   if($objective.map -and (!$knownMaps.ContainsKey($objective.map) -or !$knownMaps[$objective.map])){throw "Unavailable objective map: $($objective.map)"}
   switch($objective.type){
    'handover' {if(!$items.ContainsKey($objective.template) -or !$prices.ContainsKey($objective.template) -or $objective.count -lt 1 -or $objective.count -gt 10){throw 'Invalid hand-in target/count.'};$handInCost += $prices[$objective.template]*$objective.count}
    'scav_kills' {if(!$objective.map -or $objective.count -lt 1 -or $objective.count -gt 10){throw 'Excessive or invalid ordinary-scav target.'}}
    'visit_map' {if(!$objective.map -or $objective.count -ne 1){throw 'Visit objective requires one active destination map.'};[void]$bridgeTypes.Add('visit_map')}
    'build_place' {if($objective.map -notin @('Woods','Shoreline','Lighthouse') -or $objective.kind -notin @('foundation','floor','wall','doorway','door','roof','ramp','storage','bedroll') -or $objective.count -lt 1 -or $objective.count -gt 6){throw 'Invalid/forbidden construction objective.'};[void]$bridgeTypes.Add('build_place')}
    'own_base' {if(!$objective.maps -or @($objective.maps|Where-Object {$_ -notin @('Woods','Shoreline','Lighthouse')}).Count -gt 0 -or !$objective.requiredKinds -or @($objective.requiredKinds|Where-Object {$_ -notin @('foundation','floor','wall','doorway','door','roof','ramp','storage','bedroll')}).Count -gt 0){throw 'Invalid base-network objective.'};[void]$bridgeTypes.Add('own_base')}
    default {throw "Unsupported draft objective type: $($objective.type)"}
   }
  }
  $baseline=[double]$line.rewards.cashBaseRubles+$index*[double]$line.rewards.cashStepRubles
  $cash += [long][math]::Ceiling([math]::Max($baseline,$handInCost*[double]$line.rewards.minimumHandInValueMultiplier))
  $index++
 }
 foreach($reward in $line.equipmentMilestones){
  if($reward.quest -notin $line.quests.id -or !$items.ContainsKey($reward.template) -or $reward.quantity -lt 1 -or [double]$reward.quantity -ne [math]::Truncate([double]$reward.quantity)){throw 'Invalid equipment milestone.'}
  if($reward.nativePreset){$preset=$globals.ItemPresets[$reward.nativePreset];if(!$preset -or $preset._items[0]._tpl -ne $reward.template){throw 'Reward preset unavailable or wrong weapon.'}}
  if($null -ne $reward.conditionFraction -and ($reward.conditionFraction -lt .5 -or $reward.conditionFraction -gt 1)){throw 'Invalid equipment condition.'}
 }
 $reports+=[pscustomobject]@{Trader=$traderPlan[0].name;AuthoredDrafts=$line.quests.Count;ReputationTotal=$rep;NativeRequiredReputation=$required;MinimumCashTotal=$cash;CustomBridgesNeeded=@($bridgeTypes);Status='Content/native-reference audit only; not loaded or gameplay verified'}
}
if(($reports|Measure-Object AuthoredDrafts -Sum).Sum -ne $plan.authoredDrafts){throw 'Authored content count differs from campaign progress manifest.'}
$reports|ConvertTo-Json -Depth 4
Write-Output 'PASS: authored content references, approachable count bounds, active map/build restrictions, native presets, reputation coverage and cash-value floor. Native export/progression/rewards still need implementation and gameplay tests.'
