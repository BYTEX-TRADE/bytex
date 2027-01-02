#requires -Version 7.2
# Run from any directory. All created trading artifacts go into a new local folder.
[CmdletBinding()]
param([string]$CsvPath, [switch]$Offline)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$root = (Resolve-Path "$PSScriptRoot/../../..").Path
$cli = "$root/src/Bytex.Cli/bin/Release/net10.0/bytex.dll"
$src = "$PSScriptRoot/src/FeeGuard"
$dest = "$PSScriptRoot/reports/$([guid]::NewGuid().ToString('N'))"
$data = "$PSScriptRoot/data"
$hash = '642CDDE8A369E6AD90F2DCF6AA1936C1D4E9DE5F14BA63E964736A2C05B9A2A9'
function Invoke-CheckedDotnet {
    $lines = & dotnet @args 2>&1
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed ($LASTEXITCODE) $args`n$($lines -join [Environment]::NewLine)" }
    $lines | ForEach-Object { "$_" }
}
function Get-ComparableResult([string]$file) {
    $raw = [IO.File]::ReadAllText($file)
    $raw -replace '(?m)^\s*"(runStarted|runFinished|elapsedSeconds)": [^,\r\n]+,','' -replace '\r',''
}
New-Item -ItemType Directory -Force -Path $data,"$dest/plugins/feeguard" | Out-Null
Write-Host "Artifacts: $dest"
Push-Location $PSScriptRoot
try {
    Invoke-CheckedDotnet build "$root/src/Bytex.Cli/Bytex.Cli.csproj" -c Release -v quiet
    Invoke-CheckedDotnet build "$src/FeeGuard.csproj" -c Release -v quiet
    Copy-Item "$src/bin/Release/net10.0/*" "$dest/plugins/feeguard" -Recurse
    if ($CsvPath) {
        $CsvPath = (Resolve-Path -LiteralPath $CsvPath).Path
    } else {
        $CsvPath = "$dest/btcusdt-1h-2025.csv"
        $buf = [Text.StringBuilder]::new()
        $eol = [char]13 + [string][char]10
        [void]$buf.Append("timestamp,open,high,low,close,volume$eol")
        $n = 0
        foreach ($m in 1..12) {
            $name = 'BTCUSDT-1h-2025-{0:00}' -f $m
            $zip = "$data/$name.zip"
            if (!(Test-Path -LiteralPath $zip)) {
                if ($Offline) { throw "Missing archive $zip" }
                $url = "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/$name.zip"
                Invoke-WebRequest $url -OutFile "$dest/$name.zip" -TimeoutSec 60 -MaximumRetryCount 2
                Copy-Item "$dest/$name.zip" $zip
            }
            $archive = [IO.Compression.ZipFile]::OpenRead($zip)
            try {
                $reader = [IO.StreamReader]::new($archive.GetEntry("$name.csv").Open())
                try {
                    while ($null -ne ($line = $reader.ReadLine())) {
                        if (!$line.Trim()) { continue }
                        $p = $line.Split(',')
                        $ms = $p[0].Substring(0,13)
                        if ([long]$ms -ne (1735689600000L + $n * 3600000L)) { throw "Unexpected timestamp at bar $n" }
                        [void]$buf.Append("$ms,$($p[1]),$($p[2]),$($p[3]),$($p[4]),$($p[5])$eol")
                        $n++
                    }
                } finally { $reader.Dispose() }
            } finally { $archive.Dispose() }
        }
        if ($n -ne 8760) { throw "Expected 8760 bars, got $n" }
        [IO.File]::WriteAllText($CsvPath,$buf.ToString(),[Text.UTF8Encoding]::new($true))
    }
    $actual = (Get-FileHash -LiteralPath $CsvPath -Algorithm SHA256).Hash
    if ($actual -ne $hash) { throw "Wrong dataset SHA-256 $actual" }
    Write-Host "Verified $actual"
    Set-Location -LiteralPath $dest
    Invoke-CheckedDotnet $cli catalog add-instrument --path ./catalog --file "$PSScriptRoot/instrument-btcusdt.json"
    Invoke-CheckedDotnet $cli catalog import-csv --path ./catalog --file $CsvPath --kind bars --instrument bx-market:v2/SIM/BTCUSDT --candle-series bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider --timestamp-format unix_ms
    Invoke-CheckedDotnet $cli catalog check --path ./catalog
    $files = 'configs/backtest-a-buy-hold.json','configs/backtest-b-daily.json','configs/backtest-c-fixed-band.json','backtest.json'
    $rows = foreach ($scenario in '10','20','50','50-no-budget','50-no-override') {
        $bps = [int]($scenario.Split('-')[0])
        foreach ($file in $files) {
            if ($scenario.Contains('-') -and $file -ne 'backtest.json') { continue }
            $cfg = Get-Content "$PSScriptRoot/$file" -Raw | ConvertFrom-Json
            $id = $cfg.engine.runId
            if ($bps -ne 10) {
                $id += "-$scenario"
                if ($scenario -eq '50-no-budget') { $cfg.strategies[0].payload.monthlyFeeBudgetBps = 10000 }
                if ($scenario -eq '50-no-override') { $cfg.strategies[0].payload.maxBtcWeight = 1 }
                $cfg.engine.runId = $id
                $cfg.venues[0].feeModel = @{kind='percent';rate=($bps / 10000)}
            }
            $cfg | ConvertTo-Json -Depth 12 | Set-Content "./$id.json" -Encoding utf8NoBOM
            $lines = Invoke-CheckedDotnet $cli --plugins ./plugins backtest --config "./$id.json"
            $lines | Set-Content "./$id.log"
            $summary = @($lines | Where-Object { $_ -match '\[FeeGuardSummary\]' })
            if ($summary.Count -ne 1) { throw "Missing or ambiguous summary for $id" }
            $metrics = [ordered]@{scenario=$scenario;bps=$bps}
            foreach ($pair in [regex]::Matches($summary[0], '(\w+)=([a-zA-Z0-9.-]+)')) {
                $metrics[$pair.Groups[1].Value] = $pair.Groups[2].Value
            }
            $res = Get-Content "./reports/$id/result.json" -Raw | ConvertFrom-Json
            $usd = $res.currencies | Where-Object currency -eq USDT
            if ($res.iterations -ne 8760 -or $res.faultedStrategies.Count -or
                $res.totalOrders -ne (1 + [int]$metrics.rebalanceOrders) -or
                [math]::Abs($usd.totalPnl + 100000 - [decimal]$metrics.finalEquity) -gt 0.0051 -or
                [math]::Abs($usd.totalCommissions - [decimal]$metrics.totalFees) -gt 0.000051) { throw "Accounting check failed for $id" }
            Write-Host "$scenario bps $($metrics.mode) equity=$($metrics.finalEquity) blocked=$($metrics.budgetBlocked)"
            [pscustomobject]$metrics
        }
    }
    $rows | Export-Csv ./comparison.csv
    $baseline = "$PSScriptRoot/comparison.csv"
    if (Test-Path -LiteralPath $baseline) {
        $expectedRows = Import-Csv -LiteralPath $baseline
        if (($rows.Count -ne 14) -or (Compare-Object $expectedRows $rows -Property $rows[0].PSObject.Properties.Name)) {
            throw 'Summary mismatch against comparison.csv'
        }
    }
    $ref = 'feeguard-d-dynamic'
    Invoke-CheckedDotnet $cli --plugins ./plugins backtest --config "./$ref.json" --output ./replay | Set-Content replay.log
    $first = Get-ComparableResult "$dest/reports/$ref/result.json"
    $second = Get-ComparableResult "$dest/replay/$ref/result.json"
    $expected = Get-ComparableResult "$PSScriptRoot/result.json"
    if ($first -cne $second -or $first -cne $expected) { throw 'Replay or committed reference mismatch' }
    Write-Host 'PASS. 12 runs, 2 ablations, repeated D10 and committed reference match except wall-clock timings.'
} finally { Pop-Location }


