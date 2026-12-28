# Intraday VWAP band regime pullback with scale-out (`crypto-mma-vwap-regime-scaleout`)

A long-only, two-phase strategy document for Binance Spot `BTCUSDT` on 15-minute candles. It lost 1.43% over the three months tested here. Every figure below can be rebuilt from public files, and so can the no-lookahead check.

## Trading idea

In an uptrend, a pullback to the lower half of the day's VWAP bands gives an entry with a nearby level to put the stop under. The daily VWAP resets at `00:00 UTC`. The strategy buys the pullback only while the trend filter still holds, sells part of the position early, and lets the rest run with a time limit.

| Item | Value |
|---|---|
| Market | `bx-market:v2/BINANCE/BTCUSDT`, spot, long only |
| Timeframe | 15-minute provider candles (`bx-candle:v2/BINANCE/BTCUSDT/minute/15/last/provider`) |
| Position limit | One open position |

## Rules

### Regime filter

All three must be true when a candle closes:

- `close > EMA(96)`, the 24-hour average
- `ADX(14) >= 18`
- `+DI > -DI`

### Entry (`scan` phase)

- The close stays between the lower VWAP band and VWAP for 2 candles in a row. The bands use `k = 1.0` and a 48-candle deviation window.
- The two risk gates below are open.
- The order is a market buy.

### Risk rules

| Rule | Setting |
|---|---|
| Size | Risk 1.0% of free balance, measured from the entry to the lower VWAP band |
| Size cap | 25% of free balance |
| Daily loss gate | No new entry after realized losses reach 2.0% of balance in a day |
| Cooldown | No new entry for 8 candles (2 hours) after a losing trade |
| Stop | Lower VWAP band minus `1.5 * ATR(14)` |

Size is measured to the band, while the stop sits 1.5 ATR below it. A full stop can therefore lose more than the sizing distance suggests. The 25% cap is what limits it in practice. The largest loss in this run was 292.41 USDT, or 0.29% of the starting balance.

### Exits (`manage` phase, entered on `buy:filled`)

| Part | Exit |
|---|---|
| First 40% | Sold once, at the first candle where the trade is up `1.2R` |
| Remaining 60% | Target at `2.5R` |
| Whole position | Stop moves to breakeven after `1.0R` |
| Whole position | Closed after 48 candles (12 hours) |

The engine resizes the stop and target after the partial sale. The document returns to `scan` on `protect:closed`.

## Data

- **Engine:** 1.0.1, commit `0cc833d`, .NET SDK `10.0.405`
- **Source:** Binance Vision public monthly spot klines, `https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/15m/`
- **Period:** `2025-09-01T00:00:00Z` to `2025-11-30T23:45:00Z`, 91 days, 8,736 candles, no seed

| File | SHA-256 |
|---|---|
| `BTCUSDT-15m-2025-09.zip` | `b8c6bddf326809830bc5e21043222850699890ea0947d13d1fb98e13339191ca` |
| `BTCUSDT-15m-2025-10.zip` | `e70fe6171cc61d01a915c7c7c22f325723c1d7d5216223472ed487f72d693524` |
| `BTCUSDT-15m-2025-11.zip` | `23040caa8960c13e0a4875504bb6042396b9fee5eef2ea08e12c5249f51d61df` |
| Combined CSV | `95d1aadf3f4fd3cf540198c9693158576a42323e86157c4d9f857a8b8a4e53ad` |

## Reproduce the run

Run everything from the repository root.

```sh
# 1. Validate the document
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/crypto-mma-vwap-regime-scaleout/strategy.json

# 2. Download the archives and join them
mkdir -p ./data
for m in 2025-09 2025-10 2025-11; do
  curl -sSfL -o "./data/BTCUSDT-15m-${m}.zip" \
    "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/15m/BTCUSDT-15m-${m}.zip"
  unzip -o -q "./data/BTCUSDT-15m-${m}.zip" -d ./data
done
cat ./data/BTCUSDT-15m-2025-09.csv ./data/BTCUSDT-15m-2025-10.csv ./data/BTCUSDT-15m-2025-11.csv \
  > ./data/BTCUSDT-15m-2025-09-to-11.csv
shasum -a 256 ./data/BTCUSDT-15m-2025-*.zip ./data/BTCUSDT-15m-2025-09-to-11.csv

# 3. Fill the catalog (these files use microsecond timestamps)
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog \
  --file ./data/BTCUSDT-15m-2025-09-to-11.csv \
  --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/15/last/provider \
  --timestamp-format unix_us \
  --no-header \
  --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5

# 4. Run the backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/crypto-mma-vwap-regime-scaleout/backtest.json \
  --output ./reports
```

