# Donchian breakout with ATR-expansion filter

Long-only trend breakout on BTCUSDT hourly bars. The idea: a Donchian
breakout alone buys every new high, including quiet drift breakouts that
immediately stall. This entry only takes the breakout while volatility is
expanding, measured by the z-score of ATR against its own rolling mean.

## Rules

- **Market / input:** BTCUSDT spot, 1-hour bars (`minute/60` candle series),
  evaluated on bar close.
- **Entry (all must hold):**
  - Close crosses above the prior 110-bar Donchian upper band
    (`ind.donchian`, `excludeCurrent: true`, `cond.cross` confirmed on
    bar close).
  - ATR(14) z-score over 50 bars is above 0.5 (`ind.atr` -> `ind.zscore`
    -> `cond.compare`), i.e. current ATR is at least half a standard
    deviation above its rolling mean.
  - Not in cooldown: 30 bars must pass after a losing position closes
    (`risk.cooldown`).
  - Flat (`onlyWhenFlat`); one position at a time, long only.
- **Position sizing:** risk 0.5% of balance against the stop distance
  (`riskPercent`), with a hard ceiling of 25% of balance notional
  (`maxPercentOfBalance`). The stop level fed to sizing is
  `close - 3 * ATR(14)`, computed in the graph with two `ind.math` nodes.
- **Exit (`risk.exit`):** stop 3 ATR below entry, target 3R, stop trailed
  to breakeven after 1.5R, 240-bar (10-day) time stop.

All thresholds are document parameters (`channelPeriod`, `atrPeriod`,
`atrZPeriod`, `atrZMin`, `stopAtrMult`, `riskPct`, `cooldownBars`), so a
sweep can vary them without editing the graph.

## Data

Binance spot BTCUSDT 1h klines, 2023-01-01 to 2025-12-31 UTC, 26,303 bars,
from the public Binance Vision archive
(`https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/`).
Monthly zips were concatenated and timestamps normalised to unix
milliseconds; no bars were added or removed. The normalised CSV used for
the reported run has SHA-256
`b111c0eb2c4a01c659fc6cb45fd85439e02b922618765e75ffda05288a6a8446`
(columns `timestamp,open,high,low,close,volume`, no header). Data files
themselves are not redistributed here; download them from the archive
above. The instrument is declared locally as `SIM/BTCUSDT` (spot, price
precision 2, size precision 6, maker/taker 0.001) so no venue API access
is needed to reproduce.

## Reproduce

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`, .NET SDK
10.0.405, Linux x86_64. From the repository root:

```sh
dotnet build src/Bytex.Cli -c Release
dotnet src/Bytex.Cli/bin/Release/net10.0/bytex.dll documents validate \
  --document examples/community/p3juang-donchian-atr-expansion/strategy.json

# instrument definition (btcusdt-instrument.json): CurrencyPair SIM/BTCUSDT,
# spot, quote USDT, base BTC, pricePrecision 2, sizePrecision 6,
# priceIncrement 0.01, sizeIncrement 0.000001, makerFee/takerFee 0.001
dotnet src/Bytex.Cli/bin/Release/net10.0/bytex.dll catalog add-instrument \
  --path ./catalog-btcusdt-1h --file btcusdt-instrument.json
dotnet src/Bytex.Cli/bin/Release/net10.0/bytex.dll catalog import-csv \
  --path ./catalog-btcusdt-1h --file btcusdt-1h-2023-2025.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider \
  --timestamp-format unix_ms --no-header \
  --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5

dotnet src/Bytex.Cli/bin/Release/net10.0/bytex.dll backtest \
  --config examples/community/p3juang-donchian-atr-expansion/backtest.json \
  --output ./reports
```

`backtest.json` starts with 100,000 USDT, `ohlcPath` bar execution, and a
flat percent fee model of 0.001 (0.1% of notional per fill). No parameter
overrides: the document defaults are the reported configuration.

## Results (USDT, starting balance 100,000)

Full window 2023-2025 (`result.json` in this directory):

| Figure | Value |
| --- | --- |
| Ending balance | 112,714.73 |
| Total PnL | +12,714.73 (+12.71%) |
| Positions | 104 closed (36 winners, 68 losers, win rate 34.6%) |
| Commissions | 5,086.39 |
| Max drawdown | 7,430.60 (6.44%) |
| Sharpe / Sortino | 0.73 / 1.29 |
| Profit factor | 1.39 |

Per calendar year, same configuration, each starting from 100,000 USDT:

| Window | PnL | Win rate | Max DD | Sharpe |
| --- | --- | --- | --- | --- |
| 2023 | +10,353.43 (+10.35%) | 50.0% (15/30) | 3.31% | 1.72 |
| 2024 | +2,485.17 (+2.49%) | 28.9% (11/38) | 6.44% | 0.43 |
| 2025 | -287.19 (-0.29%) | 28.6% (10/35) | 4.24% | -0.04 |

Checks a reviewer can run:

- **Determinism:** rerunning the full-window backtest reproduces every
  figure in `result.json` exactly; only `runStarted`, `runFinished` and
  `elapsedSeconds` differ.
- **Double fees:** the same run with the percent fee model at 0.002 ends
  at 107,669.50 (+7.67%, max DD 7.17%, Sharpe 0.46) — still positive, so
  the result is not carried by the fee assumption.
- **Filter ablation:** disabling the ATR-expansion filter
  (`parameterOverrides: { "atrZMin": -2 }`) ends at 109,167.47 (+9.17%,
  max DD 8.23%, 127 positions) — the filter trades less, draws down less,
  and ends higher on this data.

Honest caveats: the default parameters were selected from a small grid
(channel 20/55/110, stop 2/3 ATR, z-threshold 0/0.5) evaluated on these
same windows, so the figures are in-sample and optimistic. Buy-and-hold
BTC returned about +430% over 2023-2025; this strategy risks 0.5% per
trade and sits in cash most of the time, so it is not comparable as a
return engine — its claim is only that the volatility-expansion filter
improves a plain Donchian breakout's drawdown and fee-adjusted result on
this dataset. 2025 was slightly negative. This is a research example,
not financial advice.
