# 52-week-high anchor (BTCUSDT 4h), with the tests it failed

A JSON strategy document, no C#. It comes out of a pre-registered tournament of
43 trials. It is submitted with every test that was run on it, including the
tests it fails.

## Idea
George and Hwang (2004) found that stocks near their 52-week high keep
outperforming. Their explanation is that investors anchor on that high and
under-react to news that pushes the price toward it. This document tests the
same anchor on bitcoin.

- **Market:** Binance spot BTCUSDT, 4-hour candles.
- **H:** the highest high of the last 2190 bars (365 days), current bar excluded (`level.range`).
- **Entry:** while flat, a close at or above 0.7 x H buys at market.
- **Exit:** a close below 0.6 x H sells the whole position at market.
- **Sizing and risk:** long only, one position at a time, 95% of free USDT per entry.
  The exit band works as the stop. The validator reports no warnings.

The three numbers are parameters (`N`, `enterAt`, `exitAt`), so a backtest
search can vary them.

## Reproduce
All commands run from the repository root. The data comes from Binance's public
archive, and every monthly file is checked against the SHA-256 that Binance
publishes.

```sh
python3 examples/community/lavinialencar-high-anchor/fetch_binance.py --symbol BTCUSDT --interval 4h --start 2018-01 --end 2026-11 --out community-data
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./community-data/catalog --venue BINANCE --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./community-data/catalog --file community-data/BTCUSDT-4h.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/lavinialencar-high-anchor/strategy.json --catalog ./community-data/catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/lavinialencar-high-anchor/backtest.json
```

- **Data:** 19,520 bars from 2018-01-01 00:00 to 2026-11-30 20:00 UTC.
  The CSV's SHA-256 is `f91f8916e5ccb3b0b32dbc87da8a133fabbd401d317fd2ef9949ea34446e65cb`.
- **Engine:** 1.0.1 (commit `1aa9c57`), the instrument's own fees (0.1% taker), `barExecution: ohlcPath`, 100,000 USDT.
  On 1.0.1 a candle-close market fill sits halfway between the close and the bar's high (buy) or low (sell).
  See "Engine version" at the end.
- **Check:** `python3 examples/community/lavinialencar-high-anchor/reference_replay.py community-data/BTCUSDT-4h.csv high-anchor reports/lavinialencar-high-anchor/result.json`
  replays the rule in plain Python with no engine code. All 12 fills match the
  engine on side, time and price, and the ending equity matches to the cent.
  Add `close` as a fourth argument to replay the 0.11.0 rule (fill at the close);
  it matches the 0.11.0 run the same way.

## What `result.json` shows
| Figure | Value |
|---|---|
| Ending balance | 565,410.66 USDT (+465.41%) |
| Positions | 6 closed (3 winners, 3 losers) |
| Fees | 3,939.96 USDT |
| Max drawdown (engine) | 57.65% |
| Profit factor | 2.63 |

| Entry | Price | Exit | Price | Return |
|---|---|---|---|---|
| 2019-05-11 | 6,595.18 | 2019-09-24 | 8,083.89 | +22.6% |
| 2020-02-06 | 9,824.72 | 2020-03-08 | 8,214.69 | -16.4% |
| 2020-05-07 | 9,906.96 | 2021-05-19 | 37,516.50 | +278.7% |
| 2021-08-09 | 45,989.26 | 2022-01-07 | 40,964.56 | -10.9% |
| 2023-04-11 | 30,272.98 | 2026-02-03 | 73,940.25 | +144.2% |
| 2026-10-10 | 83,047.48 | 2026-11-20 | 58,168.50 | -30.0% |

Over the whole history it beats holding bitcoin. From the daily marked equity,
its Sharpe is 0.68 against 0.59 for buy and hold, CAGR is 21.4% against 18.2%,
and the worst drawdown is 57.4% against 81.2%.

