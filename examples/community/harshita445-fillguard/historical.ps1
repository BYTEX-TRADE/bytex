param([string]$Dotnet='dotnet', [string]$ArchiveDirectory='', [string[]]$Months=@('2024-03','2024-06','2024-11'), [switch]$FullMonth, [switch]$PairsOnly, [switch]$StressWicks, [switch]$SkipBuild)
$ErrorActionPreference='Stop'
$source=$PSScriptRoot
$Repo=(Resolve-Path (Join-Path $source '../../..')).Path
$cli=Join-Path $Repo 'src/Bytex.Cli/bin/Debug/net10.0/bytex.dll'
$plugin=Join-Path $source 'bin/Debug/net10.0/FillGuard.dll'
$instrument=Join-Path $source 'historical-instrument.txt'
if(!$SkipBuild){
    & $Dotnet build (Join-Path $source 'FillGuard.csproj') --nologo
    if($LASTEXITCODE){throw 'Strategy build failed'}
    & $Dotnet build (Join-Path $Repo 'src/Bytex.Cli/Bytex.Cli.csproj') --nologo
    if($LASTEXITCODE){throw 'CLI build failed'}
}
foreach($required in $cli,$plugin,$instrument){if(!(Test-Path -LiteralPath $required)){throw "Missing prerequisite: $required"}}
$out=(New-Item -ItemType Directory -Path (Join-Path $Repo ('fillguard-historical-'+(Get-Date -Format 'yyyyMMdd-HHmmss')))).FullName
if(!$ArchiveDirectory){$ArchiveDirectory=Join-Path $out 'downloads'}
New-Item -ItemType Directory -Force $ArchiveDirectory | Out-Null
$plugins=(New-Item -ItemType Directory (Join-Path $out 'plugins')).FullName
Copy-Item $plugin $plugins
Add-Type -AssemblyName System.IO.Compression.FileSystem
$manifest=@()
function Invoke-Engine { param([string[]]$ArgsList); & $dotnet $cli @ArgsList; if($LASTEXITCODE){throw "Bytex failed: $($ArgsList -join ' ')"} }
function Write-Config {param($cfg,$id); $cfg.engine.runId=$id; $p=Join-Path $out "$id.json"; [IO.File]::WriteAllText($p,($cfg|ConvertTo-Json -Depth 20),(New-Object Text.UTF8Encoding($false))); $p }
function Run-Config {param($cfg,$id); $p=Write-Config $cfg $id; & $dotnet $cli --plugins $plugins backtest --config $p --output $cfg.outputDirectory *> (Join-Path $out "$id.log"); if($LASTEXITCODE){throw "Backtest failed: $id"}; Write-Host "$id passed" }
foreach($month in $Months){
    if($month -notmatch '^2024-(0[1-9]|1[0-2])$'){throw 'This fixed-window test expects 2024 millisecond timestamps.'}
    $name="BTCUSDT-1m-$month.zip"
    $url="https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1m/$name"
    $zip=Join-Path $ArchiveDirectory $name
    $checksum="$zip.CHECKSUM"
    if(!(Test-Path $zip)){Invoke-WebRequest -UseBasicParsing $url -OutFile $zip}
    if(!(Test-Path $checksum)){Invoke-WebRequest -UseBasicParsing "$url.CHECKSUM" -OutFile $checksum}
    $expected=((Get-Content -LiteralPath $checksum -Raw).Trim() -split '\s+')[0].ToUpperInvariant()
    $actual=(Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash
    if($expected -ne $actual){throw "Archive checksum mismatch: $name"}
    $expectedRows=if($FullMonth){[DateTime]::DaysInMonth(2024,[int]$month.Substring(5,2))*1440}else{10080}
    $tag=if($FullMonth){"fullmonth"}else{"first7days"}
    if($StressWicks){$tag+='-counterfactual-stress'}
    $csv=Join-Path $out "$month-$tag.csv"
    $archive=[IO.Compression.ZipFile]::OpenRead($zip)
    $count=0;$first=0L;$previous=0L
    try {
        $entry=$archive.Entries | Where-Object Name -eq ($name -replace '\.zip$','.csv') | Select-Object -First 1
        if(!$entry){throw "Missing expected CSV in $name"}
        $reader=New-Object IO.StreamReader($entry.Open())
        $writer=New-Object IO.StreamWriter($csv,$false,(New-Object Text.UTF8Encoding($false)))
        try{
            $writer.WriteLine('timestamp,open,high,low,close,volume')
            while($count -lt $expectedRows -and ($line=$reader.ReadLine()) -ne $null){
                $p=$line.Split(',')
                if($p.Length -lt 7){throw 'Bad Binance candle row'}
                $openTime=[long]$p[0]; $closeTime=[long]$p[6]
                if($closeTime-$openTime -ne 59999){throw 'Incorrect candle duration'}
                if($count -eq 0){$first=$openTime; $start=[DateTimeOffset]::ParseExact("$month-01",'yyyy-MM-dd',[Globalization.CultureInfo]::InvariantCulture,[Globalization.DateTimeStyles]::AssumeUniversal).ToUnixTimeMilliseconds(); if($first -ne $start){throw 'Unexpected start timestamp'}}
                elseif($openTime-$previous -ne 60000){throw 'Gap or duplicate in fixed historical window'}
                $previous=$openTime
                # Emit completed candle at the exclusive close boundary, not at open.
                $high=$p[2]; $low=$p[3]
                if($StressWicks -and [math]::Floor($count/500)%2 -eq 1){
                    $culture=[Globalization.CultureInfo]::InvariantCulture
                    $o=[decimal]::Parse($p[1],$culture); $c=[decimal]::Parse($p[4],$culture)
                    $hi=[decimal]::Parse($p[2],$culture); $lo=[decimal]::Parse($p[3],$culture)
                    $top=[math]::Max($o,$c); $bottom=[math]::Min($o,$c)
                    $high=($top+($hi-$top)*12).ToString($culture)
                    $low=([math]::Max([decimal]1,($bottom-($bottom-$lo)*12))).ToString($culture)
                }
                $writer.WriteLine((@(($openTime+60000),$p[1],$high,$low,$p[4],$p[5]) -join ','))
                $count++
            }
        } finally {$reader.Dispose();$writer.Dispose()}
    } finally {$archive.Dispose()}
    if($count -ne $expectedRows){throw "Expected $expectedRows candles, got $count"}
    $manifest += [pscustomobject]@{Month=$month;Scenario=$tag;Source=$url;SHA256=$actual;Rows=$count;StartUtc=[DateTimeOffset]::FromUnixTimeMilliseconds($first).ToString('o');EndExclusiveUtc=[DateTimeOffset]::FromUnixTimeMilliseconds($previous+60000).ToString('o')}
    $catalog=Join-Path $out "catalog-$month"
    Invoke-Engine @('catalog','add-instrument','--path',$catalog,'--file',$instrument)
    Invoke-Engine @('catalog','import-csv','--path',$catalog,'--file',$csv,'--kind','bars','--instrument','bx-market:v2/SIM/BTCUSDT','--candle-series','bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider','--timestamp-format','unix_ms')
    Invoke-Engine @('catalog','check','--path',$catalog)
    $modes=if($PairsOnly){@('baseline','guard')}else{@('baseline','guard','periodic')}
    foreach($mode in $modes){
        $cfg=Get-Content (Join-Path $source 'backtest.json') -Raw | ConvertFrom-Json
        $cfg.data[0].catalogPath=$catalog
        $cfg.outputDirectory=Join-Path $out 'reports'
        $cfg.strategies[0].payload.mode=$mode
        Run-Config $cfg "fg-$month-historical-$mode"
    }
    $summary=(Get-Content "$out/fg-$month-historical-guard.log" | Select-String 'FG_SUMMARY').Line
    $stats=@{};foreach($m in [regex]::Matches($summary,'(\w+)=(\d+)')){$stats[$m.Groups[1].Value]=[int]$m.Groups[2].Value}
    if(!$PairsOnly){foreach($seed in 101,202,303){
        $cfg=Get-Content "$out/fg-$month-historical-guard.json" -Raw | ConvertFrom-Json
        $cfg.strategies[0].payload.mode='matched'
        foreach($pair in @{controlTotalOpportunities=$stats.opportunities;controlEntries=$stats.entries;controlProbes=$stats.probes;controlSeed=$seed}.GetEnumerator()){
            $cfg.strategies[0].payload | Add-Member -NotePropertyName $pair.Key -NotePropertyValue $pair.Value -Force
        }
        Run-Config $cfg "fg-$month-historical-matched-$seed"
    }
    }
    $manifest | Export-Csv (Join-Path $out 'dataset-manifest.csv') -NoTypeInformation
}
& (Join-Path $source 'summarize.ps1') -Output $out
Write-Host "Historical results: $out"
Write-Host 'No trades were placed and nothing was submitted.'
