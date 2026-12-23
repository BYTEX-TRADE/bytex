# Range-regime stretch fade

Mean reversion that only trades when the market is **not** trending. The regime gate is the point: fading a stretch during a trend is catching a falling knife, so this strategy stands aside whenever ADX says a trend exists.

**AI disclosure:** this entry was designed and backtested with AI assistance (Muse), then reviewed by the account holder before submission. All figures below are from the actual Engine run in `result.json`, not estimates.

## Market and timeframe

- Instrument: OKX `BTC-USDT` spot (`bx-market:v2/OKX/BTC-USDT`)
- Bars: 15-minute provider candles (`bx-candle:v2/OKX/BTC-USDT/minute/15/last/provider`)
- Direction: long only, one position at a time (`onlyWhenFlat`)

## Entry (all three must hold at a bar close)

1. **Range regime** — ADX(14) < 20 (`adxCap`). No trend, so reversion is plausible.
2. **Stretch** — z-score of close over 50 bars < −2 (`zEntry`). Price is more than two standard deviations below its own mean.
3. **Oversold** — RSI(14) < 35 (`rsiCap`). Momentum confirms capitulation rather than a slow drift down.

## Exit and risk

- **Recovery exit** — close when the z-score recovers above −0.5 (`zExit`): the stretch has mostly unwound.
- **Protective stop** — `risk.exit` places a stop 1.5 × ATR(14) below the fill price (`atrMult`), resting at the venue.
- **Position sizing** — fixed 0.1 BTC per trade. (An earlier risk-percent sizing produced unrealistic quantities when the stop anchor sat close to price; fixed sizing keeps the evidence readable.)
- No time stop, no trailing, no averaging down.

## Data

Real OKX public candles, fetched 2026-12-18 from `GET https://www.okx.com/api/v5/market/history-candles?instId=BTC-USDT&bar=15m` (paginated, 100 bars per request):

- 3,000 bars, 2026-11-17T08:45Z → 2026-12-18T14:30Z
- CSV SHA-256: `f58d80949f4cf6ef9c655eede7f51ed44dbb82856dc96eb286258e1432528ff2`
- Starting balances: 100,000 USDT + 1 BTC. Fees and fills are the Engine's simulated-venue defaults for the OKX cash account in `backtest.json`.

## Reproduce

From the repository root (Engine commit `a0e400c`, .NET SDK 10.0.405):

```sh
# 1. catalog with the OKX instrument, then import the bars CSV described above
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue OKX --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file okx-btcusdt-15m.csv --kind bars \
  --instrument bx-market:v2/OKX/BTC-USDT \
  --candle-series bx-candle:v2/OKX/BTC-USDT/minute/15/last/provider --timestamp-format unix_ms

# 2. validate the document (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/forestsea061-range-stretch-fade/strategy.json --catalog ./catalog

# 3. run the backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/forestsea061-range-stretch-fade/backtest.json --output ./reports
```

## Result (checkable figures, USDT)

From `result.json`, run `forestsea061-range-stretch-fade`, 3,000 iterations:

| Figure | Value |
| --- | --- |
| Orders | 60 |
| Positions | 19 (18 closed, 1 open at end) |
| Win rate | 33.3% (6 winners / 12 losers) |
| Ending USDT balance | 95,330.47 (plus 1.10 BTC) |
| PnL | −234.76 USDT (−0.23%) |
| Realized PnL | −262.21 USDT |
| Fees paid | 195.14 USDT |
| Max drawdown | 416.53 USDT (0.42%) |
| Profit factor | 0.49 |
| Avg position duration | 1h 38m |

## Honest reading

This lost money over the window, and the loss is mostly fees: 195.14 USDT of the 262.21 USDT realized loss is commissions, so the gross reversion edge was close to zero at 15-minute frequency with 0.1 BTC clips. What the regime gate did do is keep the damage small — max drawdown 0.42% while taking 19 trades in a falling month — because it refused to fade while ADX said the downtrend was real. Parameters were fixed before the run and were not tuned against this window; a reviewer sweeping `zEntry` or `adxCap` should expect the usual overfitting warning. This is a mechanics-and-risk demonstration, not a claim of a profitable system.
