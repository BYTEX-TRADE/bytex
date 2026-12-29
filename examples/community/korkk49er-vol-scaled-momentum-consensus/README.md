# Volatility-scaled momentum consensus

Long-only strategy for Binance spot ETHUSDT on 4-hour candles, written as a version 2 strategy document (`strategy.json`, 33 nodes, 44 edges, no C#).

## Idea

A 10% rise means little on its own. It is a strong move over three quiet days and noise over a volatile month. This strategy turns the return over three horizons into the same unit: how many "typical moves" price has travelled.

```text
atrPct      = 100 * ATR(84) / close
score(h)    = ROC(h) / (atrPct * sqrt(h))        for h = 18, 54, 162 bars (3, 9, 27 days)
consensus   = (score(18) + score(54) + score(162)) / 3
```

Dividing by the square root of the horizon puts the three scores on one scale, so they can be averaged. The strategy buys when every horizon points up and the average is clearly positive. It sells only after the average has dropped well below the entry level. That gap between entry and exit (hysteresis) is the core of the design: it keeps the strategy in a trend through ordinary pullbacks instead of paying fees on every wobble.

| | |
|---|---|
| Market | `bx-market:v2/BINANCE/ETHUSDT` (spot, cash account, no leverage) |
| Candles | `bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider` |
| Evaluation | On each 4-hour close |

## Rules

**Entry.** A market buy when all of these hold on a close:

1. `score(18)`, `score(54)` and `score(162)` are each above 0.
2. `consensus` is above `entryScore` = 0.6.
3. At least `cooldownBars` = 6 bars (one day) have passed since the last losing trade.
4. Today's realised loss is below `dailyLossPct` = 5% of the balance.

**Exit.**

- The position is closed at market once `consensus` has stayed below `exitScore` = -0.2 for `exitConfirm` = 2 consecutive closes.
- A stop rests at the venue `stopAtr` = 4 × ATR(84) below the entry. It is not moved, and there is no profit target or time stop.

**Sizing and risk.**

- `riskPercent`: the quantity is chosen so that a move from the signal close to `close - 4 × ATR(84)` costs `riskPct` = 3% of the free USDT balance. In quiet markets the position is larger and in volatile ones smaller.
- A position is capped at `maxExposurePct` = 50% of the free balance. In this run the average entry was about 41% of equity.
- One position at a time, long only, no adding, no leverage.

## Reproduce

Engine 1.0.1, commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405, Debian 13. Run from the repository root:

```sh
D=examples/community/korkk49er-vol-scaled-momentum-consensus
W=./data/vol-scaled-momentum-consensus

python3 $D/fetch_data.py $W

dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path $W/catalog --file $W/instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path $W/catalog --file $W/ETHUSDT-4h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/ETHUSDT \
  --candle-series bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider \
  --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- documents validate \
  --document $D/strategy.json --catalog $W/catalog

dotnet run --project src/Bytex.Cli -- backtest \
  --config $D/backtest.json --output ./reports
```

Validation prints `Volatility-scaled momentum consensus: valid (0 warnings)`, also with `--environment live`. The backtest writes `reports/vol-scaled-momentum-consensus/result.json`. A second run matched the submitted `result.json` in every field except `runStarted`, `runFinished` and `elapsedSeconds`.

### Data

- Source: Binance public archive `https://data.binance.vision/data/spot/monthly/klines/ETHUSDT/4h/`, 71 monthly files from 2021-01 to 2026-11. No key or subscription.
- `fetch_data.py` uses only the Python standard library. It checks every archive against Binance's published SHA-256 and stamps each candle with its close time. The archive checksums are in `data-checksums.txt`.
- Result: 12,960 candles closing between 2021-01-01 04:00 UTC and 2026-12-01 00:00 UTC. SHA-256 of `ETHUSDT-4h.csv`: `2333d33874684f800143f9c0fe4bb17aef41ed08bcf800ba07ca3c7992842ae7`. The script stops if the file differs.
- `fetch_data.py` also writes `instrument.json` to the output directory. This definition fixes the tick size (0.01), lot size (0.0001) and fees, so the run does not depend on the venue API.

### Assumptions in backtest.json

- 100,000 USDT cash, netting, no ETH at the start.
- Fees 0.1% maker and taker (`fees.mode = custom`).
- Bar path `ohlcPath`, no latency, `probSlippage = 0`, `fillModelSeed = 42` (unused because nothing is random).
- Engine 1.0.1 fills market orders partway into the candle's range. In this run that cost about 0.48% per market fill on average.
- No parameter overrides. Any open position is closed at the end.

## Result

Figures from `result.json`, in USDT:

| Figure | Value |
|---|---:|
| Ending balance (`currencies[0].endingBalance`) | 238,670.99 |
| Net profit (`totalPnl`) | +138,670.99 (+138.67%) |
| Maximum drawdown (`maxDrawdown`) | 58,363.35 (22.16%) |
| Commissions (`totalCommissions`) | 6,342.57 |
| Orders / fills | 116 / 88 |
| Closed positions | 44 (18 won, 26 lost, 40.9%) |
| Profit factor | 2.19 |
| Sharpe / Sortino | 0.78 / 1.24 |
| Average holding time | 18.5 days |

28 positions ended on the consensus exit and 16 on the stop. Holding ETH over the same candles returned +123.6% with an 81.1% drawdown.

Realised profit by the year each position closed:

| 2021 | 2022 | 2023 | 2024 | 2025 | 2026 (to Nov) |
|---:|---:|---:|---:|---:|---:|
| +28,654 | +9,660 | +23,797 | +21,380 | +44,614 | +10,567 |

## How the settings were chosen

Settings were ranked on 2021–2023. A first pass in a separate prototype compared a few horizon sets across eight Binance spot pairs. Then entry, exit, confirmation and stop settings were compared on ETHUSDT in the engine, and a trailing stop was dropped because it cut trends short. The final settings were fixed before they were run on 2024–2026. That window is not perfectly unseen: the prototype pass and one earlier engine draft had already shown 2024–2026 figures, so treat it as a check rather than a blind test.

| Variant | Positions | Return | Max drawdown | Sharpe | Profit factor |
|---|---:|---:|---:|---:|---:|
| 2021–2023 (design period) | 23 | +58.8% | 15.4% | 0.85 | 2.52 |
| 2024-01 to 2026-11 (held out) | 20 | +51.4% | 22.2% | 0.74 | 2.11 |

The held-out run starts with 100,000 USDT on 2024-01-01 and spends its first 27 days warming up. Holding ETH over that window returned -27.0% with a 68.0% drawdown.

## Robustness

One change at a time over the full period, through `parameterOverrides`:

| Variant | Positions | Return | Max drawdown | Sharpe | Profit factor |
|---|---:|---:|---:|---:|---:|
| As submitted | 44 | +138.7% | 22.2% | 0.78 | 2.19 |
| `entryScore` = 0.4 | 55 | +135.1% | 21.3% | 0.73 | 1.96 |
| `entryScore` = 0.5 | 50 | +126.7% | 21.6% | 0.72 | 2.03 |
| `entryScore` = 0.7 | 39 | +154.7% | 23.8% | 0.84 | 2.47 |
| `entryScore` = 0.8 | 36 | +124.1% | 23.8% | 0.75 | 2.44 |
| `exitScore` = -0.4 | 35 | +130.7% | 23.3% | 0.69 | 2.50 |
| `exitScore` = 0 | 57 | +80.9% | 25.2% | 0.60 | 1.70 |
| `exitConfirm` = 1 | 48 | +121.2% | 27.0% | 0.75 | 1.95 |
| `exitConfirm` = 3 | 43 | +124.7% | 22.5% | 0.70 | 2.08 |
| `stopAtr` = 3 | 45 | +200.0% | 23.5% | 0.86 | 2.59 |
| `stopAtr` = 5 | 42 | +112.0% | 19.4% | 0.78 | 2.21 |
| `atrPeriod` = 42 | 43 | +174.4% | 21.9% | 0.84 | 2.42 |
| `atrPeriod` = 126 | 45 | +110.0% | 23.0% | 0.69 | 1.96 |
| `cooldownBars` = 12 | 43 | +143.6% | 22.2% | 0.80 | 2.25 |
| Fees doubled to 0.2% | 44 | +130.1% | 22.6% | 0.75 | 2.11 |
| `barExecution` = closeOnly | 43 | +138.0% | 23.2% | 0.78 | 2.16 |

What each part contributes:

| Variant | Positions | Return | Max drawdown | Sharpe | Profit factor |
|---|---:|---:|---:|---:|---:|
| As submitted | 44 | +138.7% | 22.2% | 0.78 | 2.19 |
| No hysteresis (exit at 0.6) | 146 | -17.3% | 32.4% | -0.16 | 0.85 |
| Only the 3-day score | 104 | +24.1% | 26.4% | 0.28 | 1.16 |
| Only the 9-day score | 54 | +59.7% | 24.6% | 0.49 | 1.49 |
| Only the 27-day score | 27 | +52.6% | 27.6% | 0.38 | 1.97 |

The single-score rows keep the all-three-positive entry check and replace `consensus` with one score.

The same document and settings on other Binance spot pairs over the same period, changing only the instrument:

| Variant | Positions | Return | Max drawdown | Sharpe | Profit factor |
|---|---:|---:|---:|---:|---:|
| BTCUSDT | 45 | +85.5% | 18.5% | 0.63 | 1.93 |
| SOLUSDT | 42 | +431.3% | 24.9% | 1.02 | 3.27 |
| BNBUSDT | 48 | +155.4% | 35.5% | 0.56 | 1.78 |
| XRPUSDT | 47 | +87.6% | 39.2% | 0.42 | 1.62 |
| LINKUSDT | 45 | +59.1% | 25.5% | 0.40 | 1.78 |
| ADAUSDT | 45 | +72.3% | 45.7% | 0.42 | 1.49 |
| DOGEUSDT | 42 | +488.2% | 54.2% | 0.71 | 2.82 |

## Limits

- 44 trades is a small sample. The three best trades made about 80% of the net profit.
- The strategy is long only and sits in cash in downtrends. It will lag holding ETH in a steady bull market.
- A 22% drawdown is large, and on some other pairs the same rules drew down 35–54%.
- The cross-pair runs use approximate tick and lot sizes and are not part of the submitted result.
- The fill model is a simulation. Live fills, gaps through the stop and exchange outages are not represented.

AI disclosure: an AI assistant designed and wrote this strategy, the fetch script and this README. All figures come from runs of the Bytex engine and can be reproduced with the commands above.
