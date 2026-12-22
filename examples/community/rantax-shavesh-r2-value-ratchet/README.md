# R2 trend day with value ratchet

A long-only BTCUSDT strategy built on classic floor pivots. It buys a close above
the previous day's **R2** - the strong-trend-day level in pivot practice - and then
lets the **central pivot P** manage the trade: each fresh close above P ratchets the
protective stop up to that bar's P, and the stop never moves down. One position at
a time.

- Market: BTCUSDT spot, SIM venue (Binance spot data)
- Timeframe: daily bars
- Engine: Bytex v1.0.1, commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`
- Entry directory: `examples/community/rantax-shavesh-r2-value-ratchet/`

## Idea

Floor pivots are the classic way to turn yesterday's high, low and close into
today's value framework:

```
P  = (H + L + C) / 3        the day's value line
R1 = 2P - L                first resistance
R2 = P + (H - L)           second resistance
S1 = 2P - H                first support
S2 = P - (H - L)           second support
```

Pivot traders read a close above R2 as a strong trend day: the market has left the
whole value ladder behind, not just P. That is the entry. The stop starts at S1 -
the first support, the level a strong day should not close beneath - and then the
value line takes over: the first bar that closes above P after being at or below it
moves the stop up to that bar's P, and the stop never moves down. The rule is a
ratchet, not a continuous trail: it locks in the P of each re-crossing and does not
follow P bar by bar. A position entered while price is already above P gets no move
until price first closes at or below P and then above it again. The exit is always
the stop; there is no fixed target.

## Rules

| Step | Rule in the document |
| --- | --- |
| Levels | P, R2, S1 from the previous completed daily bar (`level.prevBar` + `ind.math`) |
| Entry | `cond.cross` of close above R2, confirmed at bar close |
| Initial stop | S1, wired to both the order's sizing and `risk.exit` (offset 0 price, so no ATR is added) |
| Ratchet | `act.moveStop` (`onlyImprove: true`) on the rising edge of `close > P`, price = that bar's P |
| Target | none |
| Time stop | none |
| Position count | `risk.maxPositions` = 1, `onlyWhenFlat` |
| Cooldown | `risk.cooldown` = 10 bars after a losing close |
| Sizing | `riskPercent` 1% of balance, `maxNotional` 25,000 USDT, `maxPercentOfBalance` 25 |

Both parameters (`riskPct`, `cooldownBars`) are exposed in `strategy.json`; the
shipped defaults are 1 and 10.

## Risk rules, and what actually binds

The rules are not decoration; the submitted run's own report shows each one working:

| Control | What the run shows |
| --- | --- |
| 25,000 USDT notional ceiling | Estimated buy notionals range 5,737.94 - 24,999.999 USDT; the tighter cap was the 25k ceiling on 149 entries and the 25%-of-balance rule on 3, 79 orders sit within 1 USDT of their cap, and none exceeds it. The cap is checked at the sizing reference price, so at the default market fill (close plus half the remaining range) 81 executed notionals came out above it (max 25,432.61 USDT). |
| 25% of balance | At 100,000 USDT start it equals the notional ceiling; it tightens as equity falls (it was the tighter cap on 3 entries). |
| 1% risk sizing | At the sizing reference price the stop distance is 0.188-1.01% of balance (median 0.92%). At the fill it is 0.217-2.03% (median 1.00%) and 76 of 152 trades exceed 1%, because the fill sits above the reference price by up to half the bar range. The 1% cap holds on the estimate, not on the fill. |
| One position | 0 overlapping position intervals in `positions.csv`. |
| 10-bar cooldown | 96 losing closes, 0 entries sooner than 10 bars after one. Lowering the cooldown to 5 raises the trade count from 152 to 179, so it is active. |
| Value ratchet | 151/152 exits are stop fills at the trigger price (one gap fill 0.55 lower), and 59 exits are above the entry price - impossible with a fixed S1 stop, which always sits below entry. |

No daily-loss limit or exposure node is included. With a single position and a
cooldown after every loss, neither can fire on daily bars, and a control that
cannot fire is worse than no control. The loss handling is the cooldown plus the
stop.

## Data

Binance public spot archive, BTCUSDT 1d klines, no key required:

`https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1d/BTCUSDT-1d-<yyyy-mm>.zip`

112 monthly files, 2017-08 through 2026-11, concatenated in month order. Older
files carry millisecond timestamps and 2025+ files microseconds; the loop below
normalises every timestamp to microseconds, which is the format the import command
expects. Rebuilding with this loop reproduces the exact file used here: **3,393 rows, 577,689 bytes, SHA-256 `995d849053e7988c367dc64237c0048190338f3ff3aa4fb5a3928afb0b8d773a`**.

```powershell
$months = @(); for ($y = 2017; $y -le 2026; $y++) { for ($m = 1; $m -le 12; $m++) {
  $d = [datetime]"$y-$($m.ToString('00'))-01"
  if ($d -ge [datetime]"2017-08-01" -and $d -le [datetime]"2026-11-01") { $months += "$y-$($m.ToString('00'))" } } }
