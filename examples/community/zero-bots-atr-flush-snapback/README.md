# ATR flush snapback

Buys Bitcoin when a fall ends: the first 4-hour bar that closes back above the
previous bar's high, after a drop measured in ATR, while price is still above
its 200-bar average. Long only, no leverage, one position at a time.

| BTCUSDT, 4-hour bars, January 2020 to November 2026 | |
| --- | --- |
| Return after fees | **+50.79 %** (100,000 to 150,787.81 USDT) |
| Maximum drawdown | **10.84 %** |
| Closed positions | 89 (34 winners, 55 losers) |
| Profit factor | 1.75 |
| Held-out years only (2024 on) | **+2.79 %** |

![Account value in USDT, held-out years shaded](equity.svg)

The edge in the held-out years is small, and one of the three rules did not
earn its place. Both are shown below.

## Changes since the first version of this pull request

The first version ran on 5,000 synthetic one-minute bars and lost 169.57 USDT
to fees. This one keeps the flush and the snapback, and:

- runs on real Binance prices, on 4-hour bars, where the move is large against the fee;
- adds the 200-bar average as a trend gate;
- risks 1 % of the balance per trade in place of a fixed 0.1 BTC;
- replaces the 2R target with a 6 ATR trailing stop.

## Rules

Evaluated at each bar close.

- **Trend.** Close above SMA(`trendPeriod`).
- **Flush.** The close `lookback` bars ago minus the previous close is at least `flushAtr` × ATR(`atrPeriod`).
- **Snapback.** This bar closes above the previous bar's high.
- **Entry.** Market buy when all three hold and there is no open position.
- **Exit.** A stop `stopAtr` ATR under the snapback bar's low, trailed `trailAtr` ATR behind each close and never loosened. A time stop closes the position after `timeStopBars` bars.
- **Size.** `riskPct` percent of the balance is lost if the first stop fills at its price. The position is capped at `maxPct` percent of the free balance.

| Node | Type | Role |
| --- | --- | --- |
| `bars` | `data.bars` | 4-hour bars |
| `trend`, `above` | `ind.sma`, `cond.compare` | trend gate |
| `atr` | `ind.atr` | the market's current noise |
| `prev`, `start` | `level.prevBar` | previous bar, and the bar the fall starts from |
| `fall`, `fallAtr`, `flushed` | `ind.math` ×2, `cond.compare` | size of the fall in ATR |
| `reclaim` | `cond.compare` | close above the previous high |
| `entry` | `cond.all` | all three rules |
| `stopDist`, `stopPx` | `ind.math` | stop price used for sizing |
| `buy` | `act.order` | market buy, `riskPercent` sizing |
| `protect` | `risk.exit` | stop, trail, time stop |

| Parameter | Value | Unit |
| --- | --- | --- |
| `atrPeriod` | 14 | bars |
| `lookback` | 10 | bars |
| `flushAtr` | 1 | ATR |
| `stopAtr` | 2 | ATR |
| `timeStopBars` | 150 | bars |
| `trendPeriod` | 200 | bars |
| `trailAtr` | 6 | ATR |
| `riskPct` | 1 | % of balance |
| `maxPct` | 50 | % of balance |

## Reproduce

BYTEX Engine 1.0.1, .NET SDK 10 and Python 3 (standard library only). From the
repository root:

```sh
d=examples/community/zero-bots-atr-flush-snapback

# 1. prices: monthly 1-hour files, each checked against Binance's SHA-256, joined into 4-hour bars
python3 $d/fetch_data.py --out btcusdt-4h.csv

# 2. catalog
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog-flush --file $d/btcusdt-instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog-flush --file btcusdt-4h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/240/last/provider --timestamp-format unix_ms

# 3. validate and run
dotnet run --project src/Bytex.Cli -- documents validate --document $d/strategy.json --catalog ./catalog-flush
dotnet run --project src/Bytex.Cli -- backtest --config $d/backtest.json --output ./reports
```

The CSV has 15,155 bars, SHA-256
`0ba365364c949c4aa32fcb6aec98b8da138c74d5b23cabc65277bd7237ee4c89`. Bars are
stamped at their close. The account is cash, 100,000 USDT, `barExecution:
ohlcPath`, 0.1 % maker and taker fee.

Figures to check in `result.json` (USDT):

