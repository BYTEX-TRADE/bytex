# False-break reclaim (lumuti118)

DoraHacks hackathon, **Community strategy** track. Long-only mean reversion on
BTC/USDT 4-hour candles. The idea is to buy a failed breakdown, not the
breakdown itself and not a bounce that never broke anything:

1. **Arm** — a 4h close under the lowest low of the prior 60 completed bars
   (10 days) latches the setup on. A close back above the range midpoint
   disarms it: the move already recovered without us.
2. **Enter** — while armed, the first close that crosses back above the
   (rolling) 60-bar range low triggers a market buy of 0.25 BTC, but only if
   RSI(14) is still below 55, so we are not chasing a reclaim that has
   already turned into momentum. One position at a time (`onlyWhenFlat`).
3. **Exit** — `risk.exit` places a stop under the range low minus 0.5 ATR(14)
   and a target at the range midpoint. No trailing stop.

Known simplification, stated plainly: the range low is a rolling level, so by
the time price reclaims it the level may have moved from the bar that armed
the setup. That is the strategy as tested; pinning the arming low would be a
different strategy and would need its own run.

## Data

Gate.io public spot candlesticks, `BTC_USDT`, 4h, closed bars only,
2025-01-01T00:00Z to 2026-12-15T20:00Z, 4,284 bars. No API key, no account.
`fetch-data.py` (Python 3 standard library only) downloads the same window in
30-day chunks from `https://api.gateio.ws/api/v4/spot/candlesticks` and writes
`btcusdt-4h-gate.csv` (`timestamp,open,high,low,close,volume`, unix ms).
SHA-256 of the CSV used for the submitted run is in `data-checksums.txt`.
The CSV itself is not committed; the checksum identifies it.

## Reproduce

From the repository root, on engine commit `a0e400c`:

```sh
python3 examples/community/lumuti118-false-break-reclaim/fetch-data.py
sha256sum btcusdt-4h-gate.csv   # compare with data-checksums.txt

# instrument definition for the SIM venue (same one the sample catalog writes)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./sample-catalog 10
mkdir -p catalog/instruments
cp sample-catalog/instruments/*.json catalog/instruments/

dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file btcusdt-4h-gate.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/lumuti118-false-break-reclaim/strategy.json \
  --catalog ./catalog

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/lumuti118-false-break-reclaim/backtest.json \
  --output ./reports
```

Assumptions in `backtest.json`: 100,000 USDT and 0 BTC starting balance, cash
account, simulated venue with the engine's default fill and fee model (fills
in the log show 0.1% taker commission). No parameter overrides; the document
defaults above are what ran.

## Result

From `result.json` (the engine's JSON output of the run above), USDT:

| Figure | Value |
| --- | --- |
| Period | 2025-01-01T00:00Z → 2026-12-15T20:00Z, 4,284 bars |
| Orders / positions | 162 orders, 54 positions (53 closed, 1 open at the end) |
| Win rate | 30.2% (16 winners, 37 losers) |
| PnL | +2,690.90 USDT (+2.69%): realized +2,647.18, unrealized +43.73 |
| Fees | 2,264.99 USDT |
| Max drawdown | 6,195.99 USDT (5.72%) |
| Sharpe / profit factor | 0.27 / 1.17 |

The ending USDT cash balance (91,614.73) is below the start because the last
position is still open holding 0.25 BTC; the PnL line is the figure to check.
Fees ate almost as much as the strategy made, and the win rate is low: this
is a reproducible run with a small positive result over one two-year window,
not evidence the edge survives other windows or live slippage.
