# Bullish engulfing reversal in an uptrend

A bullish engulfing day inside a longer uptrend marks a bar where buyers took back the whole body of the previous down day. This strategy trades that reversal on the next daily open, with a fixed two-ATR stop and a two-to-one profit target. It is a single-market candlestick strategy on BTC/USDT; it uses no oscillators, moving-average crossovers or breakout levels.

| | |
|---|---|
| Traded market | `bx-market:v2/KUCOIN/BTC-USDT`, spot, long only |
| Timeframe | one-day UTC candles |
| Format | version 2 strategy document, no C# |
| Engine | commit `a0e400c3438e29dd0839bca6b081491c097606b2` (0.11.0), .NET SDK 10.0.405 |

## The idea in one paragraph

A daily candlestick pattern is a small, well-defined claim about who won the day. A bullish engulfing bar is one where the current real body is an up day that strictly covers the previous day's real body from both ends: the close is at or above the open, the previous day was a down day, the current body top is above the previous top and the current body bottom is below the previous bottom. The engine's `cond.pattern.engulfing` node checks exactly that on the daily bar. The strategy only takes the pattern while price is above its 50-day EMA, so it participates only in the part of the cycle where buyers have been in control, and it brackets every trade in advance: the stop is two ATRs below the fill and the target is twice the risk.

## Rules

| Step | Rule |
|---|---|
| Regime | BTC/USDT daily close is above its **50-day EMA** |
| Pattern | `cond.pattern.engulfing`, direction **bullish**: an up day whose open-to-close body strictly covers the previous down day's body (both body ends, wicks ignored) |
| Entry | both conditions true at the daily close; market buy on the next daily open, only when flat |
| Stop | **2 × ATR(14)** below the fill, placed when the position opens; never moved |
| Target | **2R** above the fill, where R is the fill-to-stop distance |
| Time stop | none; trailing is off |
| Sizing | risk **1 %** of the free USDT balance between fill and stop (`riskPercent`), capped at **50 %** of the free balance in one position |
| Constraints | one position at a time, no adding, no leverage, no shorting |

The stop price input for `riskPercent` sizing is computed in the document with two `ind.math` nodes (ATR × 2, subtracted from the close); the actual protective stop and target are placed by `risk.exit` from the fill price. All prices, quantities and money are the engine's `decimal` types; no value is converted to `double` or `float`.

## Data

KuCoin public spot candles, no API key and no account:

```
GET https://api.kucoin.com/api/v1/market/candles?type=1day&symbol=BTC-USDT&startAt=<unix>&endAt=<unix>
```

- Window: KuCoin daily candles opening **2022-12-01T00:00:00Z through 2026-11-30T00:00:00Z** (the last bar closes 2026-12-01T00:00:00Z; 1,461 daily bars, no gaps).
- `fetch_data.py` (Python 3 standard library only) downloads the series and writes `btc-usdt-1d.csv` with columns `timestamp,open,high,low,close,volume`. KuCoin stamps each candle at its open time, while Bytex treats a bar timestamp as its close time (the KuCoin adapter adds one day to the open, and the CSV loader uses the CSV timestamp verbatim as `EventTime` and `CreatedTime`), so the CSV stores each bar's close time, `open timestamp + 1 day` (**2022-12-02T00:00:00Z through 2026-12-01T00:00:00Z**). The script checks the file against its SHA-256 digest:
  - `btc-usdt-1d.csv`: `e9b5c802881663bd4247b7528e25f99009b401ac0c33954960a1674865a6af7e`
- `fetch_data.py` also writes `btc-usdt.instrument.json`, the KuCoin spot instrument definition captured with `bytex catalog fetch-instruments --venue KUCOIN --quote USDT` on 2026-12-15. It pins the contract: 0.1 % maker and 0.1 % taker fee, price increment 0.1, size precision 8, spot cash account. Keeping the definition in the script lets the run reproduce without depending on the exchange's current symbol list.

The downloaded CSV and catalog are not committed; `data/` is in the repository's `.gitignore`. The fetch script, fixed window and checksum make the run reproducible without redistributing an exchange dataset.

## Reproduce

From the repository root, with .NET SDK 10.0.405 and Python 3:

```sh
# 1. Download BTC-USDT daily candles and check the SHA-256 digest.
python3 examples/community/ralphcoins-engulfing-reversal/fetch_data.py ./data/engulfing-reversal

# 2. Build the catalog (instrument definition + bars).
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path ./data/engulfing-reversal/catalog \
  --file ./data/engulfing-reversal/btc-usdt.instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./data/engulfing-reversal/catalog \
  --file ./data/engulfing-reversal/btc-usdt-1d.csv --kind bars \
  --instrument bx-market:v2/KUCOIN/BTC-USDT \
  --candle-series bx-candle:v2/KUCOIN/BTC-USDT/day/1/last/provider \
  --timestamp-format unix_ms

# 3. Validate (instrument and data checks included).
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/ralphcoins-engulfing-reversal/strategy.json \
  --catalog ./data/engulfing-reversal/catalog

# 4. Backtest. Writes ./reports/engulfing-reversal/result.json.
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/ralphcoins-engulfing-reversal/backtest.json \
  --output ./reports
```

