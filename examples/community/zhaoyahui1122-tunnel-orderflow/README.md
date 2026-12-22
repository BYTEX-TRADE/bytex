# Tunnel + order-flow confirmation — BTCUSDT 15m (zhaoyahui1122)

DoraHacks hackathon, **Community strategy** track. One original C# strategy,
no engine changes. It consumes trade ticks with aggressor side, so delta,
CVD, footprint imbalance and absorption are computed from actual aggressive
flow, not from a bar-based proxy.

## Idea: location first, order flow only confirms or vetoes

This is how I trade manually: a level is chosen first, and order flow at that
level decides whether the trade is taken at all. The mechanical part is
split honestly:

- **Location (mechanical, narrow):** the EMA tunnel 144/196/576/676 fully
  stacked bullish (`EMA144 > EMA196 > EMA576 > EMA676`), the fast line
  rising versus 8 bars ago, and a 15m pullback that touches EMA144
  (low within +0.3% of it) and closes back above it.
- **Not mechanised, on purpose:** Fibonacci retracement and harmonic levels.
  In my own trading those swing points are picked by eye; an algorithm
  choosing different swings and calling them "the 0.618" would be false
  precision, so this strategy does not pretend to. The tunnel pullback is
  the one location rule that survives mechanisation unchanged.
- **Confirmation (the veto):** on the closed bar's footprint
  ($25 price buckets), aggressive buyers must take at least 55% of volume
  with positive delta, **and** at least one structural read must fire:
  - stacked diagonal buy imbalance: 3+ consecutive buckets where buy volume
    is at least 3x the sell volume one bucket below (minimum 0.5 BTC), or
  - sell absorption on the previous bar: sellers took >= 60% of a
    >= 1.2x-median-volume bar yet price closed in the upper half of its
    range - heavy aggressive selling that could not push the close down, or
  - CVD divergence: price makes a lower low than the last 20 bars while
    cumulative delta is higher than at that prior low.
  No confirmation, no trade, however good the location looks.

Long only: the backtest is a spot cash account, so the mirror-image short
setup (stacked sell imbalance at resistance) is used only as an exit/veto,
not traded.

## Risk rules

- Fixed notional 25,000 USDT per trade, one position at a time,
  16-bar (4h) cooldown after every exit.
- Stop 2 x ATR(14) below entry, target 2.5R, 96-bar (24h) time stop.
  The wider stop is deliberate: a pullback to the fast tunnel line is
  routinely retested once before it continues, and a 1.5 ATR stop sits
  inside that retest noise. The 2.5R target is the other half of the same
  point - this is a trend-continuation entry, capping winners at 2R
  truncates the moves the tunnel filter exists to catch, and at 0.1% fees
  each way the round trip costs 0.2% of notional before price moves.
- Flow exit: stacked sell imbalance (>= 3 levels) with negative delta and a
  close back below EMA144.
- Position management is evaluated on bar closes; orders are market orders.
  Fees are the instrument's 0.1% maker/taker.

## Files

| File | What it is |
| --- | --- |
| `src/TunnelOrderFlowStrategy.cs` | The strategy (tunnel filter, footprint, delta/CVD, absorption, stacked imbalance). |
| `src/TunnelOrderFlowPlugin.cs` | Plugin registration so the CLI can load it. |
| `src/TunnelOrderFlow.csproj` | Project referencing `src/Bytex.Core` and `src/Bytex.Indicators`. |
| `backtest.json` | Runnable Engine backtest configuration (paths relative to the repository root). |
| `result.json` | The Engine's own JSON result from that configuration. |
| `instrument-btcusdt.json` | Instrument definition for `catalog add-instrument` (0.1% maker/taker). |
| `prepare_data.py` | Converts Binance Vision aggTrades zips to the catalog CSVs (see Data). |
| `data-checksums.txt` | SHA-256 of the daily aggTrades zips used (61 for Sep-Oct, 61 more for the Aug/Nov out-of-sample check). Data itself is not redistributed. |

## Data

Binance spot BTCUSDT aggTrades from the public Binance Vision archive,
2026-09-01 to 2026-10-31 UTC (61 daily files, 52,440,327 aggregated trades),
chosen because it contains an uptrend into early October and a downtrend
after it, so the tunnel filter has something to refuse. `isBuyerMaker=true`
means the buyer was the maker, i.e. the aggressor was the seller.