The result is written to `./reports/crypto-mma-vwap-regime-scaleout/result.json`.

## Figures to check

Fees are the instrument defaults, 0.10% maker and taker. The account is a cash account with 100,000 USDT.

| Figure | Field in `result.json` | Value |
|---|---|---|
| Candles | `iterations` | 8,736 |
| Orders | `totalOrders` | 84 |
| Fills | length of `fills` | 53 |
| Closed positions | `trades.closedPositions` | 23 (0 left open) |
| Winners and losers | `trades.winners`, `trades.losers` | 9 and 14 (39.13% win rate) |
| Final balance | `currencies[0].endingBalance` | 98,567.84945995 USDT |
| Net PnL | `currencies[0].totalPnl` | -1,432.15054005 USDT (-1.43%) |
| Commissions | `currencies[0].totalCommissions` | 1,142.09843655 USDT |
| Maximum drawdown | `currencies[0].maxDrawdown` | 1,464.79917806 USDT (1.46%) |
| Profit factor | `currencies[0].profitFactor` | 0.385 |
| Sharpe, Sortino | `currencies[0].sharpeRatio`, `sortinoRatio` | -3.18, -3.55 |

### Same input, same result

Two runs write identical `orders.csv`, `fills.csv`, `positions.csv`, `accounts.csv` and equity files. `result.json` also records when the run started, when it ended and how long it took, so those three lines always differ. Without them the file has one hash:

```sh
grep -vE '^  "(runStarted|runFinished|elapsedSeconds)":' \
  ./reports/crypto-mma-vwap-regime-scaleout/result.json | shasum -a 256
# 72865f99d76d7d5aa143f2031a35bedf624af644f531a9c95f72f908f058523f
```

The same command on the committed `result.json` prints the same hash.

### No lookahead

If a rule used a later candle, removing the later candles would change an earlier order. This check keeps only the first 5,996 candles, so the data ends on the candle where a position opens (`2025-11-02T10:45Z`). It then compares that run with the start of the full run.

```sh
N=5996
RUN=crypto-mma-vwap-regime-scaleout
mkdir -p ./catalog-prefix
cp -R ./catalog/instruments ./catalog-prefix/
head -n "$N" ./data/BTCUSDT-15m-2025-09-to-11.csv > ./data/prefix.csv
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog-prefix --file ./data/prefix.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/15/last/provider \
  --timestamp-format unix_us --no-header \
  --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5
sed 's#"./catalog"#"./catalog-prefix"#' "examples/community/$RUN/backtest.json" > ./data/prefix-backtest.json
dotnet run --project src/Bytex.Cli -- backtest --config ./data/prefix-backtest.json --output ./reports-prefix
for f in fills equity_USDT; do
  rows=$(wc -l < "./reports-prefix/$RUN/$f.csv")
  head -n "$rows" "./reports/$RUN/$f.csv" | cmp - "./reports-prefix/$RUN/$f.csv" \
    && echo "$f: $((rows - 1)) rows identical"
done
# fills: 41 rows identical
# equity_USDT: 5996 rows identical
```

The same comparison was made at 31 cuts: the 23 candles where a position opens, plus candles 1500, 2900, 2930, 4000, 5500, 6000, 7200 and 8400. Fills and equity matched byte for byte at every cut. The set of orders matched too. The only order rows that differed belonged to stops and targets still open at the cut, which the full run went on to move, fill or cancel.

### Fill assumptions

`backtest.json` uses `barExecution: "ohlcPath"`. In Engine 1.0.1 a market order priced from a candle close fills halfway from the close toward the high for a buy, or toward the low for a sell, so entries here pay more than the close. Changing the setting to `highFirst` or `lowFirst` gives the same 84 orders, 53 fills and final balance, so the result does not rest on which extreme came first inside a candle. `closeOnly` ends lower, at 98,334.72 USDT.

## What the result says

The strategy loses money on this sample, and not only because of fees. Without the 1,142.10 USDT of commissions it would still be down 290.05 USDT. The average loser (166.45 USDT) is larger than the average winner (99.80 USDT), and 14 of 23 trades lost. BTC fell over the period, which is a hard test for a long-only pullback rule, and 23 trades are too few to judge it either way.

The rules and parameters were not adjusted after seeing this result. An earlier run of the same document on commit `a0e400c` ended at 99,153.61 USDT. Release 1.0.1 changed how market orders are priced and corrected how hold counters behave across phases, and the older figures no longer apply.

Treat this as a worked example of phases, scale-out and risk gates in a strategy document. It is not a recommendation to trade it.
