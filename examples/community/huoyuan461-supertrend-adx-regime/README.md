# Supertrend regime with ADX gate (BTC/USDT 4h, long-only)

A trend-following strategy document for the Bytex engine. The idea is not
"Supertrend flip = buy" — flips in sideways markets are the classic whipsaw
source and they bleed fees. This strategy only acts on a flip when two
independent confirmations agree the market is actually trending and not yet
exhausted:

- **Entry:** the 4h close crosses above the Supertrend line (ATR 10 × 3),
  **and** ADX(14) ≥ 20 (a real trend, not chop), **and** RSI(14) < 70
  (not buying the top of an already-extended move).
- **Sizing:** risk 1% of equity per trade, measured against the stop distance.
- **Exit:** stop 3×ATR(14) below entry, target 2.5R, stop trailed to
  breakeven after +1R. One position at a time (`onlyWhenFlat`), phases keep
  entry conditions inactive while a position is open.

All parameters are document parameters (`stPeriod`, `stMult`, `adxMin`,
`rsiCap`, `atrMult`, `riskPct`), so the strategy can be swept without editing
the graph.

## Market and data

- Instrument: BTC/USDT spot, 4-hour candles, long-only.
- Data: Binance public klines (`data-api.binance.vision/api/v3/klines`,
  `symbol=BTCUSDT&interval=4h`), 2023-01-01 → 2026-11-30, 8,579 bars.
- CSV (columns `timestamp,open,high,low,close,volume`, unix ms) SHA-256:
  `4a2abf64f626d1933b8a049e7d5ca50c74b8e8e9c5beb1469af320f7cb98ee26`
- Verified on engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`.

## Reproduce

From the repository root, with the CSV saved as `btcusdt-4h.csv`:

```sh
# 1. catalog: instrument (0.1% maker/taker, Binance spot schedule) + bars
cat > btcusdt.json <<'JSON'
{"kind":"CurrencyPair","id":"bx-market:v2/SIM/BTCUSDT","rawSymbol":"BTCUSDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"BTC","pricePrecision":2,"sizePrecision":5,"priceIncrement":"0.01","sizeIncrement":"0.00001","makerFee":0.001,"takerFee":0.001,"eventTime":0,"createdTime":0}
JSON
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv -p ./catalog -f btcusdt-4h.csv -k bars \
  -i bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider --timestamp-format unix_ms

# 2. validate the document against the catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/huoyuan461-supertrend-adx-regime/strategy.json --catalog ./catalog

# 3. backtest (100,000 USDT start, ohlcPath bar execution)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/huoyuan461-supertrend-adx-regime/backtest.json --output ./reports
```

## Results (`result.json`, USDT)

| Metric | Value |
|---|---|
| Period | 2023-01-01 → 2026-11-30 (8,579 bars) |
| Positions | 46 closed, 0 open |
| Win rate | 30.4% (14 winners / 32 losers) |
| Net P&L | **+4,685.77 (+4.69%)** on 100,000 start |
| Fees paid | 1,948.17 (0.1% taker) |
| Max drawdown | 8,355.03 (7.43%) |
| Sharpe / Sortino | 0.25 / 0.39 |
| Profit factor | 1.19 |
| Expectancy | +101.86 per position |

Honest notes: this is a modest, low-Sharpe trend system, not a money printer —
BTC buy-and-hold over the same window returned far more, with far deeper
drawdowns. What the ADX gate buys is visible in the sweep: at `adxMin=15`
the same graph loses −3.69% (81 positions, fee bleed from chop flips);
at `adxMin=20` it makes +4.69% with 46 positions. The stop width matters
the same way: `atrMult=2` makes only +0.69% (stopped out by noise),
`atrMult=3` makes +4.69%. Parameters were chosen from that coarse grid,
not fine-tuned, and the strategy has not been validated out-of-sample —
treat the figures as evidence the document runs and the gate works as
intended, not as a performance promise.

Participant: huoyuan461 (DoraHacks Bytex Open-Source Trading Engine Hackathon,
Community strategy track). AI tools were used to draft the document and this
README; every figure above was produced by running the engine on the data
described and can be reproduced with the commands given.