`prepare_data.py` aggregates raw trades to one tick per
(15m bar, $25 price bucket, aggressor side) priced at the bucket floor and
stamped one minute before the bar close, and
derives 15m bars from the same trades (bar timestamp = close time, so a
bar's own ticks arrive before it closes). Bar delta, CVD and the footprint
at bucket resolution are preserved exactly; intra-bar sequencing and
sub-bucket prices are not. Result: 98,246 ticks and 5,856 bars.

```sh
for d in $(seq -w 1 30); do curl -fsSL -O https://data.binance.vision/data/spot/daily/aggTrades/BTCUSDT/BTCUSDT-aggTrades-2026-09-$d.zip; done
for d in $(seq -w 1 31); do curl -fsSL -O https://data.binance.vision/data/spot/daily/aggTrades/BTCUSDT/BTCUSDT-aggTrades-2026-10-$d.zip; done
sha256sum BTCUSDT-aggTrades-*.zip   # compare with data-checksums.txt
python3 examples/community/zhaoyahui1122-tunnel-orderflow/prepare_data.py \
  --bucket 25 --out-trades trades.csv --out-bars bars.csv BTCUSDT-aggTrades-*.zip
```

## Reproduce

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`, .NET SDK
10.0.405, Linux x86_64. From the repository root:

```sh
dotnet build -c Release src/Bytex.Cli
dotnet build -c Release examples/community/zhaoyahui1122-tunnel-orderflow/src/TunnelOrderFlow.csproj
mkdir -p plugins/tunnel-orderflow
cp examples/community/zhaoyahui1122-tunnel-orderflow/src/bin/Release/net10.0/TunnelOrderFlow.dll plugins/tunnel-orderflow/

dotnet run -c Release --no-build --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog --file examples/community/zhaoyahui1122-tunnel-orderflow/instrument-btcusdt.json
dotnet run -c Release --no-build --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file bars.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/15/last/provider \
  --timestamp-format unix_ms
dotnet run -c Release --no-build --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file trades.csv --kind trades \
  --instrument bx-market:v2/BINANCE/BTCUSDT --timestamp-format unix_ms

dotnet run -c Release --no-build --project src/Bytex.Cli -- --plugins ./plugins backtest \
  --config examples/community/zhaoyahui1122-tunnel-orderflow/backtest.json --output ./reports
```

## Result (USDT, starting balance 100,000)

From `result.json`, figures a reviewer can check there:

- Period 2026-09-01 to 2026-11-01 UTC, 104,102 data elements.
- 8 positions, all closed; win rate 62.5% (5 winners, 3 losers).
- End balance 101,035.42 USDT, net PnL +1,035.42 (+1.04%) after 401.43 fees.
- Maximum drawdown 222.36 USDT (0.22%); profit factor 3.94.

Eight trades over two months is a small sample and +1.04% is not a claim of
edge; most of October the tunnel filter kept the strategy flat, which is
the behaviour being demonstrated. An earlier version of this strategy used
a 1.5 ATR stop and a 2R target and made +179.03 (+0.18%, 9 trades) on the
same window; the exit change above is the only difference, for the reasons
stated under Risk rules. Entry rules were not loosened: relaxing the
tunnel-stack requirement or adding the mirror short both produced more
trades and worse results in testing, so the strict location filter stays.

## Out-of-sample check (Aug + Nov 2026)

The same configuration was also run on a continuous 2026-08-01 to
2026-12-01 dataset (August and November aggTrades added, same
`prepare_data.py` aggregation; checksums in `data-checksums.txt`), so the
tunnel EMAs warm up on August instead of being seeded on 2026-09-01:

- 25 positions, win rate 28.0%, end balance 99,574.48 USDT
  (-425.52, -0.43%) after 1,250.81 fees; maximum drawdown 1,532.53.
- The old 1.5 ATR / 2R exits on the identical extended dataset:
  29 positions, win rate 20.7%, -1,537.40 (-1.54%). The exit change
  improves the out-of-sample result as well as the headline window, but
  it does not turn the extended period profitable: August's fast uptrend
  produced repeated pullback entries that were stopped out on retests,
  and November's downtrend produced no long signals at all. That is the
  honest state of this strategy - a strict location filter with an
  order-flow veto, demonstrated end to end, not a proven edge.
