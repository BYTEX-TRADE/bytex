# Recomputes the figures in README.md from a run's report directory and the candle CSV, and checks every buy day
# against the rule. Run with Windows PowerShell 5.1; written to work in PowerShell 7 (pwsh) too, not tested there.
#   powershell -NoProfile -ExecutionPolicy Bypass -File examples/community/paulo-byt-value-averaging/summarize.ps1 -ReportDir ./data/reports/paulo-byt-value-averaging -Csv ./data/btcusdt-1d-2022-2025.csv
#   powershell -NoProfile -ExecutionPolicy Bypass -File examples/community/paulo-byt-value-averaging/summarize.ps1 -ReportDir ./data/reports/paulo-byt-value-averaging-benchmark-dca -Csv ./data/btcusdt-1d-2022-2025.csv -Dca
param(
    [Parameter(Mandatory)] [string] $ReportDir,
    [Parameter(Mandatory)] [string] $Csv,
    [switch] $Dca,
    [decimal] $Step = 100, [decimal] $Cap = 300, [decimal] $MinBuy = 5, [int] $EveryBars = 7, [decimal] $DcaAmount = 100
)

$ErrorActionPreference = 'Stop'
$inv = [Globalization.CultureInfo]::InvariantCulture
$epoch = [datetime]::new(1970, 1, 1, 0, 0, 0, [DateTimeKind]::Utc)
function Get-Ms([string] $iso) { [long](([datetime]::Parse($iso, $inv).ToUniversalTime() - $epoch).TotalMilliseconds) }
function Num([string] $s) { [decimal]::Parse(($s -split ' ')[0], $inv) }
function Show([string] $label, $value) { '{0,-44} {1}' -f $label, $value }

$bars = @(Import-Csv $Csv | ForEach-Object { [pscustomobject]@{ Ms = [long]$_.timestamp; Close = Num $_.close } })
$fills = @(Import-Csv (Join-Path $ReportDir 'fills.csv') | ForEach-Object {
    [pscustomobject]@{ Ms = Get-Ms $_.EventTime; Qty = Num $_.LastQty; Px = Num $_.LastPx; Fee = Num $_.Commission; Side = $_.Side } })
$orders = @(Import-Csv (Join-Path $ReportDir 'orders.csv') | ForEach-Object { [pscustomobject]@{ Ms = Get-Ms $_.CreatedTime; Status = $_.Status } })
$result = Get-Content (Join-Path $ReportDir 'result.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$usdt = $result.currencies | Where-Object currency -eq 'USDT'

# Every buy day: what the rule asks for, from the closes and the fills before that day, and what happened.
$k = 0; $capped = 0; $skipped = 0; $agree = 0; $days = 0; $firstRejected = $null
for ($i = 0; $i -lt $bars.Count; $i += $EveryBars) {
    $k++; $days++
    $bar = $bars[$i]
    $held = [decimal]0; foreach ($f in $fills) { if ($f.Ms -lt $bar.Ms) { $held += $f.Qty } }
    if ($Dca) { $rule = 'buy'; $spend = $DcaAmount }
    else {
        $amount = $k * $Step - $held * $bar.Close
        if ($amount -gt $Cap) { $rule = 'cap'; $spend = $Cap; $capped++ }
        elseif ($amount -ge $MinBuy) { $rule = 'buy'; $spend = $amount }
        else { $rule = 'skip'; $spend = [decimal]0; $skipped++ }
    }
    $dayOrders = @($orders | Where-Object Ms -eq $bar.Ms)
    $dayQty = [decimal]0; foreach ($f in $fills) { if ($f.Ms -eq $bar.Ms) { $dayQty += $f.Qty } }
    if ($null -eq $firstRejected -and @($dayOrders | Where-Object Status -ne 'Filled').Count -gt 0) { $firstRejected = $k }
    # The engine rounds a quantity down to the instrument's 0.00001 BTC step, so allow one step.
    $ok = if ($rule -eq 'skip') { $dayOrders.Count -eq 0 } else { $dayOrders.Count -eq 1 -and [Math]::Abs($dayQty - $spend / $bar.Close) -le 0.00001d }
    if ($ok) { $agree++ }
}

$buys = @($fills | Where-Object Side -eq 'Buy')
$btc = [decimal]0; $cost = [decimal]0; $fees = [decimal]0
foreach ($f in $buys) { $btc += $f.Qty; $cost += $f.Qty * $f.Px; $fees += $f.Fee }
$spent = $cost + $fees
$lastClose = $bars[-1].Close
$holdings = $btc * $lastClose

# Max drawdown of the daily total portfolio value (cash + BTC at the close), recomputed from equity_USDT.csv.
$peak = [decimal]0; $maxDd = [decimal]0; $maxDdPct = [decimal]0
foreach ($row in Import-Csv (Join-Path $ReportDir 'equity_USDT.csv')) {
    $e = Num $row.Equity
    if ($e -gt $peak) { $peak = $e }
    if ($peak - $e -gt $maxDd) { $maxDd = $peak - $e; $maxDdPct = ($peak - $e) / $peak * 100 }
}

Show 'Run' $result.runId
Show 'Buy days' $days
Show 'Buy days that match the rule' "$agree of $days"
Show 'Buys filled' $buys.Count
Show 'Orders not filled' @($orders | Where-Object Status -ne 'Filled').Count
Show 'First buy day with an unfilled order' $(if ($null -eq $firstRejected) { 'none' } else { "week $firstRejected" })
if (-not $Dca) { Show 'Buy days capped at 300 USDT' $capped; Show 'Buy days skipped (amount below 5 USDT)' $skipped }
Show 'USDT spent, fees included' ('{0:N2} USDT' -f $spent)
Show '  of which fees' ('{0:N2} USDT' -f $fees)
Show 'BTC bought' ('{0:N5} BTC' -f $btc)
Show 'Average cost per BTC, fees included' ('{0:N2} USDT/BTC' -f ($spent / $btc))
Show 'Last close (2025-12-31)' ('{0:N2} USDT' -f $lastClose)
Show 'Final holdings value' ('{0:N2} USDT' -f $holdings)
Show 'Holdings gain over USDT spent' ('{0:N2} USDT ({1:N2} %)' -f ($holdings - $spent), (($holdings - $spent) / $spent * 100))
Show 'Cash left' ('{0:N2} USDT' -f (Num $usdt.endingBalance))
Show 'Max drawdown, total portfolio (engine)' ('{0:N2} USDT ({1:N2} %)' -f (Num $usdt.maxDrawdown), (Num $usdt.maxDrawdownPercent))
Show 'Max drawdown, total portfolio (recomputed)' ('{0:N2} USDT ({1:N2} %)' -f $maxDd, $maxDdPct)
