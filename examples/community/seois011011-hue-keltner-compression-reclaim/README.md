# Keltner compression reclaim

A long-only **volatility-compression** entry: price only qualifies while the
Bollinger band width is in the bottom tail of its own recent distribution, and
the entry itself is a close reclaiming the Keltner middle line from below. One
squeeze, one entry, one stop under the range low, then the trade is left to a
2R target, a breakeven trail after 1R, or a time stop.

## The idea

Compression is a statement about the *distribution* of volatility, not about a
single reading of it. A Bollinger width of 80 USDT says nothing on its own - the
same width is ordinary in a quiet hour and extreme in a busy one. So the width is fed
into a z-score over the last 60 bars and the entry needs **z < -1.0**: the bands
are tighter than roughly 84% of the last hour.

That alone is not a trade - a market can sit compressed for hours. The entry
needs a direction taken back out of the compression: the close has to cross
**above the Keltner middle line** (an EMA of the same period, offset by 1.5 ATR).
The Keltner middle moves with volatility, so "back above it" is the first sign
the compressed range is being left upward rather than sideways.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (the repository's synthetic sample
  instrument - see *Data* below).
- Candle series: `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` - 1-minute
  bars, evaluated at bar close.
- Long only, one position at a time (`onlyWhenFlat: true`), flat between trades.

## Entry

Every node in the graph is one of these five, and `cond.all` requires all of
them:

| Node | Type | Condition |
| --- | --- | --- |
| `compression` | `ind.zscore` over `bb:width`, period 60 | band width z-score |
| `squeezed` | `cond.compare` | width z-score **< -1.0** |
| `reclaim` | `cond.cross`, `confirm: barClose` | close crosses **above** the Keltner middle (20, 1.5 ATR) |
| `cooldown` | `risk.cooldown` (60 bars, after any close) | holds entry back for an hour after a position closes |
| `window` | `flow.gate` | passes only when all of the above hold |

The reclaim is compared at the bar close, so a crossing that happens and
reverses inside one minute does not fire.

## Exit and risk

`risk.exit` owns the position it is handed by `act.order`:

- **Stop**: the range low of the previous 120 bars (`level.range` with
  `excludeCurrent`, so a fresh low on the entry bar is not the stop). Structural,
  not a fixed distance - and the same price is wired into the order's `stop`
  input, so the size is measured from the *same* stop the position actually gets.
- **Target**: 2R.
- **Trail**: after 1R in profit the resting stop moves to breakeven and never
  loosens again.
- **Time stop**: 180 bars (3 hours). A compressed range that has not expanded
  three hours later is a thesis that did not play out, and the position leaves
  without waiting for the stop.

## Position sizing

`riskPercent` 0.5% of the balance, measured against the stop above, with
`maxPercentOfBalance: 25` as a ceiling: the nearer the stop, the larger the
quantity "risk half a percent" buys, and the ceiling is what keeps a tight stop
from turning into a full-account position.

On the sample data the 120-bar range low sits roughly 0.5%-1% below the entry,
so a round trip costs about 0.2% of the position in taker fees - a quarter of
one R. That is why the stop lookback is as long as it is: a stop measured over 20
bars would be so close that the fee alone would be most of the risk.

## Figures to check

Run of 2025-01-01T00:01Z -> 2025-01-04T11:20Z over 5,000 1-minute bars, all
amounts in **USDT**:

| Figure | Value |
| --- | --- |
| Bars processed | 5,000 |
| Orders / fills | 87 orders, 18 positions (17 closed, 1 still open at the end of the window) |
| Win rate | 64.7% (11 winners, 6 losers) |
| Average position duration | 2h 48m |
| **Final USDT cash balance** | **904,259.59** - the 1,000,000 start minus the ~100,000 notional still held in the open position |
| Realised P&L | +4,729.15 |
| Unrealised P&L of the open position | +65.96 |
| Total P&L | **+4,795.11 (+0.48%)** |
| Commissions paid | 3,513.73 |
| **Maximum drawdown** | **2,156.76 (0.22%)** |
| Sharpe / Sortino | 7.11 / 23.18 |
| Profit factor / expectancy | 2.55 / +284.10 |

The commission line is the one worth reading twice: gross profit was 8,308.84 and
fees took 3,513.73 of it. On a 1-minute stream the fee model, not the signal, is
what a strategy has to survive.

## Data

The sample catalog is generated, not downloaded, so anyone runs the identical
input:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
```

That is `TestData.RandomWalkBars` in `examples/Bytex.Examples/TestData.cs` -
a deterministic random walk, **seed 7**, start price 50,000 USDT, 5,000 minute
bars, volume 1-11 - written by the example project itself. No subscription, no
exchange, nothing to redistribute.

**Read this before reading the numbers.** A random walk has no trend to find, so
the +0.48% above is not evidence of an edge; it is one draw from a walk with a
slight upward drift. What the run does establish is that the document builds,
sizes, stops, trails and exits exactly as written, and what the fee model costs
over 18 trades. Judge the idea on real BTCUSDT data, and expect the parameters
(`bandPeriod`, `squeezeWindow`, `stopLookback`) to want re-checking there.

## Reproduce

From the repository root, on `main` (the run below is commit `a0e400c`, .NET SDK
10.0.405, Windows 11):

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# the same validator CI runs
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/seois011011-hue-keltner-compression-reclaim/strategy.json \
  --catalog ./catalog

# the run reported above
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/seois011011-hue-keltner-compression-reclaim/backtest.json \
  --output ./reports
```

The engine writes `reports/keltner-compression-reclaim-sample/result.json`;
the copy submitted here is `result.json` in this directory. Re-running produces
the same figures - the engine is deterministic and the catalog is seeded.

Files in this directory:

| File | What it is |
| --- | --- |
| `strategy.json` | the strategy document (schemaVersion 2.0) - the part worth reviewing |
| `backtest.json` | the runnable configuration: SIM netting cash venue, 1,000,000 USDT + 10 BTC, `ohlcPath` bar execution, 0.1% taker fee |
| `result.json` | the engine's own result from that configuration, unedited |
| `README.md` | this file |
