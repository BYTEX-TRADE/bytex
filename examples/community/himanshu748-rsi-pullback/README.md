# RSI trend pullback

Author: `himanshu748`

## Idea

This is a long-only pullback strategy. It does not buy merely because RSI is low; it waits for RSI to cross back upward through the pullback threshold, so the entry requires momentum to start recovering. The recovery signal is allowed only while price remains above a slow 200-hour EMA.

The design intentionally accepts fewer trades in exchange for a cleaner regime filter. On one-hour BTC-USDT data, deep RSI pullbacks inside a persistent uptrend are infrequent, so the reference result has a small sample and should be read as a reproducible baseline rather than statistically proven edge.

## Market and input

- Instrument: `KUCOIN/BTC-USDT` spot
- Input data: 8,760 public one-hour candles, covering the full 2025 UTC year
- Trend filter: 200-hour EMA
- Timing signal: 14-hour RSI
- Volatility measure: 14-hour ATR
- Evaluation: completed one-hour bars only

The public KuCoin data needs no exchange credentials. The exact acquisition command, row count, and CSV checksum are below.

## Entry

A long market order is sent only when all of these are true on the same closed bar:

1. RSI(14) crosses upward through 32.
2. The close is above EMA(200).
3. The strategy is flat.

The cross condition matters: RSI remaining below 32 does not repeatedly trigger entries, and a downward oversold print by itself is not enough.

## Exit

Each position is protected immediately after entry:

- Initial stop: 2.0 ATR below the entry fill
- Profit target: 1.5 times the initial entry-to-stop risk
- Time stop: 72 bars (72 hours on the reference series)
- Trailing stop: disabled in the reference run

## Sizing and risk

- Risk sizing mode: 0.5% of the free USDT balance at the planned stop
- Position cap: 1% of the free USDT balance
- The planned stop used for sizing is calculated before entry as `close - (ATR × 2.0)`
- Long only; no pyramiding because entries are suppressed while a position is open

## Reference result

The checked-in `result.json` was produced from the exact files in this directory and the data checksum below. Headline figures:

| Figure | Result |
|---|---:|
| Iterations | 8,760 |
| Orders | 51 |
| Positions | 17 closed |
| Win rate | 70.6% |
| Average winner | 17.70 USDT |
| Average loser | -11.66 USDT |
| USDT start | 100,000.00 |
| USDT end | 100,154.04 |
| Total PnL | 154.04 (0.154%) |
| Commissions | 34.22 |
| Max drawdown | 36.96 (0.037%) |
| Profit factor | 3.641 |
| Sharpe ratio | 1.841 |
| Average position duration | 16h 18m |

Only 17 positions occur in the one-year sample, so the high win rate and profit factor are not statistically strong evidence by themselves. As a simple sensitivity check, relaxing the RSI threshold from 32 to 40 while keeping the other reference parameters fixed produced 49 closed positions and remained positive (55.34 USDT net, profit factor 1.19). That does not prove robustness, but it means the reference behavior is not dependent on one exact RSI integer.

## Reproduce

From the repository root:

```bash
python3 examples/community/himanshu748-rsi-pullback/fetch_kucoin_btc_usdt_2025.py ./kucoin-btc-usdt-1h-2025.csv
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog-kucoin --venue KUCOIN --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog-kucoin --file ./kucoin-btc-usdt-1h-2025.csv --kind bars \
  --instrument bx-market:v2/KUCOIN/BTC-USDT \
  --candle-series bx-candle:v2/KUCOIN/BTC-USDT/hour/1/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/himanshu748-rsi-pullback/strategy.json --catalog ./catalog-kucoin
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/himanshu748-rsi-pullback/backtest.json --output ./reports
```

Expected data properties:

- Rows: `8,760`
- First candle open time: `2025-01-01T00:00:00Z`
- Last candle open time: `2025-12-31T23:00:00Z`
- CSV SHA-256: `e298a9300ce8a2504f4c5860c64ca6a604437055c795b7742c6be688b858e2f0`

Engine commit used for the reference run: `a0e400c3438e29dd0839bca6b081491c097606b2`. The submission changes only files under its community example directory; no engine code is modified.

The download script uses only Python's standard library. It retries transient KuCoin API failures, checks the expected row count, and prints the checksum of the CSV it writes.

## Files

- `strategy.json` — executable strategy document
- `backtest.json` — backtest configuration
- `result.json` — complete reference backtest output
- `fetch_kucoin_btc_usdt_2025.py` — public-data acquisition script used to reproduce the input CSV
