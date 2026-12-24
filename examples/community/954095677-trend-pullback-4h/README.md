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
| **Conservative (official entry, `strategy.json`)** | 25% of balance | **+103.49%** | 3.71% | 4.62 | 1.43 |
| Optional amplified (`strategy-amplified-cap35.json`, not official entry) | 35% of balance | +139.52% | 3.65% | 4.43 | 1.42 |
| Previous version v3 (conservative cap 25, for comparison) | 25% of balance | +94.57% | 4.06% | 3.73 | 1.32 |

Same entries, same exits, same 87 trades — only the cap differs, so gains
**and losses scale up together** (2022 bear-year loss -17,319 USDT at cap 25
vs -24,393 USDT at cap 35; commissions 68,402 -> 98,041 USDT, +43%). The
amplified version is not a better signal. 87 trades is a small sample:
these figures are in-sample estimates, not a promise of live results.

## Update (2026-12-24): v4 — two added gates

Same strategy, two entry gates added after testing whether methods that the
Engine cannot express directly (volatility-target sizing, an efficiency-ratio
filter) could be approximated with existing Engine nodes. Each approximation
was run in the Engine on the same real data, neighbourhood-checked, and only
kept because it beat v3:

- **Extreme-volatility gate: ATR(14) / close < 3%** (no entry when 4h ATR
  exceeds 3% of price). Alone: +98.63% / drawdown 2.88% (2.75/3.25/3.5%
  neighbourhood +98.75/+97.88/+96.05 — a plateau, not a point optimum).
- **Directional-efficiency gate: CMO(48) > 0** (Chande Momentum Oscillator;
  signed share of up-moves vs total movement over 48 bars must be positive).
  Alone: +101.19% / PF 4.41 (threshold -5/+5 neighbourhood +97.46/+99.67).
- Combined v4: **+103.49% / max drawdown 3.71% / PF 4.62 / Sharpe 1.43 /
  87 positions**, vs v3 +94.57% / 4.06% / PF 3.73 / Sharpe 1.32 /
  96 positions on identical data, fees and starting balance. The 2022
  bear-year loss narrowed from -29,660 to -17,319 USDT. Neighbourhood
  variants (CMO threshold -5/+5, volatility gate 2.75%) give
  +101.58/+101.88/+102.54%.
- Honest caveat: trades fall 96 -> 87, so the sample is even smaller and
  statistical significance is limited; PF 4.62 on 87 trades likely
  overstates the true edge. v3 figures are kept in the tables above/below
  for comparison.

## Previous update (2026-12-23): v3, improved version of the same strategy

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
5. ATR(14) / close < 3% — no entry in extreme volatility.
6. CMO(48) > 0 — net directional efficiency over 48 bars is positive.
7. Cooldown: 30 bars since the last position closed.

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

- Orders 179, positions 87 (all closed), win rate 47.1% (41W / 46L)
- Starting 1,000,000 USDT -> ending 2,034,921.77 USDT (+103.49%)
- Realized PnL +1,034,921.77 USDT, commissions 68,401.61 USDT
  (6.2% of gross profit)
- Max drawdown 54,738.61 USDT (3.71%), Sharpe 1.43, profit factor 4.62

Realized PnL by close year (Engine positions):

| Year | Positions | PnL (USDT) |
|---|---|---|
| 2020 | 12 | +198,583 |
| 2021 | 12 | +242,160 |
| 2022 | 8 | -17,319 |
| 2023 | 13 | +238,451 |
| 2024 | 16 | +165,078 |
| 2025 | 12 | +132,950 |
| 2026 | 14 | +75,017 |

## Stress tests and honest notes

Offline cross-checks (independent Python simulator, next-bar-open fills;
absolute numbers differ from the Engine, used for relative robustness):

- 2x fees plus 0.10%/side slippage: still positive, PF 1.91.
- Stop-exit slippage 5bp / 10bp: PF 2.44 / 2.36.
- Delayed entry by one bar: PF falls to 1.56 — the strategy is sensitive
  to execution timing; live fills will be worse than signal-close fills.
- Monte Carlo (1,000 reshuffles of the trade sequence): median max
  drawdown 4.05%, 95th percentile 6.54%. Randomly dropping 10% of trades
  keeps expectancy strongly positive, but PF 4.62 on 87 trades (v4; v3 was
  PF 3.73 on 96 trades) is a small-sample estimate and likely overstates
  the true edge.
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
- 2022 (bear year) still loses (-17,319 USDT, 8 positions; v3 lost
  -29,660 USDT). Bear-market
  gates strong enough to fix 2022 cost more bull-market profit than they
  saved, so the loss is disclosed rather than tuned away.
## Two sizing versions of the same signal (read this before comparing returns)

The entry/exit signal above is one strategy. It can be run at different
position caps, and the headline return changes a lot while the signal does
not change at all. Both versions below were run in the Engine on the same
real data, same 87 positions, same fees:

| Version | Position cap | Return | Max drawdown | PF | Sharpe | 2022 PnL | Commissions |
|---|---|---|---|---|---|---|---|
| **Conservative (submitted, `strategy.json`)** | 25% of balance | **+103.49%** | 3.71% | 4.62 | 1.43 | -17,319 USDT | 68,402 USDT |
| Optional amplified (`strategy-amplified-cap35.json`, not official entry) | 35% of balance | +139.52% | 3.65% | 4.43 | 1.42 | -24,393 USDT | 98,041 USDT |
| Previous version v3 (conservative cap 25, for comparison) | 25% of balance | +94.57% | 4.06% | 3.73 | 1.32 | -29,660 USDT | 72,217 USDT |

What this means, plainly:

- The amplified version is **not a better signal**. Same entries, same
  exits, same 87 trades — only the position size is bigger, so gains
  **and losses scale up together**: at cap 35 the 2022 bear-year loss
  grows from -17,319 to -24,393 USDT and commissions rise about 43%
  (68,402 -> 98,041 USDT).
- Max drawdown does not rise in proportion in this particular backtest
  path (3.71% -> 3.65% at cap 35). That is a path / compounding effect of
  this sample, **not evidence that bigger positions are safer**; in a
  worse path the amplified version's drawdown and losses would be
  correspondingly larger.
- The official entry therefore keeps the **conservative cap 25**
  `strategy.json` and reports **+103.49%**. The cap-35 version is included
  as `strategy-amplified-cap35.json` (identical except
  `maxPercentOfBalance` 25 -> 35, plus its name/description labelling it
  optional amplified, not the official entry) so reviewers can run both
  files side by side; both files were re-run in the Engine exactly as
  submitted and reproduce +103.49% / 3.71% / PF 4.62 / 87 positions
  (cap 25) and +139.52% / 3.65% / PF 4.43 / 87 positions (cap 35), so
  nobody mistakes position-size amplification for signal improvement.
- The long 2020-2026 window includes strong BTC trend years, so the
  headline return is not comparable to shorter-window entries. Past
  backtest performance is not a promise of live results.

## AI assistance disclosure

This strategy was developed with AI assistance (strategy design, parameter
validation, backtest analysis and this README). All figures above come from
running the submitted document in the Bytex Engine on the real data
described; stress-test figures are labelled as offline cross-checks.
