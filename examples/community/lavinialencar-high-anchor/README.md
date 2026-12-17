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
- **Engine:** commit `a0e400c`, the instrument's own fees (0.1% taker), `barExecution: ohlcPath`, 100,000 USDT.
- **Check:** `python3 examples/community/lavinialencar-high-anchor/reference_replay.py community-data/BTCUSDT-4h.csv high-anchor reports/lavinialencar-high-anchor/result.json`
  replays the rule in plain Python with no engine code. All 12 fills match the
  engine on side, time and price, and the ending equity matches to the cent.

## What `result.json` shows
| Figure | Value |
|---|---|
| Ending balance | 631,529.08 USDT (+531.53%) |
| Positions | 6 closed (3 winners, 3 losers) |
| Fees | 4,297.08 USDT |
| Max drawdown (engine) | 56.74% |
| Profit factor | 2.74 |

| Entry | Price | Exit | Price | Return |
|---|---|---|---|---|
| 2019-05-11 | 6,578.71 | 2019-09-24 | 8,367.78 | +27.2% |
| 2020-02-06 | 9,786.88 | 2020-03-08 | 8,280.11 | -15.4% |
| 2020-05-07 | 9,863.93 | 2021-05-19 | 38,700.00 | +292.3% |
| 2021-08-09 | 45,930.01 | 2022-01-07 | 41,319.11 | -10.0% |
| 2023-04-11 | 30,115.95 | 2026-02-03 | 74,935.00 | +148.8% |
| 2026-10-10 | 82,988.36 | 2026-11-20 | 58,558.66 | -29.4% |

Over the whole history it beats holding bitcoin. From the daily marked equity,
its Sharpe is 0.71 against 0.59 for buy and hold, CAGR is 23.0% against 18.2%,
and the worst drawdown is 56.5% against 81.2%.

## Why that figure should not be trusted
Two pre-registrations fixed
the families, the grids, the tests and the pass rule before anything ran. Each was a git commit made
before its run; the commits, code and raw results are in
[lavinialencar/overfit-check](https://github.com/lavinialencar/overfit-check).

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
| PBO, CSCV over 16 blocks and 12,870 splits | 0.44 for the tournament, 0.88 inside this family | yes (tournament), no (family) |
| Deflated Sharpe, N = 43 | 0.856; the best of 43 noise trials would show a Sharpe of 0.35 | **no** |
| Walk-forward (train 3 years, test 6 months, 12 folds, 2021-2026) | Sharpe 0.34 and CAGR 6.1%, against 0.50 and 13.0% for buy and hold | **no** |
| Fees at 1x, 2x and 3x | +531.5%, +524.8%, +518.2% | yes |
| Bootstrap of CAGR (stationary, 20-day blocks, 5,000 draws) | 5th percentile -4.2%, median 23.0%, 95th percentile 60.7% | wide |
| Held-back market: ETHUSDT, rule unchanged | +572.2%, Sharpe 0.70 against 0.53 for holding ETH | yes |
| Fill at the next bar's open instead of the signal close | -0.10% on the ending balance | negligible |

**Verdict: FAIL.** The full-history result rests on 6 trades, and two of them
(2020-21 and 2023-26) make almost all of the profit. The deflated Sharpe cannot tell it apart from the luckiest of 43
tries. When the parameters are chosen only from past data, the family earns
less than holding bitcoin, and the trial chosen in the last fold is this one,
which lost 28.1% in that fold's test window. The family's PBO of 0.88 says the
"best" band moves around: what looked best in-sample was usually below the
median out of sample.

Round 1 found something sturdier. "Hold while the close is above EMA(n)"
walk-forwards to a Sharpe of 0.80 against 0.50 for buy and hold when the
pick is made only among its seven variants. Picking among all 31 round 1
trials drops that to 0.42, the n inside it is noise (family PBO 0.73), and the rule duplicates #2077, so it is
reported here and not submitted. All 43 trials, the fold-by-fold picks and the
bootstrap tables are in [EVIDENCE.md](EVIDENCE.md).

## Notes for a reviewer
- **Drawdown figures** in this README come from the daily equity curve.
  `MaxDrawdownPercent` can understate drawdown on curves that grow a lot
  (#60). For this run the engine and the curve agree (56.74% and 56.5%).
- **`result.json` and CI:** the file is required by `examples/community/README.md`,
  and `ShippedExampleTests` currently fails on it (#4, fix proposed in #5).
  Locally, `strategy.json` and `backtest.json` pass that test. Only
  `result.json` fails, with the error #4 describes.