`documents validate` answered `Bullish engulfing reversal in an uptrend: valid (0 warnings)`. The committed `result.json` is the unedited engine output of the run above, and rerunning the same commands reproduces it apart from the run-time fields `runStarted`, `runFinished` and `elapsedSeconds`.

## Result

Starting balance **100,000 USDT**, cash account at venue `KUCOIN`, OHLC-path bar execution, 0.1 % fee on both sides. Period 2022-12-02 to 2026-12-01, 1,461 daily bar events. All figures are read from `result.json`; the currency is **USDT** and amounts are whole-account values unless a price is named.

| Figure | Value |
|---|---:|
| Orders / positions | 39 orders, 13 positions (13 closed, 0 open at the end) |
| Winners / losers | 7 / 6 (win rate **53.8 %**) |
| Ending balance | **107,722.97 USDT** |
| Total P&L | **+7,722.97 USDT (+7.72 %)** |
| Realised / unrealised P&L | +7,722.97 / 0.00 |
| Commissions | 391.76 USDT |
| Profit factor | 2.21 |
| Expectancy | 594.07 USDT per trade |
| Average winner / loser | +2,013.07 / −1,061.41 |
| Largest winner / loser | +2,103.27 / −1,124.59 |
| Maximum drawdown | 3,008.03 (2.72 %) |
| Sharpe / Sortino | 0.59 / 0.98 |
| Average duration | 23 days 5 hours 32 minutes |

The first trade opened on 2023-01-30. The strategy is flat at the end of the sample, so ending cash and ending equity are the same.

## Sensitivity, and what this result does and does not say

The defaults were chosen on this four-year sample, so the table is a **sensitivity check, not an out-of-sample test**. Each row is the same document run through `bytex backtest` with one parameter override; everything else is the committed default.

| Change from default | Trades | Win rate | Return | Max DD | Profit factor |
|---|---:|---:|---:|---:|---:|
| **committed defaults** | **13** | **53.8 %** | **+7.72 %** | **2.7 %** | **2.21** |
| EMA period 20 | 17 | 47 % | +6.48 % | 3.7 % | 1.67 |
| EMA period 100 | 13 | 54 % | +7.71 % | 3.1 % | 2.21 |
| EMA period 200 | 14 | 43 % | +3.48 % | 2.7 % | 1.41 |
| stop 1.5 × ATR | 17 | 35 % | +0.14 % | 5.6 % | 1.01 |
| stop 2.5 × ATR | 13 | 46 % | +4.63 % | 3.6 % | 1.63 |
| target 1.5R | 15 | 53 % | +4.53 % | 3.8 % | 1.63 |
| target 2.5R | 13 | 46 % | +7.67 % | 3.9 % | 2.02 |
| target 3.0R | 11 | 36 % | +4.56 % | 3.9 % | 1.61 |

What the result **does** say: on these four years of KuCoin daily BTC/USDT data, with the documented fees and engine execution, the rule produced 13 closed trades, a 2.21 profit factor and a 2.7 % maximum drawdown; the result stayed positive under every one-step change in the table. What it **does not** say:

- **13 trades is a very small sample.** This is one candlestick pattern on one market over one four-year window; it has not been tested out of sample, walk-forward or on other coins, and the default was chosen after looking at this window. Treat the numbers as a description of this run, not as an expected live return.
- **It is not better than holding BTC.** BTC/USDT rose about 251 % over the same four years while this strategy made about 7.7 % with only occasional exposure. The case for the rule is a positive expectancy per trade and a 2.7 % drawdown, not outperforming a buy-and-hold benchmark.
- **The stop distance matters.** A 1.5-ATR stop leaves the result near zero (+0.14 %, profit factor 1.01); the committed 2-ATR stop is the setting that produced the positive bracket. That is a weakness of the parameter choice, not something hidden.
- **It models no order-book impact or funding.** Fills come from the engine's bar simulation at the next open with a 0.1 % taker fee; there is no quote data, no slippage beyond the fill model and no perpetual funding. The pattern node uses bodies only and ignores wicks, which is a deliberate, documented simplification.

## What I would change next

1. Test the same rule out of sample on earlier BTC history and on a second liquid market before trusting the 13-trade sample.
2. Add a volume or volatility condition to see whether it removes the losing engulfing days without cutting the winners; the sensitivity table shows the pattern already depends on the stop distance.
3. Run it against quote ticks or a recorded order book, since entries and exits are market orders at the next daily open.
4. Compare a 2R fixed target with a partial exit at 1R and a trailing stop on the remainder (the engine supports `act.scaleOut` and `act.trail`) to see whether keeping part of a winner longer improves expectancy.

## Files

| File | Purpose |
|---|---|
| `strategy.json` | version 2 strategy document, defaults committed |
| `backtest.json` | runnable engine configuration for the daily BTC/USDT catalog |
| `result.json` | unedited engine output for the committed configuration |
| `fetch_data.py` | downloads the KuCoin BTC/USDT daily series, writes the instrument definition, and checks the CSV SHA-256 digest |
