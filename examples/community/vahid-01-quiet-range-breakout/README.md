# Quiet-range breakout with trend filter

A long-only breakout strategy for Binance BTCUSDT spot (`bx-market:v2/BINANCE/BTCUSDT`) on 1-hour candles, written as a JSON strategy document. It needs no C# and no plugin.

Engine commit used for every figure below: `0cc833dadc17d5e616a2109f1c7f184541184ab8`.

The idea is a common one. What this submission adds is the evidence around it: the same document run on three markets, a second period kept apart from the first, three fee levels, twelve one-parameter changes, and two changes I tried and rejected. One script reproduces all of those runs in the engine.

## Idea

Breakouts from a narrow range tend to travel further than breakouts from a range that is already wide. The strategy buys a new 24-hour high only when volatility is compressed and the larger trend is up, risks a fixed share of the account on each trade, and lets an ATR trail decide the exit.

| | |
| --- | --- |
| Market | Binance BTCUSDT spot, long only |
| Timeframe | 1-hour candles, evaluated at bar close |
| Sizing | 0.75% of the free USDT balance at risk per trade, order value capped at 50% of the balance |
| Starting balance | 10,000 USDT, no BTC |

## Rules

**Entry.** All four must be true at the close of a 1-hour bar, with no open position:

1. The close crosses above the highest high of the previous 24 bars (`ind.donchian`, current bar excluded).
2. The close is above the 200-bar EMA.
3. Bollinger band width (20, 2) is below its own 120-bar average: its z-score is under 0.
4. Both risk gates allow it (see below).

The order is a market buy.

**Stop.** The lowest low of the previous 24 bars minus 0.5 × ATR(14), fixed at entry and placed at the venue as a stop-market order. The same price sizes the position: quantity = 0.75% of the free balance ÷ (bar close − stop).

**Trail.** There is no profit target and no time stop. At each bar close the exit node computes R = (close − average entry price) ÷ (average entry price − initial stop).

- Trailing starts on the first bar where R is at least 1 and close − 3 × ATR(14) is above the current stop.
- From that bar on, the stop moves to close − 3 × ATR(14) at every bar close where that is higher than the current stop, whatever R is by then.
- The stop never moves down.

**Risk gates.**

- `risk.cooldown`: no new entry for 12 bars after a position closes at a loss.
- `risk.dailyLoss`: no new entry for the rest of the UTC day once the day's realised loss on the instrument reaches 2% of the free balance.
- `onlyWhenFlat`: one position at a time.

## Data

Binance spot 1-hour klines from the public archive at `data.binance.vision`, January 2023 to November 2026: 34,319 bars per market. `fetch_data.py` downloads the monthly archives, checks each against the `.CHECKSUM` file Binance publishes beside it, and writes one CSV. It uses only the Python standard library.

- Bars are stamped at their close time, in UTC. The archive gives open times, so the script adds one hour.
- Each archive has one gap, which the script reports. Nothing is filled in.
- The data is not included here. The script fetches it from the source.

SHA-256 of the CSVs I used:

| File | SHA-256 |
| --- | --- |
| `btcusdt-1h.csv` | `94c2dd7fbe0cbe205b0d5ba4cc0bb58adc43a718c70a31b5f2540b387f11c779` |
| `ethusdt-1h.csv` | `26d98a4cf9cb5154214ffe9cd793ec7bc39b6548862498f6055ef8045525e83e` |
| `solusdt-1h.csv` | `1cb6d27c7973797c2864cf17c3904d34afd65e2be664f1a6187a7e9a2329caca` |

## Reproduce the result

From the repository root, with the .NET 10 SDK and Python 3:

```sh
dotnet build

python examples/community/vahid-01-quiet-range-breakout/fetch_data.py btcusdt-1h.csv 2023-01 2026-11

dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file examples/community/vahid-01-quiet-range-breakout/instrument.json

dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-1h.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/vahid-01-quiet-range-breakout/strategy.json --catalog ./catalog

dotnet run --project src/Bytex.Cli -- backtest --config examples/community/vahid-01-quiet-range-breakout/backtest.json --output ./reports
```

The validator reports `valid (0 warnings)`. The run writes `reports/vahid-01-quiet-range-breakout/result.json`, which is the `result.json` in this directory. I ran it four times; the results were identical except for the wall-clock fields (`runStarted`, `runFinished`, `elapsedSeconds`).

## Reproduce the other tables

```sh
python examples/community/vahid-01-quiet-range-breakout/fetch_data.py ethusdt-1h.csv 2023-01 2026-11 ETHUSDT

python examples/community/vahid-01-quiet-range-breakout/fetch_data.py solusdt-1h.csv 2023-01 2026-11 SOLUSDT

python examples/community/vahid-01-quiet-range-breakout/robustness.py
```

