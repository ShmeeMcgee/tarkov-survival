[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $LabRoot,
    [Parameter(Mandatory)] [ValidatePattern('^[a-f0-9]{24}$')] [string] $QaProfileId
)
$ErrorActionPreference = 'Stop'
$lab = (Resolve-Path -LiteralPath $LabRoot).Path
if ((Get-Process EscapeFromTarkov -ErrorAction SilentlyContinue | Where-Object Path -eq (Join-Path $lab 'EscapeFromTarkov.exe'))) { throw 'Close the isolated client for the unchanged-profile audit.' }
if ([Reflection.AssemblyName]::GetAssemblyName((Join-Path $lab 'SPT_Runtime/SPTarkov.Server.Core.dll')).Version -ne [version]'4.1.6.0') { throw 'This test targets SPT 4.1.6.' }
$listeners = @(Get-NetTCPConnection -LocalPort 6969 -State Listen -ErrorAction Stop)
if ($listeners.Count -eq 0) { throw 'Start the isolated backend first.' }
foreach ($listener in $listeners) { if ((Get-Process -Id $listener.OwningProcess).Path -ne (Join-Path $lab 'SPT_Runtime/SPT.Server.exe')) { throw 'Port 6969 belongs to a different backend.' } }
$qaId = $QaProfileId
$profile = Get-Content -LiteralPath (Join-Path $lab "SPT_Runtime/user/profiles/$qaId.json") -Raw | ConvertFrom-Json
if ($profile.info.username -notlike 'SurvQa*' -or $profile.info.edition -ne 'Tarkov Survival') { throw 'Use an existing disposable SurvQa Survival profile. This tool never creates accounts.' }
$root = Split-Path -Parent $PSScriptRoot
$run = (New-Item -ItemType Directory -Path (Join-Path $root ('.local/trader-catalog-read-' + [guid]::NewGuid().ToString('N')))).FullName
$manifest = @(Get-ChildItem -LiteralPath (Join-Path $lab 'SPT_Runtime/user/profiles') -Filter '*.json' -File | ForEach-Object { @{Name=$_.Name;Hash=(Get-FileHash -LiteralPath $_.FullName).Hash} })
[IO.File]::WriteAllText((Join-Path $run 'profile-hashes-before.json'), ($manifest | ConvertTo-Json))
function Read-Catalog([string] $trader, [string] $name, [string] $session) {
    $requestPath = Join-Path $run ($name + '-request.bin')
    $responsePath = Join-Path $run ($name + '-response.bin')
    $stream = [IO.File]::Create($requestPath)
    $zlib = [IO.Compression.ZLibStream]::new($stream, [IO.Compression.CompressionLevel]::Fastest)
    try { $zlib.Write([Text.Encoding]::UTF8.GetBytes((@{TraderId=$trader} | ConvertTo-Json -Compress))) }
    finally { $zlib.Dispose() }
    $arguments = @('--fail-with-body','--silent','--show-error','--max-time','20','--noproxy','*',
        '--cacert',"$lab/SPT_Runtime/user/certs/server.crt",'--output',$responsePath,'--header','Content-Type: application/json',
        '--data-binary',"@$requestPath",'--cookie',"PHPSESSID=$session",'https://127.0.0.1:6969/survival/trader/catalog')
    & curl.exe @arguments
    if ($LASTEXITCODE -ne 0) { throw 'Read-only catalog request failed.' }
    $bytes = [IO.File]::ReadAllBytes($responsePath)
    if ($bytes.Length -gt 2 -and $bytes[0] -eq 0x78) {
        $input = [IO.MemoryStream]::new($bytes)
        $decoder = [IO.Compression.ZLibStream]::new($input, [IO.Compression.CompressionMode]::Decompress)
        $reader = [IO.StreamReader]::new($decoder)
        try { $payload = $reader.ReadToEnd() } finally { $reader.Dispose() }
    } else { $payload = [Text.Encoding]::UTF8.GetString($bytes) }
    [IO.File]::WriteAllText((Join-Path $run ($name + '.json')), $payload)
    return $payload | ConvertFrom-Json
}
$catalog = Read-Catalog '54cb57776803fa99248b456e' 'therapist' $qaId
if (!$catalog.Available -or $catalog.Catalog.Offers.Count -ne 2 -or $catalog.Catalog.RestockSeconds -ne 3600) { throw 'Catalog route did not return the tested policy.' }
if ($catalog.Catalog.PolicyId -cnotmatch '^[a-f0-9]{64}$') { throw 'Catalog did not return its effective quote-policy fingerprint.' }
$offerIds = [string[]]@($catalog.Catalog.Offers.Id)
[Array]::Sort($offerIds, [StringComparer]::Ordinal)
$canonicalOffers = @(foreach ($offerId in $offerIds) {
    $offer = $catalog.Catalog.Offers | Where-Object Id -CEQ $offerId
    [ordered]@{Id=$offer.Id;Template=$offer.Template;MaximumStock=$offer.MaximumStock;UnitPrice=$offer.UnitPrice}
})
$canonical = [ordered]@{Schema=1;TraderId=$catalog.Catalog.TraderId;CurrencyTemplate=$catalog.Catalog.CurrencyTemplate;RestockSeconds=$catalog.Catalog.RestockSeconds;Offers=$canonicalOffers}
$digest = [Security.Cryptography.SHA256]::Create()
try { $expectedPolicy = ([BitConverter]::ToString($digest.ComputeHash([Text.Encoding]::UTF8.GetBytes(($canonical | ConvertTo-Json -Depth 20 -Compress))))).Replace('-','').ToLowerInvariant() }
finally { $digest.Dispose() }
if ($catalog.Catalog.PolicyId -cne $expectedPolicy) { throw 'The returned price/stock policy does not match its fingerprint.' }
$again = Read-Catalog '54cb57776803fa99248b456e' 'therapist-repeat' $qaId
if (($catalog | ConvertTo-Json -Depth 20 -Compress) -cne ($again | ConvertTo-Json -Depth 20 -Compress)) { throw 'Repeated catalog changed.' }
$denied = Read-Catalog '54cb50c76803fa8b248b4571' 'unsupported-trader' $qaId
if ($denied.Available -or $null -ne $denied.Catalog) { throw 'Unsupported trader was exposed.' }
$missing = Read-Catalog '54cb57776803fa99248b456e' 'missing-profile' '000000000000000000000000'
if ($missing.Available -or $null -ne $missing.Catalog) { throw 'A missing profile received the Survival catalog.' }
$priorProfiles = @(Get-Content (Join-Path $run 'profile-hashes-before.json') -Raw | ConvertFrom-Json)
$currentNames = @(Get-ChildItem (Join-Path $lab 'SPT_Runtime/user/profiles') -Filter '*.json' -File | Select-Object -ExpandProperty Name)
if ($currentNames.Count -ne $priorProfiles.Count -or (Compare-Object ($priorProfiles.Name | Sort-Object) ($currentNames | Sort-Object))) { throw 'The profile set changed.' }
foreach ($prior in $priorProfiles) {
    if ((Get-FileHash (Join-Path $lab "SPT_Runtime/user/profiles/$($prior.Name)")).Hash -ne $prior.Hash) { throw 'A profile changed during the read-only test.' }
}
[IO.File]::WriteAllText((Join-Path $run 'pass.txt'), 'Read-only catalog: existing disposable Survival session, repeat result, unsupported trader and missing profile denial passed. Every pre-existing profile file retained its exact hash. No accounts created, stock replenished, inventory delivered, currency spent or human profile tested.')
'PASS: installed catalog route, repeated reads, unavailable trader/profile denial; all pre-existing profile files unchanged.'
$catalog.Catalog.Offers | Select-Object Id, MaximumStock, UnitPrice | ConvertTo-Json -Compress
