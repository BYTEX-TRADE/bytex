# Squeeze release momentum

A long-only community strategy document for the Bytex engine. It buys
volatility expansion only when a trend and money flow agree, instead of
chasing every band break.

## Idea

A close through the upper Bollinger band means volatility is expanding, but
on its own it fires constantly in sideways markets. This strategy adds two
independent filters before it acts:

- **Trend**: ADX(14) above 20, so the market is actually trending.
- **Money flow**: MFI(14) between 50 and 80 — volume-weighted buying is
  present, but not yet exhausted.

## Market and timeframe

- Instrument: BTCUSDT (SIM venue in the shipped config; retarget the
  `marketKey` to run it elsewhere).
- Candles: 60-minute bars (`step: 60, aggregation: minute`).

## Entry and exit

- **Entry**: bar close crosses above the upper Bollinger band
  (period 20, k = 2), ADX > 20, 50 < MFI < 80. Market order, only when flat.
- **Stop**: band middle minus 0.5 × ATR(14) (`risk.exit`, level anchor).
- **Target**: 2R. **Trail**: stop moves to breakeven after +1R.
- **Time stop**: 48 bars.

## Position sizing and risk

- Risk-based sizing: 0.5% of balance risked to the stop per trade
  (`riskPercent`), with a hard ceiling of 25% of balance notional
  (`maxPercentOfBalance`), so a near stop cannot stake the account.
- One position at a time (`onlyWhenFlat`, phase machine returns to entry
  only after the position closes). Long only; no leverage.

## Run it

From the repository root, after copying this directory to
`examples/community/www-1122-squeeze-release/`:

```sh
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog \
  --file examples/community/www-1122-squeeze-release/instrument-btcusdt.json

dotnet run --project src/Bytex.Cli -- catalog import-csv -p ./catalog \
  -f examples/community/www-1122-squeeze-release/kraken-bars.csv \
  -k bars -i bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider \
  --columns timestamp=timestamp,open=open,high=high,low=low,close=close,volume=volume \
  --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/www-1122-squeeze-release/strategy.json \
  --catalog ./catalog
# Squeeze release momentum: valid (0 warnings)

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/www-1122-squeeze-release/backtest.json \
  --output ./reports
```

## Evidence in this directory

Two runs over the identical 720 bars (Kraken public XBTUSD 60-minute
OHLC, 2026-11-20 to 2026-12-20, no API keys) are included, and they do
not agree — see `ENGINE_REPORT.md` for why.

**Engine run** (`engine-result.json`, `engine-summary.txt`,
`engine-positions.csv`, `engine-fills.csv`): `bytex 1.0.1` on the
catalog imported above, starting balance 100,000 USDT, 0.1% fee per
side from `instrument-btcusdt.json`.

| Figure | Value |
| --- | --- |
| Ending balance | 101,505.85 USDT |
| Net PnL | +1,505.85 USDT (+1.51%) |
| Positions | 8 closed (4 winners, 50.0% win rate) |
| Fees | 337.90 USDT |
| Max drawdown | 1,627.47 USDT (1.59%) |

**Python replica** (`result.json` from `backtest.py`): an independent
replica of the same rules with next-bar-open fills and 0.1% fee per
side. It is a cross-check, not the engine's result file.

Replica figures a reviewer can check by rerunning
`python3 backtest.py kraken.json`:

| Figure | Value |
| --- | --- |
| Starting balance | 100,000 USD |
| Ending balance | 99,231.53 USD |
| Net PnL | −768.47 USD (−0.77%) |
| Trades | 8 (1 winner, 12.5% win rate) |
| Max drawdown | 1,402.12 USD |

Honest read: the sample month was a downtrend; the replica loses 0.77%
while the engine, filling market orders against the signal bar with
simulated slippage and managing stop/limit orders intrabar, makes
1.51% on the same bars with a larger drawdown. The sign flipping with
the fill model on one 30-day sample is the takeaway — this is submitted
as a reproducible, risk-capped momentum document, not as a profit
claim. Parameters (`bbPeriod`, `bbK`, `adxFloor`, `mfiFloor`, `mfiCap`,
`riskPct`) are exposed for sweeps.

### Correction (2026-12-23, maintainer review)

The first version of `backtest.py` mapped Kraken's OHLC row wrong: it fed
field 5 (VWAP) into MFI as if it were volume. Kraken's row is
`[time, open, high, low, close, vwap, volume, count]`, so volume is field 6.
Fixed and rerun on the same 720 bars: MFI values change on 705 of 720 bars,
but no entry/exit changes, so the figures above are unchanged
(8 trades, net -768.47 USD, max drawdown 1,402.12 USD).

`kraken-bars.csv` is the same window with the corrected volume column.
The engine report requested alongside this fix is in `ENGINE_REPORT.md`
with the raw output in `engine-result.json` and friends; the replica
figures above remain a cross-check and are not presented as the engine
report.

## AI disclosure

Written with AI assistance; both backtests above were actually run and
their outputs are included as generated.
