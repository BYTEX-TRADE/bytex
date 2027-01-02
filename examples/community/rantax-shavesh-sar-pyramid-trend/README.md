# SAR trend pyramid

A long-only ETHUSDT strategy that enters when Parabolic SAR flips up in an
uptrend and then **pyramids into the move**: one fixed unit at a time, on
strength, under a single 3.5 ATR chandelier stop that only ever tightens. Most
of the queue is one entry, one exit. This one is a position that grows.

- Market: ETHUSDT spot, SIM venue (Binance spot data)
- Timeframe: 4-hour bars
- Engine: Bytex v1.0.1, commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`
- Entry directory: `examples/community/rantax-shavesh-sar-pyramid-trend/`

## Idea

Two ideas, one position:

1. **Regime and trigger.** Parabolic SAR flips to the long side when a decline
   ends and the stop-and-reverse line jumps below price. That flip is the
   trigger. The 200-period EMA is the regime: the flip is only taken when price
   is already above it, so the strategy sits out the bear phases that make SAR
   whipsaw (the same document without the EMA filter trades 345 times instead of
   187 and ends at +86.68% with a 23.80% drawdown).

2. **Pyramid on strength, never average down.** Trend returns are carried by a
   few large winners: the median trade here loses 758.81 USDT, and the top five
   winners are 73.8% of the net. Instead of a bigger single entry, the strategy
   buys a second unit once the position is 5% above its average entry and a
   third at 10%. Every add is *above* the average entry, and the stop only
   moves up, so a unit is never bought to rescue a loser. The adds are small
   fixed units (12,500 USDT or 12.5% of free balance), so total exposure stays
   bounded: at most three units, peak notional 50,362 USDT in the submitted run.

The exit is not the SAR. It is a chandelier trail, 3.5 ATR behind the close,
evaluated every bar and never loosened. The SAR times the entry; the trail
manages the trade.

## Rules

| Step | Rule in the document |
| --- | --- |
| Data | ETHUSDT 4h bars (`bx-candle:v2/SIM/ETHUSDT/hour/4/last/provider`) |
| Trigger | `cond.cross` of close above the Parabolic SAR (0.02 / 0.2), confirmed at bar close |
| Regime | close > EMA(200) |
| Gates | `risk.maxPositions` = 1, `risk.cooldown` = 12 bars after a losing close |
| Entry | market buy, `riskPercent` 1%, capped at 25% of balance and 25,000 USDT |
| Initial stop | the SAR value at entry (`risk.exit`, anchor level, offset 0 price) |
| Trail | `risk.exit` trail: `afterR` 0, `to` atr, 3.5 ATR behind the close, only improves |
| Add 1 | close >= average entry x 1.05 and `position.adds` == 1 -> market buy 12,500 USDT (12.5% of balance cap) |
| Add 2 | close >= average entry x 1.10 and `position.adds` == 2 -> market buy 12,500 USDT |
| Target | none |
| Time stop | none |
| Position count | one position; the adds are units of the same position, not new ones |

The three parameters `riskPct`, `trailAtr` and `cooldownBars` are exposed in
`strategy.json`; the shipped values are 1, 3.5 and 12. The add levels are
literal multipliers in the document (1.05 and 1.10); changing them is a
document edit, and the tested neighbours are in the robustness table.

## What the pyramid does, measured

| Run | Positions | Win rate | Net | PF | Max DD | Net / DD |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| no adds (one unit, same entry and trail) | 190 | 35.3% | +85.03% | 1.72 | 8.40% | 10.1 |
| one add only | 186 | 30.1% | +135.73% | 1.98 | 8.64% | 15.7 |
| **both adds (shipped)** | **187** | **27.8%** | **+150.36%** | **2.03** | **10.37%** | **14.5** |

The pyramid lowers the win rate (the average entry rises, so the trail takes
more trades out below it) and raises the profit factor and the return. By add
orders, of the 187 positions 107 never added, 35 added once and 45 added twice.
The shipped two-add cell is not the best row on return per unit of drawdown -
the one-add row is (15.7 against 14.5, with a better Sharpe too, 0.83 against
0.78) - or on net, where trail 4.5 and add size 18,750 do better. It is shipped
because it was fixed before the sweep and it is the full mechanism this package
documents, not because it wins every column; the table is printed so the reader
can discount the selection instead of it being hidden.

## Risk rules, and what actually binds

The submitted run's own report shows what each control does:

| Control | What the run shows |
| --- | --- |
| 25,000 USDT / 25% of balance ceiling | On the initial order. 136 of the 187 entry orders were at the 25,000 cap within 0.1 USDT (58 round to 25,000.00 at 2 dp) and 108 of the 125 adds within 0.1 of 12,500 (46 at 2 dp); the rest were smaller - adds capped by 12.5% of a lower balance, and entries where the 1% rule sized below the ceiling (smallest 4,394.62). The estimate is quantity x reference price with the quantity rounded down to 0.00001 ETH, so it sits just under the cap (max 24,999.99997), never over. At the default market fill 137 executed notionals came out above 25,000 (max 25,697.95), because the fill sits above the sizing price by up to half a bar range. |
| 1% risk | A ceiling, not the binding size. Halving it to 0.5% ends at +141.44% and doubling it to 2% at +148.09%, against +150.36% at 1%: the notional cap, not the risk number, sizes most entries. A diagnostic run with the ceilings removed (maxNotional 1,000,000, 100% of balance) shows what the 1% rule alone would have bought: median buy 18,804 USDT by sizing estimate (18,938 executed), **max 226,405 USDT by estimate (226,571 executed) on a 100,000 USDT account**. The ceilings are what keep the position paid-for spot. It bounds the *initial order only*: once the adds are on, the stop bounds the position - the worst observed loss is 3,228.96 USDT (3.2% of the starting balance) on a 3-unit position closed 2021-01-27, next 3,101.35 and 2,931.77. |
| Add sizing | 12,500 USDT notional or 12.5% of free balance, whichever is smaller, so total exposure is at most three units. Peak notional per position: median 25,146, max 50,362 USDT. |
| One position | `risk.maxPositions` = 1; 187 positions and 312 buy orders in 9 years, i.e. 125 adds inside positions (313 buy fills - one entry order filled in two fills). |
| 12-bar cooldown after a loss | Neighbours were run: cooldown 1 -> +161.39%, 6 -> +161.97%, 24 -> +131.72%, 48 -> +87.49%. The rule is active, not decorative. |
| ATR trail | Every one of the 187 exits is the stop order filling, and all 187 filled at their trigger price (no gap-through in this sample). |

There is no daily-loss limit and no exposure node. With one position and a
cooldown after a losing close, a second same-day entry cannot happen on 4h
bars, and an exposure node could not bind because the three units are already
bounded by their own sizes. A control that cannot fire is worse than no control.

## Data

Binance public spot archive, ETHUSDT 4h klines, no key required:

`https://data.binance.vision/data/spot/monthly/klines/ETHUSDT/4h/ETHUSDT-4h-<yyyy-mm>.zip`

