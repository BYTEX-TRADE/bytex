# ETH/BTC ratio z-score reversion

ETH and BTC move together most of the time, but the ETH/BTC ratio swings around its short-term mean. This strategy treats a large short-term deviation in that ratio as the trade: when ETH is at least two standard deviations cheap against BTC, it buys ETH/USDT spot and waits for the ratio to revert to its 20-day mean. BTC/USDT is read to measure the ratio and never traded.

| | |
|---|---|
| Traded market | `bx-market:v2/KUCOIN/ETH-USDT`, spot, long only |
| Read-only market | `bx-market:v2/KUCOIN/BTC-USDT`, spot |
| Timeframe | one-day UTC candles on both markets, evaluated when the ETH bar closes; the BTC close read at that point is the previous UTC day's close |
| Format | version 2 strategy document, no C# |
| Engine | commit `a0e400c3438e29dd0839bca6b081491c097606b2` (0.11.0), .NET SDK 10.0.405 |

## The idea in one paragraph

A relative-value trade needs two prices. Here the first is ETH/USDT and the second is BTC/USDT; their ratio is one series. The strategy is evaluated on each completed ETH daily bar. At each timestamp the ETH bar is processed before the BTC bar, so when the ratio is computed on an ETH bar's close, `ethBars:close` is today's ETH close while `btcBars:close` still holds the previous UTC day's BTC close; the ratio is therefore today's ETH close divided by the previous UTC day's BTC close. The z-score of that ratio over the last 20 daily values tells us how far the current ratio sits from its own recent mean, in units of its own recent standard deviation. A reading below −2 says ETH has sold off against BTC by an unusually large amount compared with the previous month. The strategy buys ETH/USDT at the next day's open and exits when the ratio closes back at its mean (z ≥ 0), when the protective stop is hit, or after 30 days. It is a relative-value reversion trade, not a trend or breakout signal on ETH alone, and it uses no oscillators, crossovers or chart patterns.

## Rules

