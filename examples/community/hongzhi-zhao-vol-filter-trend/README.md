# Volatility-filtered EMA trend

Long-only trend following on 1-minute BTC/USDT bars that refuses to trade
when the market is either too quiet to pay its own fees or too wild for a
stop distance to mean anything. An EMA crossover is necessary but not
sufficient: the crossover only becomes an entry while realised volatility,
measured as ATR(14) divided by price, sits inside a band.

## Trading idea

- **Market / input:** BTC/USDT spot, 1-minute bars (`SIM` in the submitted
  configuration; retarget the instrument `ref` in `strategy.json` to run it
  on a real venue's bars).
- **Entry:** fast EMA (20) crosses above slow EMA (100) at the bar close,
  **and** `0.0004 < ATR(14)/close < 0.008`, **and** the day's realised loss
  is still under 2% of the free balance.
- **Exit:** protective stop 1.5 × ATR below the entry bar's close, target
  2R, stop trailed to breakeven after 1R; a downward EMA cross closes the
  position immediately.
- **Sizing:** risk 0.5% of the balance per trade against the ATR stop,
  with a hard ceiling of 25% of the free balance in one position.
- **Risk rules:** one position at a time (`onlyWhenFlat`), daily
  realised-loss circuit breaker at 2% of balance (UTC day).

The volatility band is the point of the strategy. Below the band, a
1-minute crossover's expected move is smaller than round-trip fees and
slippage, so the strategy stands aside instead of donating the spread.
Above the band, the same ATR stop that sizes the position is so wide that
"risk 0.5%" buys a position whose behaviour is dominated by single-bar
noise; the ceiling and the band together keep that case out.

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
# examples/community/hongzhi-zhao-vol-filter-trend/
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/hongzhi-zhao-vol-filter-trend/strategy.json
cd examples/community/hongzhi-zhao-vol-filter-trend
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
from the submitted `result.json` (run `vol-filter-trend-main`), never
estimated.

| Figure | Value |
| --- | --- |
| Fills | 288 (348 orders, 108 positions, all closed) |
| Final account value (USDT) | 96,013.04 (start 100,000; PnL −3,986.96, −3.99%) |
| Fees paid (USDT) | 5,283.98 |
| Maximum drawdown | 4,169.55 USDT (4.17%) |
| Sharpe | −16.95 |
| Profit factor / expectancy | 0.357 / −36.92 USDT per position |
| Win rate | 33.3% (36 winners, 72 losers) |
| Catalog checksum (SHA-256, bars parquet) | `360b9bab76d6ee772094f9de76ee802e5f94c6b0740561af6c1cfc764d760b93` |

Read plainly: on this synthetic random-walk series the strategy loses
money, and fees (5,283.98 USDT) exceed the gross loss. A seeded random
walk has no persistent trend for a crossover to harvest, so the result
mostly measures cost drag — which is exactly what the volatility band is
meant to reduce, and on this data it does not reduce it enough. The
numbers are reported as run; rerunning the commands above reproduces
them bit for bit (deterministic catalog, seed 7).

## Robustness checks

The `robustness/` directory holds three extra configurations, run the
same way on 2026-12-18; their full engine outputs are submitted as
`robustness/result-half1.json`, `robustness/result-half2.json` and
`robustness/result-fees2x.json`.

- `backtest-half1.json` / `backtest-half2.json` — split-half check: the
  catalog is split into its first and second halves (`catalog-half1`,
  bars parquet SHA-256 `9df29d8409e16b6b91a62c9a5af0abc309ab93d96f630274193fd94ecba9f192`;
  `catalog-half2`, SHA-256 `22462dd37ba4643b407c84ed3298ca48d565c6ab30a75f9b9cb21abdee513fb2`)
  and the strategy must not depend on one half carrying the other.
- `backtest-fees2x.json` — cost stress: the flat fee is doubled to 0.2%
  per fill. A 1-minute strategy that only works at 0.1% has no margin
  for slippage, so this run is part of the submission, not an afterthought.

| Run | Fills | Final account value (USDT) | PnL | Fees | Max drawdown | Sharpe |
| --- | --- | --- | --- | --- | --- | --- |
| half1 (bars 1–10,000) | 159 | 97,747.20 | −2,252.80 (−2.25%) | 2,742.47 | 2,341.54 (2.34%) | −22.10 |
| half2 (bars 10,001–20,000) | 128 | 98,094.69 | −1,905.31 (−1.91%) | 2,571.55 | 2,015.26 (2.02%) | −12.26 |
| fees2x (0.2% per fill) | 282 | 90,961.83 | −9,038.17 (−9.04%) | 10,291.86 | 9,158.87 (9.16%) | −28.45 |

Both halves lose at a similar rate, so the main result is not one half
carrying the other — the loss is consistent, and doubling fees roughly
doubles it. That is the honest robustness verdict for this dataset: the
entry logic is not the bottleneck, transaction costs on 1-minute bars
are. (Half1 ends with one position still open, 0.353306 BTC; its account
value above marks that position in, while its USDT cash balance alone
is 73,308.09.)