Remove-Item BTCUSDT-1d-all.csv -ErrorAction SilentlyContinue
foreach ($mo in $months) {
  $name = "BTCUSDT-1d-$mo"
  Invoke-WebRequest "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1d/$name.zip" -OutFile "$name.zip"
  Invoke-WebRequest "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1d/$name.zip.CHECKSUM" -OutFile "$name.zip.CHECKSUM"
  $expected = (Get-Content "$name.zip.CHECKSUM").Split()[0]
  $actual = (Get-FileHash "$name.zip" -Algorithm SHA256).Hash.ToLower()
  if ($actual -ne $expected) { throw "checksum mismatch: $name" }
  Expand-Archive "$name.zip" -DestinationPath . -Force
  $lines = Get-Content "$name.csv"
  if ($lines[0].Split(',')[0].Length -eq 13) {
    $lines = $lines | ForEach-Object { $p = $_.Split(','); $p[0] = [string]([long]$p[0] * 1000); $p -join ',' }
  }
  $lines | Add-Content BTCUSDT-1d-all.csv
}
```

The catalog uses the SIM venue's BTCUSDT instrument (the identifier the examples
use), with 0.1% maker/taker fees:

```json
{
  "kind": "CurrencyPair",
  "id": "bx-market:v2/SIM/BTCUSDT",
  "rawSymbol": "BTCUSDT",
  "assetClass": "crypto",
  "instrumentClass": "spot",
  "quoteCurrency": "USDT",
  "baseCurrency": "BTC",
  "pricePrecision": 2,
  "sizePrecision": 5,
  "priceIncrement": "0.01",
  "sizeIncrement": "0.00001",
  "makerFee": 0.001,
  "takerFee": 0.001,
  "eventTime": 0,
  "createdTime": 0
}
```

Save it as `btcusdt-instrument.json` next to the catalog, **not** inside the
example directory: `ShippedExampleTests` reads every `*.json` under `examples/`
and dispatches by shape - run configs, saved results and node configs are
recognised by their keys, and everything else is read as a strategy document - so
an instrument file there is validated as a strategy and fails the suite
(verified: 1 failed, 36 passed).

## Reproduce

Prerequisites: the .NET 10 SDK installed and active (`dotnet --version` reports
10.x), and a clone of the repository. All commands run from the **repository
root**; `catalogPath` and `payload.documentPath` in `backtest.json` are resolved
against the working directory.

```powershell
dotnet build
$bytex = "src/Bytex.Cli/bin/Debug/net10.0/bytex.exe"

# 1. catalog (the directory stays outside examples/)
& $bytex catalog add-instrument --path ./catalog --file ./btcusdt-instrument.json
& $bytex catalog import-csv -p ./catalog -f ./BTCUSDT-1d-all.csv -k bars `
    -i bx-market:v2/SIM/BTCUSDT `
    --candle-series bx-candle:v2/SIM/BTCUSDT/day/1/last/provider `
    --timestamp-format unix_us --no-header `
    --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5

# 2. validate (the first is the command CI runs)
& $bytex documents validate --document ./examples/community/rantax-shavesh-r2-value-ratchet/strategy.json
& $bytex documents validate --document ./examples/community/rantax-shavesh-r2-value-ratchet/strategy.json --catalog ./catalog