| Step | Rule |
|---|---|
| Ratio | today's ETH close ÷ the previous UTC day's BTC close (at each timestamp the ETH bar is evaluated before the BTC bar, so `btcBars:close` is the prior UTC day's close) |
| Reading | `ind.zscore` over the last **20** daily ratios, population standard deviation, including the current ETH day's ratio (0 when the deviation is zero) |
| Entry | ratio z-score **≤ −2.0**; market buy ETH/USDT on the next daily open, only when flat |
| Exit | ratio z-score **≥ 0.0** (market close), or the resting stop, or the 30-bar time stop, whichever comes first |
| Stop | **3 × ATR(14)** below the fill, placed when the position opens |
| Sizing | risk **2 %** of the free USDT balance between fill and stop (`riskPercent`), capped at **50 %** of the free balance in one position |
| Target | none: the exit signal, the stop or the time stop closes the trade |
| Constraints | one position at a time, no adding, no leverage, no shorting |

The document reads two instruments and places orders on the first one only. All prices, quantities and money are the engine's `decimal` types; no value is converted to `double` or `float`.

## Data

KuCoin public spot candles, no API key and no account:

```
GET https://api.kucoin.com/api/v1/market/candles?type=1day&symbol=<ETH-USDT|BTC-USDT>&startAt=<unix>&endAt=<unix>
```

- Window: KuCoin daily candles opening **2022-12-01T00:00:00Z through 2026-11-30T00:00:00Z** (the last bar closes 2026-12-01T00:00:00Z; 1,461 daily bars per symbol, no gaps).
- `fetch_data.py` (Python 3 standard library only) downloads both series and writes `eth-usdt-1d.csv` and `btc-usdt-1d.csv` with columns `timestamp,open,high,low,close,volume`. KuCoin stamps each candle at its open time, while Bytex treats a bar timestamp as its close time (the KuCoin adapter adds one day to the open, and the CSV loader uses the CSV timestamp verbatim as `EventTime` and `CreatedTime`), so the CSVs store each bar's close time, `open timestamp + 1 day` (**2022-12-02T00:00:00Z through 2026-12-01T00:00:00Z**). The script checks each file against its SHA-256 digest:
  - `eth-usdt-1d.csv`: `9652eb723c99d9c385e4ef7b597409ab3e6711ab8971ae5b2f3471a9634ee438`
  - `btc-usdt-1d.csv`: `e9b5c802881663bd4247b7528e25f99009b401ac0c33954960a1674865a6af7e`
- `fetch_data.py` also writes `eth-usdt.instrument.json` and `btc-usdt.instrument.json`, the KuCoin spot instrument definitions captured with `bytex catalog fetch-instruments --venue KUCOIN --quote USDT` on 2026-12-15. They pin the contract: 0.1 % maker and 0.1 % taker fee, spot cash account, price increment 0.01 with 7 size decimals for ETH-USDT and price increment 0.1 with 8 size decimals for BTC-USDT. Keeping the definitions in the script lets the run reproduce without depending on the exchange's current symbol list.

The downloaded CSVs and the catalog are not committed; `data/` is in the repository's `.gitignore`. Sharing the fetch script, window and checksums keeps the submission reproducible without redistributing an exchange dataset.

## Reproduce

From the repository root, with .NET SDK 10.0.405 and Python 3:

```sh
# 1. Download both daily series and check their SHA-256 digests.
python3 examples/community/ralphcoins-eth-btc-ratio-reversion/fetch_data.py ./data/eth-btc-ratio-reversion

# 2. Build the catalog (instrument definitions + bars).
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path ./data/eth-btc-ratio-reversion/catalog \
  --file ./data/eth-btc-ratio-reversion/eth-usdt.instrument.json
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path ./data/eth-btc-ratio-reversion/catalog \
  --file ./data/eth-btc-ratio-reversion/btc-usdt.instrument.json

dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./data/eth-btc-ratio-reversion/catalog \
  --file ./data/eth-btc-ratio-reversion/eth-usdt-1d.csv --kind bars \
  --instrument bx-market:v2/KUCOIN/ETH-USDT \
  --candle-series bx-candle:v2/KUCOIN/ETH-USDT/day/1/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./data/eth-btc-ratio-reversion/catalog \
  --file ./data/eth-btc-ratio-reversion/btc-usdt-1d.csv --kind bars \
  --instrument bx-market:v2/KUCOIN/BTC-USDT \
  --candle-series bx-candle:v2/KUCOIN/BTC-USDT/day/1/last/provider \
  --timestamp-format unix_ms

# 3. Validate (instrument and data checks included).
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/ralphcoins-eth-btc-ratio-reversion/strategy.json \
  --catalog ./data/eth-btc-ratio-reversion/catalog

# 4. Backtest. Writes ./reports/eth-btc-ratio-reversion/result.json.
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/ralphcoins-eth-btc-ratio-reversion/backtest.json \
  --output ./reports
```

`documents validate` answered `ETH/BTC ratio z-score reversion: valid (0 warnings)`. A second run of steps 1–4 produced the same `result.json` apart from the run-time fields `runStarted`, `runFinished` and `elapsedSeconds`. The committed `result.json` in this folder is the unedited engine output of the run above.

## Result

Starting balance **100,000 USDT**, cash account at venue `KUCOIN`, OHLC-path bar execution, 0.1 % fee on both sides. Period 2022-12-02 to 2026-12-01, 2,922 bar events (1,461 per market). All figures below are read from `result.json`; the currency is **USDT** and the unit is the whole account unless a price is named.

| Figure | Value |
|---|---:|
| Orders / positions | 119 orders, 42 positions (42 closed, 0 open at the end) |
| Winners / losers | 28 / 14 (win rate **66.7 %**) |
| Ending balance | **112,330.12 USDT** |
| Total P&L | **+12,330.12 USDT (+12.33 %)** |
| Realised / unrealised P&L | +12,330.12 / 0.00 |
| Commissions | 1,313.56 USDT |
| Profit factor | 1.72 |
| Expectancy | 293.57 USDT per trade |
| Average winner / loser | +1,050.06 / −1,219.41 |
| Largest winner / loser | +3,683.13 / −2,383.73 |
| Maximum drawdown | 7,007.38 (5.91 %) |
| Sharpe / Sortino | 0.61 / 0.98 |
| Average duration | 7 days 12 hours |

The first trade opened on 2023-01-25; the strategy is flat at the end of the sample, so ending cash and ending equity are the same.

## Sensitivity, and what this result does and does not say

The defaults were chosen after looking at this four-year sample, so the table below is a **sensitivity check, not an out-of-sample test**. Each row is the same document run through `bytex backtest` with one parameter override; everything else is the committed default (risk 2 %, 100,000 USDT start). Every row, including the committed defaults, was produced from this committed configuration and therefore uses the prior-day BTC leg described under Rules; no row uses a same-day BTC close or a reordered data feed.

| Change from default | Trades | Win rate | Return | Max DD | Profit factor |
|---|---:|---:|---:|---:|---:|
| **committed defaults** | **42** | **66.7 %** | **+12.33 %** | **5.9 %** | **1.72** |
| lookback 15 days | 41 | 59 % | +3.52 % | 8.3 % | 1.18 |
| lookback 30 days | 36 | 58 % | +3.45 % | 14.6 % | 1.13 |
| lookback 60 days | 32 | 48 % | −1.65 % | 14.5 % | 0.96 |
| entry z −1.75 | 55 | 64 % | +6.41 % | 11.5 % | 1.24 |
| entry z −2.5 | 19 | 74 % | +6.75 % | 2.0 % | 3.01 |
| exit z −0.5 | 47 | 60 % | +4.76 % | 7.0 % | 1.28 |
| exit z +0.5 | 38 | 62 % | +12.62 % | 13.9 % | 1.53 |
| stop 2.5 × ATR | 42 | 64 % | +13.31 % | 8.7 % | 1.59 |
| stop 4 × ATR | 39 | 67 % | +6.57 % | 6.3 % | 1.50 |

What the result **does** say: on these four years of KuCoin daily data, with the documented fees and engine execution, this specific relative-value rule made money on 42 closed trades and stayed profitable under most one-step changes to its parameters. What it **does not** say:

- **It is not a guarantee of edge.** 42 trades is a small sample; changing the lookback to 60 days turns the result slightly negative, and the committed 20-day setting sits near a local peak of the surface. The strategy has not been tested out of sample or walk-forward.
- **It is not better than simply holding BTC or ETH.** BTC/USDT rose about 251 % and ETH/USDT about 31 % over the same four years; this strategy makes about 12 % on capital while being in the market only part of the time, with a 5.9 % drawdown. Its case is a modest, low-drawdown relative-value return, not benchmark outperformance.
- **It models no order-book impact or funding.** Fills come from the engine's bar simulation at the next open with a 0.1 % taker fee; there is no quote data, no slippage beyond the fill model and no perpetual funding. A live version would need real-time ratio data and a way to trade both legs or the cheaper side.
- **It is long-only.** When ETH is rich against BTC the strategy stands aside instead of shorting ETH/BTC; the short side is left to a future version on a perpetual market.

## What I would change next

1. Test the short side (sell ETH/USDT or short ETH/BTC on a perpetual) so the ratio's other tail is tradeable.
2. Run a walk-forward split or a rolling backtest across 2018–2022 before trusting the 20-day lookback; the sensitivity table shows the lookback is the most fragile input.
3. Add a slippage and spread assumption, or run it on quote ticks, since the average holding period is under two weeks and entries are market orders.
4. Add a simple regime check (for example, skip trades while BTC itself is below its 200-day average) and measure whether it reduces the losing tail without cutting too many trades.

## Files

| File | Purpose |
|---|---|
| `strategy.json` | version 2 strategy document, defaults committed |
| `backtest.json` | runnable engine configuration for the two-market daily catalog |
| `result.json` | unedited engine output for the committed configuration |
| `fetch_data.py` | downloads the two KuCoin daily series, writes the instrument definitions, and checks both SHA-256 digests |