## Why that figure should not be trusted
Two pre-registrations fixed
the families, the grids, the tests and the pass rule before anything ran. Each was a git commit made
before its run; the commits, code and raw results of that run (engine 0.11.0) are in
[lavinialencar/overfit-check](https://github.com/lavinialencar/overfit-check). The tournament was then rerun
unchanged on engine 1.0.1. The figures below are from 1.0.1; both runs are tabulated in [EVIDENCE.md](EVIDENCE.md).

- **Round 1:** 31 trials in three families: EMA trend, Donchian breakout, and
  EMA trend with a volatility brake.
- **Round 2:** this family, 12 trials. N is 1080 or 2190 bars, the entry band is
  10%, 20% or 30% under the high, and the exit band sits 0 or 10 points lower.

Pass rule, written in advance:
1. Tournament PBO below 0.5.
2. Deflated Sharpe above 0.95.
3. Walk-forward beats buy and hold on the same windows.
4. Still profitable at 2x fees.

| Test (all 43 trials counted) | Result | Pass? |
|---|---|---|
| PBO, CSCV over 16 blocks and 12,870 splits | 0.42 for the tournament, 0.72 inside this family | yes (tournament), no (family) |
| Deflated Sharpe, N = 43 | 0.282; the best of 43 noise trials would show a Sharpe of 0.87 | **no** |
| Walk-forward (train 3 years, test 6 months, 12 folds, 2021-2026) | Sharpe 0.00 and CAGR -7.4%, against 0.50 and 13.0% for buy and hold | **no** |
| Fees at 1x, 2x and 3x | +465.4%, +459.4%, +453.4% | yes |
| Bootstrap of CAGR (stationary, 20-day blocks, 5,000 draws) | 5th percentile -5.9%, median 21.5%, 95th percentile 59.3% | wide |
| Held-back market: ETHUSDT, rule unchanged | +503.0%, Sharpe 0.67 against 0.53 for holding ETH | yes |
| Fill at the next bar's open instead of the 1.0.1 candle-close fill | +11.6% on the ending balance (630,943 against 565,411 USDT) | the fill model moves the result more than the fee level |

**Verdict: FAIL.** The full-history result rests on 6 trades, and two of them
(2020-21 and 2023-26) make almost all of the profit. Its Sharpe of 0.68 is below the 0.87 that the luckiest of 43
noise trials would be expected to show. When the parameters are chosen only from past data, the family earns
nothing (Sharpe 0.00, CAGR -7.4%), and the trial chosen in the last fold is still this one,
which lost 28.6% in that fold's test window. The family's PBO of 0.72 says the
"best" band moves around: what looked best in-sample was usually below the
median out of sample.

On engine 0.11.0, round 1 found something sturdier: "hold while the close is above
EMA(n)" walk-forwarded to a Sharpe of 0.80 against 0.50 for buy and hold when the
pick was made only among its seven variants. That result does not survive 1.0.1.
With the halfway fill the same selection walk-forwards to 0.49 against 0.50, and
picking among all 31 round 1 trials gives 0.19. The EMA rules trade often (median
288 positions per trial, against 6 here), so they pay the new fill on every round
trip. On 1.0.1 no family and no pooled selection beats buy and hold out of sample.
The EMA rule also duplicates #2077, so it is reported here and not submitted. All
43 trials, the fold-by-fold picks and the bootstrap tables for both engine
versions are in [EVIDENCE.md](EVIDENCE.md).

## Notes for a reviewer
- **Drawdown figures** in this README come from the daily equity curve.
  `MaxDrawdownPercent` can understate drawdown on curves that grow a lot
  (#60). For this run the engine and the curve agree (57.65% and 57.4%).
- **`result.json` and CI:** on 1.0.1, `ShippedExampleTests` passes on
  `strategy.json`, `backtest.json` and `result.json`. The failure described
  in #4 is fixed in that release.
- **Engine version:** this entry was first submitted with a 0.11.0 run, where
  candle-close fills happened at the close: +531.53% ending balance, Sharpe 0.71,
  deflated Sharpe 0.856, family walk-forward Sharpe 0.34. On 1.0.1 every trial
  opens and closes the same positions; only the fill prices moved. The verdict
  is FAIL on both versions. The 0.11.0 record is kept in [EVIDENCE.md](EVIDENCE.md).
