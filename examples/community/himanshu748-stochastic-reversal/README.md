# Stochastic reversal

Author: `himanshu748`

## Idea

This is a long-only reversal strategy for a market that is not already in a strong directional trend. It uses the stochastic oscillator as a timing signal rather than buying every oversold print: the entry comes only when `%K` crosses back above `%D`, showing that short-term momentum has started to turn.

The ADX filter is deliberately strict in the reference configuration. A stochastic cross is a rotation signal; in a strong trend it can repeatedly fade a move that continues. Entries are therefore allowed only while the 14-bar ADX is below 20.

## Market and input

- Instrument: `KUCOIN/BTC-USDT` spot
- Input data: 8,760 public one-hour candles, covering the full 2025 UTC year
- Oscillator: 14-bar stochastic `%K`, 3-bar `%D`
- Regime filter: 14-bar ADX below 20
- Volatility measure: 14-bar ATR
- Evaluation: completed one-hour bars only

The public KuCoin data needs no exchange credentials. The exact acquisition command, row count, and CSV checksum are below.

## Entry

A long market order is sent only when all of these are true on the same closed bar:

1. Stochastic `%K` crosses upward through `%D`.
2. `%K` is below 25.
3. The 14-bar ADX is below 20.
4. The strategy is flat.

The cross condition is important: `%K` merely being oversold does not trigger an entry, and repeated entries do not fire while `%K` remains above `%D`.

## Exit

Each position is protected immediately after entry:

- Initial stop: 2.0 ATR below the entry fill
- Profit target: 2.0 times the initial entry-to-stop risk
- Time stop: 72 bars (72 hours on the reference series)
- Trailing stop: disabled in the reference run

## Sizing and risk

- Risk sizing mode: 0.5% of the free USDT balance at the planned stop
- Position cap: 2% of the free USDT balance
- The planned stop used for sizing is calculated before entry as `close - (ATR × 2.0)`
- Long only; no pyramiding because entries are suppressed while a position is open

The cap is intentionally small. Hourly cryptocurrency volatility can make otherwise reasonable risk-percent sizing produce a large notional position when the stop is wide.

## Reference result

The checked-in `result.json` was produced from the exact files in this directory and the data checksum below. Headline figures:

| Figure | Result |
|---|---:|
| Iterations | 8,760 |
| Orders | 168 |
| Positions | 55 closed |
| Win rate | 47.3% |
| Average winner | 37.49 USDT |
| Average loser | -26.47 USDT |
| USDT start | 100,000.00 |
| USDT end | 100,207.04 |
| Total PnL | 207.04 (0.207%) |
| Commissions | 220.37 |
| Max drawdown | 201.78 (0.202%) |
| Profit factor | 1.270 |
| Sharpe ratio | 0.656 |
| Average position duration | 20h 38m |

The edge is small after simulated commissions: gross rotation profits are real in this sample, but fees consume a little more than the net profit. The result should be read as a reproducible baseline rather than proof that the default parameters are ready for production use.

## Reproduce

From the repository root:

```bash
python3 examples/community/himanshu748-stochastic-reversal/fetch_kucoin_btc_usdt_2025.py ./kucoin-btc-usdt-1h-2025.csv
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog-kucoin --venue KUCOIN --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog-kucoin --file ./kucoin-btc-usdt-1h-2025.csv --kind bars \
  --instrument bx-market:v2/KUCOIN/BTC-USDT \
  --candle-series bx-candle:v2/KUCOIN/BTC-USDT/hour/1/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/himanshu748-stochastic-reversal/strategy.json --catalog ./catalog-kucoin
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/himanshu748-stochastic-reversal/backtest.json --output ./reports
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
