# Z-score dip buying with a loss circuit breaker

Buys short-term dips, but only dips inside a longer uptrend. The close
must sit more than two standard deviations below its 100-bar rolling
mean **while still trading above the 200-bar EMA**, so the strategy
fades noise in a rising market instead of averaging into a falling one.
A two-part circuit breaker stops it from re-entering a market that keeps
punishing the same idea.

## Trading idea

- **Market / input:** BTC/USDT spot, 1-minute bars (`SIM` in the
  submitted configuration; retarget the instrument `ref` in
  `strategy.json` to run it on a real venue's bars).
- **Entry:** z-score of the close over 100 bars below −2, **and** close
  above EMA(200), **and** both circuit-breaker gates open (below).
- **Exit:** z-score back above −0.3 (the dip has normalised), or the
  protective stop at 2 × ATR(14) below the entry bar's close, or a
  240-bar time stop. No fixed profit target: the exit is the
  normalisation itself.
- **Sizing:** risk 0.5% of the balance per trade against the ATR stop,
  hard ceiling 20% of the free balance in one position.
- **Circuit breaker:** entries stop for the rest of the UTC day once
  realised losses reach 2% of the free balance (`risk.dailyLoss`), and
  after any losing close the strategy waits 60 bars before it may enter
  again (`risk.cooldown`). Mean reversion fails by clustering — the
  third dip in an hour is usually information, not noise — so the
  breaker is part of the strategy, not decoration.

## Reproduce the run

Engine: BYTEX-TRADE/bytex at the commit this pull request is based on
(recorded in the PR description). .NET SDK 10.0.405 (`dotnet --version`).

Data (synthetic, deterministic, redistributable): the sample catalog
writer ships with the examples.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

This writes the SIM BTCUSDT instrument and 20,000 synthetic 1-minute bars.
The submitted `result.json` comes from exactly this catalog; its checksum
is recorded in the Results section below.

```sh
# from the repository root, with this directory copied to
# examples/community/hongzhi-zhao-zscore-reversion/
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/hongzhi-zhao-zscore-reversion/strategy.json
cd examples/community/hongzhi-zhao-zscore-reversion
dotnet run --project ../../../src/Bytex.Cli -- backtest --config ./backtest.json --output ./reports
```

`backtest.json` paths (`./catalog`, `./strategy.json`, `./reports`) are
relative to this directory, which is why the backtest command runs from
inside it; generate the catalog there too (the `write-sample-catalog`
command above writes `./catalog` under the current directory). Starting balance
100,000 USDT, cash account, `ohlcPath` bar execution, flat 0.1% fee on
every fill (`feeModel: percent, rate 0.001`).

To rerun on real market data instead: download Binance public 1-minute
klines for BTCUSDT (data.binance.vision), import them with
`bytex catalog import-csv` into a catalog holding the BINANCE instrument,
change the instrument `marketKey` in `strategy.json` to
`bx-market:v2/BINANCE/BTCUSDT` and the candle series in `backtest.json`
to match, then run the same two commands.

## Results

Executed 2026-12-18 with .NET SDK 10.0.405 against the sample catalog
above (20,000 bars, 2025-01-01T00:01Z to 2025-01-14T21:20Z). Figures are
from the submitted `result.json` (run `zscore-reversion-main`), never
estimated.

| Figure | Value |
| --- | --- |
| Fills | 30 (36 orders, 14 positions, all closed) |
| Final account value (USDT) | 99,307.60 (start 100,000; PnL −692.40, −0.69%) |
| Fees paid (USDT) | 558.35 |
| Maximum drawdown | 692.40 USDT (0.69%) |
| Sharpe | −11.94 |
| Profit factor / expectancy | 0.025 / −49.46 USDT per position |
| Win rate | 21.4% (3 winners, 11 losers) |
| Catalog checksum (SHA-256, bars parquet) | `360b9bab76d6ee772094f9de76ee802e5f94c6b0740561af6c1cfc764d760b93` |

Read plainly: the strategy loses a small amount on this synthetic
random-walk series. It trades rarely (14 positions in 20,000 bars), so
fees stay contained, but the dips it buys do not revert fast enough to
pay for the stop-outs — on a seeded random walk there is no mean to
revert to beyond the walk itself. The circuit breaker and cooldown keep
the drawdown at the size of the total loss rather than letting one bad
stretch compound, which is the behaviour this entry is meant to
demonstrate; the numbers are reported as run and reproduce bit for bit
from the commands above (deterministic catalog, seed 7).

## Robustness checks

The `robustness/` directory holds three extra configurations, run the
same way on 2026-12-18; their full engine outputs are submitted as
`robustness/result-half1.json`, `robustness/result-half2.json` and
`robustness/result-fees2x.json`.

- `backtest-half1.json` / `backtest-half2.json` — split-half check: the
  catalog is split into its first and second halves (`catalog-half1`,
  bars parquet SHA-256 `9df29d8409e16b6b91a62c9a5af0abc309ab93d96f630274193fd94ecba9f192`;
  `catalog-half2`, SHA-256 `22462dd37ba4643b407c84ed3298ca48d565c6ab30a75f9b9cb21abdee513fb2`).
  Dip buying is regime-sensitive, so each half is reported on its own;
  a strategy carried by one half is not presented as robust.
- `backtest-fees2x.json` — cost stress: the flat fee is doubled to 0.2%
  per fill. Dip entries cluster in fast markets where slippage is worst,
  so surviving doubled costs is a requirement, not a bonus.

| Run | Fills | Final account value (USDT) | PnL | Fees | Max drawdown | Sharpe |
| --- | --- | --- | --- | --- | --- | --- |
| half1 (bars 1–10,000) | 16 | 99,704.10 | −295.90 (−0.30%) | 279.67 | 308.97 (0.31%) | −12.67 |
| half2 (bars 10,001–20,000) | 14 | 99,602.32 | −397.68 (−0.40%) | 279.51 | 411.53 (0.41%) | −10.22 |
| fees2x (0.2% per fill) | 30 | 98,752.69 | −1,247.31 (−1.25%) | 1,113.81 | 1,247.31 (1.25%) | −15.32 |

Both halves lose a similar small amount, so neither half is carrying
the other; doubling fees roughly doubles the loss, as expected for a
strategy whose gross edge on this data is near zero. The circuit
breaker's contribution can be checked by rerunning with `dailyLossPct`
raised to 20 and `cooldownBars` set to 1 via `parameterOverrides` and
comparing drawdowns.