`robustness.py` makes 36 engine runs and prints every table from "Three markets, two periods" down. It builds its own catalog and configs under `./robustness`, so `./catalog` and `./reports` are not touched. For ETHUSDT and SOLUSDT it copies `strategy.json` with only the market key changed and `instrument.json` with the symbol and size increment changed.

## Assumptions

- Fees: 0.1% maker and taker, set in `instrument.json`. This is Binance's standard spot rate without discounts.
- Entry fills: the engine default. A market buy on a bar close fills halfway from the close toward that bar's high, so every entry pays adverse slippage.
- Exit fills: all 153 exits are stop-market orders that the bar model filled at their trigger price, with no slippage recorded. A live stop can fill lower.
- Fill size is capped at 10% of the bar's volume. No fill in this run reached that cap (`participation.boundedFills` is 0).
- Bar path: `OhlcPath`. Running with `highFirst` and `lowFirst` gives the same result, because the strategy has no target that could compete with the stop inside one bar.
- Open positions are closed at the end of the data (`closePositionsAtEnd`). None was open.
- No seed is used. The run is deterministic.

## Result

Binance BTCUSDT spot. All amounts are in USDT.

| Figure | Value |
| --- | ---: |
| Period | 2023-01-01 to 2026-12-01 (UTC) |
| Orders / fills | 306 / 306 |
| Positions (all closed) | 153 |
| Winners / losers | 67 / 86 (43.8% win rate) |
| Ending balance | 11,203.53 |
| Net profit after fees | 1,203.53 (12.04%) |
| Fees paid | 1,017.42 |
| Maximum drawdown | 1,700.27 (13.78%) |
| Profit factor | 1.16 |
| Average winner / loser | 130.64 / -87.78 |
| Largest winner / loser | 939.98 / -109.86 |
| Longest losing streak | 9 trades |

This is a low-risk, low-return profile, not a strong edge. Over the same period, buying and holding BTC returned 260.6% with a 55.7% drawdown.

## What the risk rules did in this run

- **Sizing.** The 86 losing trades cost on average 1.05 times the planned 0.75%, and at most 1.24 times. The excess is entry slippage and fees, which are not part of the sized risk.
- **The 50% cap** limited 23 of the 153 entries. Those trades risked less than 0.75%.
- **The daily loss gate never closed.** The worst day lost 109.86 USDT, about 1% of the balance. With one position at a time and a 12-bar cooldown, a day rarely holds two full losses. The gate is a backstop for live running; it did not shape this result.

## Three markets, two periods

The document's own parameters, unchanged. Only the market key differs.

| Market | Period | Positions | Net return | Max drawdown | Profit factor | Buy and hold |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| BTCUSDT | 2023-01 to 2026-11 | 153 | +12.04% | 13.78% | 1.16 | +260.6% |
| BTCUSDT | 2023-01 to 2024-12 | 76 | +20.36% | 6.61% | 1.59 | +466.1% |
| BTCUSDT | 2025-01 to 2026-11 | 76 | -7.59% | 13.38% | 0.78 | -36.3% |
| ETHUSDT | 2023-01 to 2026-11 | 169 | -2.95% | 12.97% | 0.96 | +39.5% |
| ETHUSDT | 2023-01 to 2024-12 | 93 | -3.37% | 9.77% | 0.92 | +179.5% |
| ETHUSDT | 2025-01 to 2026-11 | 75 | -0.15% | 12.68% | 1.00 | -50.1% |
| SOLUSDT | 2023-01 to 2026-11 | 156 | +17.73% | 13.03% | 1.25 | +626.4% |
| SOLUSDT | 2023-01 to 2024-12 | 71 | +17.50% | 5.29% | 1.62 | +1795.0% |
| SOLUSDT | 2025-01 to 2026-11 | 84 | +0.02% | 13.03% | 1.00 | -61.7% |

What I read from it:

- The strategy made money on two of three markets and lost a little on the third. It did not work on ETHUSDT even while ETH rose 180%.
- In 2025 to 2026 the three markets fell 36% to 62%. The strategy lost 7.59% on BTCUSDT and was flat on the other two, with drawdowns near 13% on all three.
- It captured a small fraction of the rise in 2023 to 2024. A 0.75% risk budget with a stop a full day's range away keeps positions small: the median entry was 28% of the balance.

## Fee level

BTCUSDT, 2023-01 to 2026-11.

| Fee per side | Positions | Net return | Max drawdown | Profit factor |
| --- | ---: | ---: | ---: | ---: |
| 0.05% | 153 | +17.29% | 12.05% | 1.23 |
| 0.10% (as submitted) | 153 | +12.04% | 13.78% | 1.16 |
| 0.20% | 153 | +1.71% | 18.10% | 1.02 |

At 0.1% the fees are 46% of the profit before fees. At 0.2% almost nothing is left.

## One parameter changed at a time

BTCUSDT, 2023-01 to 2026-11.