| Figure | Value |
| --- | --- |
| Orders | 193 |
| Closed positions | 89 |
| Commissions | 5,754.57262179 |
| Total PnL | 50,787.80935031 |
| Ending balance | 150,787.80935031 |
| Maximum drawdown | 17,986.66330679 |

`check_result.py` compares a run with this table and lists any difference:

```sh
python3 $d/check_result.py path/to/your/result.json
```

Two runs gave a byte-identical `fills.csv`, SHA-256
`eb52b733db5c8442033e13331361109708f0cd4eac8dffbebe46b29a41f41a73`.

## How the parameters were chosen

A separate Python copy of the rules tried 432 combinations on BTCUSDT from 2020
to 2023, at 0.15 % cost per side. Each was scored by return over drawdown, using
the median of the combination and its one-step neighbours, so that a plateau
beats a lucky peak. The best score was frozen before looking at 2024 onward or
at any other coin.

Only 29 % of the 432 combinations made money on BTCUSDT after 2024, with a
median of −7 %. The submitted one is among the survivors, so treat its small
gain there as weak evidence.

## Tests on the Engine

Same parameters on other coins, each with its own 100,000 USDT:

| Coin | 2020 on | 2020 to 2023 | 2024 on | Max drawdown | Positions |
| --- | --- | --- | --- | --- | --- |
| BTC | +50.8 % | +46.7 % | +2.8 % | 10.8 % | 89 |
| ETH | +41.7 % | +28.9 % | +10.0 % | 8.9 % | 89 |
| SOL (from August 2020) | +45.9 % | +49.4 % | −2.3 % | 17.3 % | 80 |
| BNB | +57.4 % | +23.8 % | +27.2 % | 12.1 % | 92 |

BTCUSDT by year: 2020 +26.9 %, 2021 +3.5 %, 2022 −2.2 %, 2023 +14.1 %,
2024 +6.0 %, 2025 −1.0 %, 2026 −1.9 %. Holding BTC from January 2024 to
November 2026 returned about +41 %, far more than this strategy.

Higher fees, BTCUSDT:

| Fee per fill | Return | 2024 on | Max drawdown |
| --- | --- | --- | --- |
| 0.1 % (submitted) | +50.8 % | +2.8 % | 10.8 % |
| 0.2 % | +44.7 % | +0.6 % | 11.6 % |
| 0.3 % | +38.9 % | −1.6 % | 12.4 % |
| 0.5 % | +27.9 % | −5.8 % | 14.2 % |

One rule removed at a time, BTCUSDT:

| Version | Return | 2024 on | Max drawdown | Positions |
| --- | --- | --- | --- | --- |
| Submitted | +50.8 % | +2.8 % | 10.8 % | 89 |
| Without the trend gate | +49.4 % | −0.6 % | 20.3 % | 189 |
| Without the snapback | +36.0 % | +0.6 % | 15.5 % | 103 |
| Without the flush | +79.0 % | +14.5 % | 12.2 % | 127 |

The trend gate halves the drawdown and the snapback adds return. The flush does
not: dropping it would have earned more. This was measured after the parameters
were frozen, so the submitted document is unchanged. Switching now would mean
choosing rules on the held-out years.

Order of prices inside a bar, BTCUSDT. A 4-hour bar does not say whether the high
or the low came first, so the run was repeated under each assumption the Engine
offers in `barExecution`:

| `barExecution` | Return | 2024 on | Max drawdown | Positions |
| --- | --- | --- | --- | --- |
| `ohlcPath` (submitted) | +50.79 % | +2.79 % | 10.84 % | 89 |
| `highFirst` | +50.79 % | +2.79 % | 10.84 % | 89 |
| `lowFirst` | +50.79 % | +2.79 % | 10.84 % | 89 |
| `tickSizePath` | +50.79 % | +2.79 % | 10.84 % | 89 |

The result does not rest on that assumption. With one stop and no profit target,
no bar holds two exits that could be hit in a different order.

## Limits

- 89 trades is a small sample, and most of the BTC gain came in 2020 and 2023.
- A 4-hour bar hides price gaps and thin moments inside it, and fills there could be worse.
- No slippage model beyond the Engine's bar fills. The strategy has not run in a sandbox or live.
- Spot, long only. In a long fall it stays out or takes small losses.
