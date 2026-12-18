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
- Stop 1.5 x ATR(14) below entry, target 2R, 96-bar (24h) time stop.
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
| `data-checksums.txt` | SHA-256 of the 61 daily aggTrades zips used. Data itself is not redistributed. |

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
- 9 positions, all closed; win rate 44.4% (4 winners, 5 losers).
- End balance 100,179.03 USDT, net PnL +179.03 (+0.18%) after 450.62 fees.
- Maximum drawdown 256.44 USDT (0.26%); profit factor 1.38.

Nine trades over two months is a small sample and +0.18% is not a claim of
edge; most of October the tunnel filter kept the strategy flat, which is
the behaviour being demonstrated. Parameters are the author's manual
settings (tunnel periods, 3x imbalance, 2R), not fitted to this window.