112 monthly files, 2017-08 through 2026-11, each checked against its published
`.CHECKSUM`, concatenated in month order. Older files carry millisecond
timestamps and 2025+ files microseconds; the loop normalises every timestamp to
microseconds, the format the import command expects. Rebuilding with this loop
reproduces the exact file used here: **20,340 rows, 3,306,019 bytes, SHA-256
`bd2c232653aac37f966465ee28ce4f9907fbc07217d779d8f887111fb183c4ad`**.

```powershell
$months = @(); for ($y = 2017; $y -le 2026; $y++) { for ($m = 1; $m -le 12; $m++) {
  $d = [datetime]"$y-$($m.ToString('00'))-01"
  if ($d -ge [datetime]"2017-08-01" -and $d -le [datetime]"2026-11-01") { $months += "$y-$($m.ToString('00'))" } } }
Remove-Item ETHUSDT-4h-all.csv -ErrorAction SilentlyContinue
foreach ($mo in $months) {
  $name = "ETHUSDT-4h-$mo"
  Invoke-WebRequest "https://data.binance.vision/data/spot/monthly/klines/ETHUSDT/4h/$name.zip" -OutFile "$name.zip"
  Invoke-WebRequest "https://data.binance.vision/data/spot/monthly/klines/ETHUSDT/4h/$name.zip.CHECKSUM" -OutFile "$name.zip.CHECKSUM"
  $expected = (Get-Content "$name.zip.CHECKSUM").Split()[0]
  $actual = (Get-FileHash "$name.zip" -Algorithm SHA256).Hash.ToLower()
  if ($actual -ne $expected) { throw "checksum mismatch: $name" }
  Expand-Archive "$name.zip" -DestinationPath . -Force
  $lines = Get-Content "$name.csv"
  if ($lines[0].Split(',')[0].Length -eq 13) {
    $lines = $lines | ForEach-Object { $p = $_.Split(','); $p[0] = [string]([long]$p[0] * 1000); $p -join ',' }
  }
  $lines | Add-Content ETHUSDT-4h-all.csv
}
```

