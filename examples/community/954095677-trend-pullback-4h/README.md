# Trend pullback 4h (real data)

Long-only BTC trend-pullback strategy document (Engine version 2 JSON, no C#),
backtested on real OKX BTC-USDT 4-hour bars, 2020-01-01 to 2026-12-19
(15,265 bars).

## Two sizing versions — at a glance

One signal, two position sizes, both files in this folder. **The official
entry is `strategy.json`, the conservative cap-25 version.**
`strategy-amplified-cap35.json` is the same signal with only the position
cap raised to 35% — included so reviewers can run it directly, labelled
optional amplified, **not** the official entry (details in "Two sizing
versions of the same signal" below).

| Version | Position cap | Return | Max drawdown | PF | Sharpe |
|---|---|---|---|---|---|
| **Conservative (official entry, `strategy.json`)** | 25% of balance | **+94.57%** | 4.06% | 3.73 | 1.32 |
| Optional amplified (`strategy-amplified-cap35.json`, not official entry) | 35% of balance | +130.52% | 4.02% | 3.76 | 1.34 |
| Position-amplified (disclosed figure only, no file) | 40% of balance | +143.54% | 4.47% | 3.76 | — |

Same entries, same exits, same 96 trades — only the cap differs, so gains
**and losses scale up together** (2022 bear-year loss -29,660 USDT at cap 25
vs -37,376 USDT at cap 35; commissions +43%). The amplified version is not
a better signal.

## Update (2026-12-23): improved version of the same strategy

This is the same strategy idea, re-tuned after seven rounds of validation
(each candidate change was run in the Engine on the same real data and only
kept if it clearly beat the previous version; neighbourhood parameters were
checked so no adopted value is an isolated optimum). Changes vs the first
submitted version:

- Pullback band: close within +/-1% of EMA(20) -> **+/-1.5%**
- ADX gate: >25 -> **>22** (22/23/24 neighbourhood all strong)
- Added long-trend gate: **close above SMA(300)** (240-360 neighbourhood
  stable; a daily-trend filter expressed in 4h bars, since the Engine
  document runs on one 4h series)
- Trailing stop: 3.0xATR -> **2.75xATR** (2.5/2.75/3.0 all beat the original)
- Time stop: 240 bars -> **90 bars** (80-100 bar plateau)
- Unchanged: SMA(50)/EMA(200) gates, Supertrend (10, x3), 1.5xATR initial
  stop, 30-bar cooldown, risk 1% per trade capped at 25% of balance.

Engine result improved from +53.13% / max drawdown 5.53% / PF 2.39 /
Sharpe 0.89 (84 positions) to **+94.57% / 4.06% / PF 3.73 / Sharpe 1.32
(96 positions)** on identical data, fees and starting balance.

Ideas tested and rejected on evidence (not in the submitted document):
daily EMA200/SMA1200 bear gates, ATR-normalised pullback band, pullback
confirmation entries, partial profit-taking, breakeven stops, ADX upper
bounds, DI/ADX-rising filters, volume and ATR-percentile filters,
asymmetric cooldowns, loss-streak circuit breakers, EMA200-slope gates.
Most cut bull-market winners more than bear-market losses.

## Idea

The shipped EMA-cross example churns fees on 1-minute bars. This entry trades
4-hour bars only when the trend gates agree, buys the pullback to the EMA
instead of chasing a cross, and then stays out for 30 bars after every exit.
Candidate families were validated on the same real data with the same fees
before choosing this synthesis; weaker variants were discarded on evidence.

## Entry (all must hold, evaluated on bar close)

1. Close above SMA(50), above EMA(200) and above SMA(300) — trend filters.
2. Supertrend (10, x3) direction is up.
3. ADX(14) > 22 — a trend worth paying fees for.
4. Close within +/-1.5% of EMA(20) — a pullback, not a chase.
5. Cooldown: 30 bars since the last position closed.

## Exit and risk

- Initial stop 1.5xATR(14) below entry; no fixed target — the stop trails
  2.75xATR behind price (never loosens) so trends can run; 90-bar time stop.
- Sizing: risk 1% of balance per trade, position capped at 25% of balance.
- Long only, one position at a time.

## Data

Real market data, no subscription: OKX public history-candles API,
`instId=BTC-USDT&bar=4H`, paginated with `after`, 15,265 bars from
2020-01-01T00:00Z to 2026-12-19T00:00Z. CSV sha256
`9f14a7cd68e367045c89e540689c1d6f3a183e85b58a0fd6e4cd44591f353ff3`
(columns timestamp,open,high,low,close,volume; unix_ms).
Instrument: `bx-market:v2/SIM/BTCUSDT` spot, price precision 2, size
precision 6, maker/taker fee 0.1% (same spec as
`examples/Bytex.Examples/TestData.cs`).

## Reproduce

Engine commit `a0e400c`, .NET SDK 10.0.100, Ubuntu 24.04.

```sh
# fetch bars.csv from OKX history-candles (BTC-USDT, 4H) as above
dotnet run --project src/Bytex.Cli -- catalog add-instrument -p ./catalog -f instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv -p ./catalog -f bars.csv -k bars \
  -i bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/954095677-trend-pullback-4h/strategy.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/954095677-trend-pullback-4h/backtest.json \
  --output ./reports
```

`backtest.json` paths (`./catalog`, `./strategy.json`) are relative to the
working directory holding them.

## Result (checkable figures, USDT)

From `result.json` (the Engine's own output for this updated version):

- Orders 197, positions 96 (all closed), win rate 43.8% (42W / 54L)
- Starting 1,000,000 USDT -> ending 1,945,722.80 USDT (+94.57%)
- Realized PnL +945,722.80 USDT, commissions 72,216.94 USDT
  (7.1% of gross profit)
- Max drawdown 56,023.90 USDT (4.06%), Sharpe 1.32, profit factor 3.73

Realized PnL by close year (Engine positions):

| Year | Positions | PnL (USDT) |
|---|---|---|
| 2020 | 14 | +188,840 |
| 2021 | 14 | +216,325 |
| 2022 | 9 | -29,659 |
| 2023 | 13 | +226,888 |
| 2024 | 18 | +151,556 |
| 2025 | 12 | +129,142 |
| 2026 | 16 | +62,631 |

## Stress tests and honest notes

Offline cross-checks (independent Python simulator, next-bar-open fills;
absolute numbers differ from the Engine, used for relative robustness):

- 2x fees plus 0.10%/side slippage: still positive, PF 1.91.
- Stop-exit slippage 5bp / 10bp: PF 2.44 / 2.36.
- Delayed entry by one bar: PF falls to 1.56 — the strategy is sensitive
  to execution timing; live fills will be worse than signal-close fills.
- Monte Carlo (1,000 reshuffles of the trade sequence): median max
  drawdown 4.05%, 95th percentile 6.54%. Randomly dropping 10% of trades
  keeps expectancy strongly positive, but PF 3.73 on 96 trades is a
  small-sample estimate and likely overstates the true edge.
- Concentration: the best 5 trades are 58.3% of total profit. Removing
  them still leaves +39.42% and PF 2.14 (Engine figures), but returns
  depend on a minority of large trend trades, as trend following does.
- Walk-forward: fixed parameters earn less out of sample than in sample
  (efficiency ratio about 0.61); every out-of-sample year tested stayed
  positive, but the edge decays and should not be extrapolated at the
  in-sample rate.
- Cross-asset check: the same logic and parameters on real OKX ETH-USDT
  4h bars give +8.59% / PF 1.20 — same sign, much weaker. The edge is
  partly BTC-specific.
- 2022 (bear year) still loses (-29,659 USDT, 9 positions). Bear-market
  gates strong enough to fix 2022 cost more bull-market profit than they
  saved, so the loss is disclosed rather than tuned away.
## Two sizing versions of the same signal (read this before comparing returns)

The entry/exit signal above is one strategy. It can be run at different
position caps, and the headline return changes a lot while the signal does
not change at all. Both versions below were run in the Engine on the same
real data, same 96 positions, same fees:

| Version | Position cap | Return | Max drawdown | PF | Sharpe | 2022 PnL | Commissions |
|---|---|---|---|---|---|---|---|
| **Conservative (submitted, `strategy.json`)** | 25% of balance | **+94.57%** | 4.06% | 3.73 | 1.32 | -29,660 USDT | 72,217 USDT |
| Optional amplified (`strategy-amplified-cap35.json`, not official entry) | 35% of balance | +130.52% | 4.02% | 3.76 | 1.34 | -37,376 USDT | 103,167 USDT |
| Position-amplified (disclosed figure only, no file) | 40% of balance | +143.54% | 4.47% | 3.76 | — | — | — |

What this means, plainly:

- The amplified versions are **not a better signal**. Same entries, same
  exits, same 96 trades, PF/Sharpe almost unchanged — only the position
  size is bigger, so gains **and losses scale up together**: at cap 35 the
  2022 bear-year loss grows from -29,660 to -37,376 USDT and commissions
  rise about 43% (72,217 -> 103,167 USDT).
- Max drawdown does not rise in proportion in this particular backtest
  path (4.06% -> 4.02% at cap 35, 4.47% at cap 40). That is a path /
  compounding effect of this sample, **not evidence that bigger positions
  are safer**; in a worse path the amplified version's drawdown and losses
  would be correspondingly larger.
- The official entry therefore keeps the **conservative cap 25**
  `strategy.json` and reports **+94.57%**. The cap-35 version is included
  as `strategy-amplified-cap35.json` (identical except
  `maxPercentOfBalance` 25 -> 35, plus its name/description labelling it
  optional amplified, not the official entry) so reviewers can run both
  files side by side; it was re-run in the Engine from that exact file and
  reproduces +130.52% / 4.02% max drawdown / PF 3.76 / 96 positions. The
  cap-40 figure is disclosed only, with no file, so nobody mistakes
  position-size amplification for signal improvement.
- The long 2020-2026 window includes strong BTC trend years, so the
  headline return is not comparable to shorter-window entries. Past
  backtest performance is not a promise of live results.

## AI assistance disclosure

This strategy was developed with AI assistance (strategy design, parameter
validation, backtest analysis and this README). All figures above come from
running the submitted document in the Bytex Engine on the real data
described; stress-test figures are labelled as offline cross-checks.