| Change | Positions | Net return | Max drawdown | Profit factor |
| --- | ---: | ---: | ---: | ---: |
| None (as submitted) | 153 | +12.04% | 13.78% | 1.16 |
| Channel 16 bars | 195 | +28.83% | 14.98% | 1.27 |
| Channel 36 bars | 117 | +7.30% | 10.57% | 1.13 |
| Channel 48 bars | 83 | +8.64% | 8.12% | 1.25 |
| Trend EMA 100 | 188 | +8.46% | 10.49% | 1.10 |
| Trend EMA 300 | 144 | +20.87% | 8.82% | 1.30 |
| Trail 2 ATR | 155 | +15.63% | 12.80% | 1.20 |
| Trail 4 ATR | 147 | +12.44% | 15.00% | 1.16 |
| Trail 6 ATR | 126 | +22.81% | 16.69% | 1.31 |
| Width z-score under 0.5 | 169 | +7.92% | 13.34% | 1.09 |
| Width z-score under -0.5 | 125 | -2.29% | 11.46% | 0.96 |
| Width filter off (z-score under 11) | 160 | +9.11% | 10.12% | 1.12 |

Ten of the eleven changes are profitable, so the result does not hang on one setting. A z-score over 120 bars cannot exceed 10.91, so a limit of 11 switches the filter off.

## How the parameters were chosen, and two changes I rejected

I set the parameters as round defaults before running anything, and the submitted document still has them. After the first run I looked for improvements using 2023 to 2024 only, then checked each candidate on 2025 to 2026. By then I had seen the BTCUSDT result for 2025 to 2026 once. I had not seen ETHUSDT or SOLUSDT for that period.

| Market | Setting | Period | Positions | Net return | Max drawdown | Profit factor |
| --- | --- | --- | ---: | ---: | ---: | ---: |
| BTCUSDT | width filter off | 2023-01 to 2024-12 | 84 | +12.74% | 10.12% | 1.34 |
| BTCUSDT | width filter off | 2025-01 to 2026-11 | 76 | -4.35% | 8.48% | 0.88 |
| BTCUSDT | trail 6 ATR | 2023-01 to 2024-12 | 59 | +36.08% | 7.77% | 2.19 |
| BTCUSDT | trail 6 ATR | 2025-01 to 2026-11 | 66 | -9.91% | 16.28% | 0.69 |
| ETHUSDT | width filter off | 2023-01 to 2024-12 | 104 | -9.05% | 13.66% | 0.81 |
| ETHUSDT | width filter off | 2025-01 to 2026-11 | 78 | +5.64% | 7.83% | 1.15 |
| ETHUSDT | trail 6 ATR | 2023-01 to 2024-12 | 70 | +11.23% | 10.73% | 1.32 |
| ETHUSDT | trail 6 ATR | 2025-01 to 2026-11 | 67 | -5.30% | 13.18% | 0.85 |
| SOLUSDT | width filter off | 2023-01 to 2024-12 | 89 | +5.40% | 7.19% | 1.15 |
| SOLUSDT | width filter off | 2025-01 to 2026-11 | 95 | -12.21% | 18.40% | 0.71 |
| SOLUSDT | trail 6 ATR | 2023-01 to 2024-12 | 54 | +23.01% | 5.08% | 2.20 |
| SOLUSDT | trail 6 ATR | 2025-01 to 2026-11 | 68 | -4.05% | 15.69% | 0.86 |

**A wider trail.** With a 6 ATR trail, 2023 to 2024 improved on all three markets, on BTCUSDT from +20.36% to +36.08%. In 2025 to 2026 it was worse on all three. The gain came from the rising market, so I kept 3 ATR.

**The width filter.** In 2023 to 2024 the filter helped on all three markets. In 2025 to 2026 it helped on SOLUSDT (+0.02% against -12.21%) and hurt on BTCUSDT and ETHUSDT. The evidence for the "quiet range" part of the idea is mixed. I kept the filter because it is the idea under test, and the table lets a reviewer judge it.

## Limits

- Long only, on spot. It cannot profit from a falling market; the best it did there was to stay flat.
- 153 trades on the main market is a small sample.
- The returns depend on low fees.
- Stop fills are modelled without slippage.
- The three markets are highly correlated, so they are not three independent tests.

## Files

| File | Purpose |
| --- | --- |
| `strategy.json` | The strategy document (schema 2.0) |
| `backtest.json` | The backtest configuration |
| `instrument.json` | Binance BTCUSDT spot definition for the catalog |
| `fetch_data.py` | Downloads and verifies the candles |
| `robustness.py` | Runs the other markets, periods, fee levels and settings |
| `result.json` | The engine's result from the main run |

## AI disclosure

I used an AI coding assistant to help write the document, the scripts and this README. I built the engine, ran every command above and checked the figures against the engine's output myself.