The catalog uses the SIM venue's ETHUSDT instrument, with 0.1% maker/taker fees:

```json
{
  "kind": "CurrencyPair",
  "id": "bx-market:v2/SIM/ETHUSDT",
  "rawSymbol": "ETHUSDT",
  "assetClass": "crypto",
  "instrumentClass": "spot",
  "quoteCurrency": "USDT",
  "baseCurrency": "ETH",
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

Save it as `ethusdt-instrument.json` next to the catalog, **not** inside the
example directory: `ShippedExampleTests` reads every `*.json` under
`examples/` and validates anything unrecognised as a strategy document, so an
instrument file there fails the suite.

## Reproduce

Prerequisites: the .NET 10 SDK (`dotnet --version` reports 10.x) and a clone of
the repository. All commands run from the **repository root**; `catalogPath`
and `payload.documentPath` in `backtest.json` are resolved against the working
directory.

```powershell
dotnet build
$bytex = "src/Bytex.Cli/bin/Debug/net10.0/bytex.exe"

# 1. catalog (the directory stays outside examples/)
& $bytex catalog add-instrument --path ./catalog --file ./ethusdt-instrument.json
& $bytex catalog import-csv -p ./catalog -f ./ETHUSDT-4h-all.csv -k bars `
    -i bx-market:v2/SIM/ETHUSDT `
    --candle-series bx-candle:v2/SIM/ETHUSDT/hour/4/last/provider `
    --timestamp-format unix_us --no-header `
    --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5

# 2. validate (the first is the command CI runs)
& $bytex documents validate --document ./examples/community/rantax-shavesh-sar-pyramid-trend/strategy.json
& $bytex documents validate --document ./examples/community/rantax-shavesh-sar-pyramid-trend/strategy.json --catalog ./catalog