# 3. backtest
& $bytex backtest --config ./examples/community/rantax-shavesh-r2-value-ratchet/backtest.json --output ./reports
```

`result.json` in this package is the submitted result, copied from
`reports/rantax-shavesh-r2-value-ratchet/result.json`; `summary.txt` beside it is
the console summary of the same run and is not part of the PR. The PR ships
`README.md`, `strategy.json`, `backtest.json` and `result.json` only.

## Results

All figures are from the submitted `result.json` (100,000 USDT starting balance,
0.1% maker/taker fees from the instrument, default deterministic fill model, no
parameter overrides, 2017-08-17 to 2026-11-30, 3,393 daily bars):

| Figure | Value |
| --- | --- |
| Orders / positions | 304 / 152 (all closed) |
| Win rate | 36.8% (56 winners, 96 losers) |
| Ending balance | 174,669.75 USDT |
| Net PnL | **+74,669.75 USDT (+74.67%)** |
| Fees | 6,386.22 USDT |
| Max drawdown | 11,011.69 USDT (6.17%) |
| Profit factor | 1.98 |
| Sharpe / Sortino | 0.88 / 1.54 |
| Expectancy | 491.25 USDT per trade |
| Exits | 152 stop exits; 151 at the trigger price, 1 gap fill 0.55 lower; 59 above entry |

Per calendar year (from `positions.csv`, same run):

| Year | Trades | PnL USDT |
| --- | ---: | ---: |
| 2017 (from Aug) | 8 | +3,674.94 |
| 2018 | 15 | -1,826.78 |
| 2019 | 17 | +21,769.19 |
| 2020 | 22 | +11,325.61 |
| 2021 | 16 | +14,923.42 |
| 2022 | 13 | -2,433.74 |
| 2023 | 16 | +14,135.04 |
| 2024 | 16 | +13,887.87 |
| 2025 | 17 | -5,527.64 |
| 2026 | 12 | +4,741.84 |

The same document run on three sub-windows (separate runs, 100,000 USDT each):

| Window | Positions | Net | PF | Max DD | Sharpe |
| --- | ---: | ---: | ---: | ---: | ---: |
| 2017-08-17 .. 2020-12-31 | 63 (62 closed + 1 open) | +38.26% | 2.17 | 5.66% | 1.10 |
| 2021-01-01 .. 2023-12-31 | 45 | +16.71% | 1.81 | 4.56% | 0.85 |
| 2024-01-01 .. 2026-11-30 | 45 | +12.76% | 1.61 | 8.84% | 0.62 |

The first window ends with one position still open on 2020-12-31; its net includes
that position's unrealized PnL, so the position count is 63, not the 62 closed
trades.

## Robustness

Every neighbour was rerun on the same data; the shipped cell is not the only
profitable one. It is, however, the best of the four cooldown cells - the table is
disclosed so the reader can discount for that selection instead of it being
hidden. The exact variant edits are documented in `NOTES.md`.

| Change from the shipped document | Positions | Net | PF |
| --- | ---: | ---: | ---: |
| none (shipped) | 152 | +74.67% | 1.98 |
| cooldown 5 | 179 | +55.39% | 1.59 |
| cooldown 15 | 130 | +61.93% | 1.93 |
| cooldown 20 | 120 | +20.71% | 1.31 |
| stop at S2 | 149 | +61.37% | 1.82 |
| initial stop at close - 2 ATR | 145 | +53.64% | 1.80 |
| time stop 20 bars | 153 | +66.41% | 1.86 |
| + EMA200 trend filter | 96 | +52.29% | 2.06 |
| + P-rising filter | 110 | +46.19% | 1.82 |
| 2 ATR trail instead of the ratchet | 119 | +41.19% | 1.57 |
| fixed S1 stop, no ratchet, no trail | 4 (3 closed, 1 open) | +160.92% total (cash-only -13.60%) | 0.00 |

The fixed S1 control is not a losing control. Its single open position (opened
2018-12-17, still open on 2026-11-30) carries +164,138 USDT of unrealized PnL:
cash ends at 86,401.75 USDT (-13.60%), but mark-to-market the control returned
+160.92% with a 53.32% maximum drawdown. The ratchet does not turn a loser into a
winner - it trades most of the return for a much smaller drawdown: 6.17% against
53.32% (return/drawdown 12.1 against 3.0). Without the ratchet the entry stays
profitable, but the ride is 8.6x deeper.

## Caveats

- **This is not a claim of a large edge.** One instrument, one venue, one
  timeframe. The 2024-2026 window is positive but has the weakest PF (1.61) and
  the largest drawdown (8.84%) of the three sub-periods.
- **The edge is much less certain out of sample.** The full run's mean trade is
  491.25 USDT (t = 2.61; bootstrap 95% CI 140-873 USDT, P(mean <= 0) = 0.2%), but
  trades closing after 2020 average 441.41 (n = 90, t = 1.91) and trades closing
  from 2024 average 291.16 (n = 45, t = 0.90). The sub-period windows are
  post-hoc, not a holdout, and the later sample supports a much weaker claim.
- **Buy-and-hold did far more in absolute return** - BTC went from 4,285 to 59,613
  (+1,291%) - but with an 83.19% maximum drawdown against 6.17% here. The
  strategy is a risk-managed exposure, not a way to beat holding.
- **Fees matter.** 6,386 USDT of the gross result went to 0.1% round-trip fees on
  152 trades. A cheaper venue or maker fills would improve it; a more expensive
  one would not.
- **The fill model is the engine default.** Market entries fill at the signal
  bar's close plus half the remaining range toward the bar extreme; stops fill at
  the trigger price, except one that gapped through (151/152). No slippage or
  latency settings were changed. This fill model is also why the executed risk
  and notional can exceed their caps (see the risk table).
- **Concentration.** The best trade is 13,290.83 USDT and the top five are 57.4%
  of the net. Without the single best trade the strategy still nets 61,378.92
  USDT, but the result is carried by a minority of trades - normal for a
  stop-driven trend system, and stated rather than hidden.
- **The pivot ladder is a trading convention, not a proven cause.** What the
  evidence supports is the specific rule set on this data, nothing more.
- No shorts: the venue is spot cash, so the strategy can only sit out bear phases.

## How this differs from existing community entries

On 2026-12-22 the repository had 1,763 open pull requests (a moving number). A
scan of all open titles finds **no floor-pivot strategy**: the only pivot entries
are #909, a pending *indicator* for classic floor pivots, and #1644, a
volume-profile ("volume pivot") strategy. The nearest strategies by mechanism are
round-number / range-low reclaims (#2198, #2602, #370, #1329) and Donchian or
Keltner breakouts (#2214, #2751, #2129). None of them uses the prior day's pivot
ladder as both the entry level (R2) and the ratchet exit (P), which is the whole
idea here.