# 3. backtest
& $bytex backtest --config ./examples/community/rantax-shavesh-sar-pyramid-trend/backtest.json --output ./reports
```

`result.json` in this package is the submitted result, copied from
`reports/rantax-shavesh-sar-pyramid-trend/result.json`; it is deterministic -
a rerun is identical except `runStarted`, `runFinished` and `elapsedSeconds`.

## Results

All figures are from the submitted `result.json` (100,000 USDT starting
balance, 0.1% maker/taker fees from the instrument, default deterministic fill
model, no parameter overrides, 2017-08-17 to 2026-11-30, 20,340 four-hour bars):

| Figure | Value |
| --- | --- |
| Orders / positions | 499 / 187 (all closed) |
| Buy fills | 313 = 188 entry fills + 125 add fills (312 buy orders: 187 entries + 125 adds) |
| Win rate | 27.8% (52 winners, 135 losers) |
| Ending balance | 250,355.05 USDT |
| Net PnL | **+150,355.05 USDT (+150.36%)** |
| Fees | 11,708.11 USDT |
| Max drawdown | 21,431.46 USDT (10.37%) |
| Profit factor | 2.03 |
| Sharpe / Sortino | 0.78 / 1.37 |
| Expectancy | 804.04 USDT per trade |
| Average hold | 5.8 days |
| Exits | 187 stop exits, all at the trigger price |

The buy fills are not all separate orders: order
`O-20171005-160000-001-001-3` filled twice (64.04367 @ 297.00 at 2017-10-05
16:00 and 7.64334 @ 296.99 at 20:00). That position therefore has two entry
fills and no add, which is why fill counts and add counts differ by one.

Per calendar year (from `positions.csv`, same run):

| Year | Trades | PnL USDT |
| --- | ---: | ---: |
| 2017 (from Aug) | 9 | +12,622.59 |
| 2018 | 10 | +6,681.48 |
| 2019 | 19 | +11,881.67 |
| 2020 | 28 | +40,264.22 |
| 2021 | 27 | +47,888.45 |
| 2022 | 13 | -7,417.79 |
| 2023 | 23 | +447.47 |
| 2024 | 20 | +10,081.93 |
| 2025 | 20 | +25,843.50 |
| 2026 | 18 | +2,061.51 |

The same document run on three sub-windows (separate runs, 100,000 USDT each):

| Window | Positions | Net | PF | Max DD | Sharpe |
| --- | ---: | ---: | ---: | ---: | ---: |
| 2017-08-17 .. 2020-12-31 | 67 (66 closed + 1 open) | +71.27% | 2.29 | 10.14% | 0.96 |
| 2021-01-01 .. 2023-12-31 | 60 | +13.46% | 1.34 | 11.13% | 0.34 |
| 2024-01-01 .. 2026-11-30 | 55 | +33.17% | 1.97 | 13.88% | 0.79 |

The first window ends with one position still open on 2020-12-31; its net
includes that position's unrealized PnL.

## Robustness

Every neighbour below was rerun in the engine on the same data. The shipped
cell is not the best of them - wider trails and bigger adds did better - and
the table is printed in full so the reader can discount for the selection
instead of it being hidden. Each row is a single edit to the shipped document -
a parameter override (`riskPct`, `trailAtr`, `cooldownBars`), a node value
(`psar`, `ema200`, `level1`/`level2`, add notional, trail `afterR`, time stop,
target), or the removal of the add orders or the EMA edge.

| Change from the shipped document | Positions | Net | PF | Max DD |
| --- | ---: | ---: | ---: | ---: |
| none (shipped) | 187 | +150.36% | 2.03 | 10.37% |
| trail 2.5 ATR | 248 | +70.30% | 1.50 | 14.81% |
| trail 3.0 ATR | 215 | +87.34% | 1.58 | 17.83% |
| trail 4.0 ATR | 172 | +165.68% | 2.19 | 11.45% |
| trail 4.5 ATR | 152 | +201.77% | 2.48 | 12.30% |
| trail only after 1R | 166 | +146.59% | 2.01 | 10.98% |
| cooldown 1 | 212 | +161.39% | 1.96 | 14.41% |
| cooldown 6 | 207 | +161.97% | 1.97 | 14.35% |
| cooldown 24 | 173 | +131.72% | 1.96 | 12.74% |
| cooldown 48 | 144 | +87.49% | 1.74 | 14.25% |
| EMA 100 instead of 200 | 190 | +154.56% | 2.03 | 9.69% |
| EMA 150 | 191 | +145.36% | 1.96 | 11.08% |
| EMA 300 | 181 | +131.31% | 1.91 | 14.01% |
| adds at 3% / 6% | 187 | +162.62% | 1.94 | 10.74% |
| adds at 4% / 8% | 187 | +153.32% | 1.96 | 12.08% |
| adds at 6% / 12% | 185 | +145.41% | 2.05 | 10.84% |
| add size 6,250 | 187 | +123.06% | 1.93 | 9.45% |
| add size 18,750 | 185 | +200.80% | 2.25 | 12.90% |
| PSAR 0.01 / 0.1 | 157 | +137.01% | 2.11 | 10.35% |
| PSAR 0.03 / 0.3 | 198 | +149.77% | 1.94 | 13.20% |
| time stop 120 bars | 189 | +143.59% | 1.96 | 10.18% |
| target 3R | 210 | +31.91% | 1.20 | 21.12% |
| no EMA(200) filter | 345 | +86.68% | 1.30 | 23.80% |
| risk 0.5% | 185 | +141.44% | 2.27 | 9.80% |
| risk 2% | 187 | +148.09% | 1.89 | 11.94% |

Every neighbour is positive - all 24 are profitable - which is the honest
reading: on this data the trend-following core is what pays, and the exact
parameter choice moves the size of the result, not its sign.

## Caveats

- **This is not a claim of a large edge, and it is a bull-market sample.** ETH
  went from 307.96 to 1,665.49 (+440.8%) over the period with a 94.08% maximum
  drawdown. The strategy returned +150.36% with a 10.37% drawdown: far less
  absolute return than holding, with a ninth of the drawdown. It is a
  risk-managed exposure, not a way to beat buy-and-hold.
- **The edge is statistically thin.** Mean trade 804.04 USDT, sd 4,764.70,
  **t = 2.31**; bootstrap 95% CI 160-1,514 USDT, P(mean <= 0) = 0.65% (20,000
  percentile resamples of the 187 trade PnLs, numpy `default_rng` seed 42;
  other seeds move the bounds by up to about 20 USDT). Without
  the single best trade the net is still +126,121 USDT, but the top five trades
  are 73.8% of the net - the result is carried by a minority of trades, which is
  what a trend system is designed to do, and it is stated rather than hidden.
- **Sub-periods are post-hoc, not a holdout.** All three are positive, but the
  2021-2023 window is weak (+13.46%, Sharpe 0.34, PF 1.34) and 2022 is the only
  losing year (-7,417.79).
- **The shipped parameters are not the best cells.** The sweep says wider
  trails (4.0-4.5 ATR) and larger adds did better; 3.5 ATR and 12,500 were
  chosen as middle values before the sweep and were not moved after it.
- **Fees matter.** 11,708 USDT went to 0.1% round-trip fees on 499 orders - 7.2%
  of the profit before fees. A cheaper venue or maker fills would improve the result;
  a more expensive one would not.
- **The fill model is the engine default.** Market entries fill at the signal
  bar's close plus half the remaining range toward the bar extreme; stops fill
  at the trigger price (all 187 did). No slippage or latency settings were
  changed. This fill model is also why executed notionals can exceed their
  estimate (see the risk table).
- **The 1% risk number is a ceiling.** See the risk table: it is not what sizes
  most trades, and it bounds the initial order only - after adds, the stop bounds
  the position (worst loss 3,228.96 USDT, 3.2% of starting balance).
- **The add rungs depend on fill granularity.** `position.adds` counts growth
  fills (the opening fill is 1, every later fill that increases size increments
  it), not units. A partially filled entry or add can therefore consume or skip
  a rung: in this run the one double-filled entry set `adds` to 2 before any add
  existed, so the +5% rung could not fire for that position (it stopped out
  anyway). Live partial fills are normal. The engine has no once-only latch
  other than this counter - gating on `adds >= n` would re-fire the add on every
  later bar - so this is documented as a known limitation instead of being
  papered over with a fragile guard.
- **Adds raise concentration.** PF rises from 1.72 to 2.03 but the win rate
  falls from 35.3% to 27.8% and the top-five share rises; a reader who dislikes
  concentration should prefer the no-adds row.
- **Parameters were tuned on the same data.** The whole sweep is disclosed, but
  it is still in-sample selection of a 3-parameter system. The entry family was
  screened too: a throwaway Python harness ran Donchian, MACD, NR7, PSAR and
  EMA-cross entries with the same trail, and PSAR + EMA(200) was kept because it
  was the only family whose 5 x 5 grid (trails x add levels) was positive in all
  three sub-periods; the exact cell was fixed before the final engine sweep.
- No shorts: the venue is spot cash, so the strategy can only sit out bear
  phases.

## How this differs from existing community entries

On 2026-12-22 the repository had about 1,759 open pull requests (a moving
number). A scan of all open titles finds **no pyramiding strategy**: zero titles
mention a pyramid, scale-in on strength or adding to a winner. The nearest
strategies by mechanism are the PSAR trend entries - #3291 (PSAR flip with a CMO
gate), #2581 (PSAR flip, slope-guarded), #2212 (PSAR + Aroon), #2703 (HMA PSAR
flip), #2299 (PSAR-ADX-MFI) - and the ATR-trail trend riders. None of them adds
units to an open position. The nearest add-to-position entry in the queue is
#2740 ("Wall ladder with safety orders"): a wall ladder whose `act.dca` safety
orders average *down* into a loser. This strategy only ever adds *above* the
average entry and its stop only tightens, so no unit is ever bought to rescue a
loser - the opposite of a DCA ladder. On ETHUSDT 4h the queue has #3393
(Keltner + ADX + RSI pullback), #2362 (Donchian Supertrend MFI), #195 (HMA Fib
OBV) and #2404 (BTC-lead ETH-lag); none pyramids.

The mechanism here is: **one SAR-flip entry, fixed units added on strength at
5% and 10% above the average entry, one chandelier stop that only tightens, no
target, no time stop.**
