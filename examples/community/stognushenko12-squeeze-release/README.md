# Squeeze release (community strategy)

A long-only breakout strategy for **Binance spot BTCUSDT on 1-hour bars**. It waits for a
volatility squeeze, treats the squeeze as "armed" for a limited time, and buys only when
price then closes above its recent range while the slow trend points up. Every trade has a
protective stop, a profit target, a breakeven trail and a time stop, and the position is
sized from the distance to the stop.

This is a strategy document (Engine format 2.0), so it runs without compiling any code.

| File | Contents |
| --- | --- |
| `strategy.json` | The strategy document |
| `backtest.json` | The backtest configuration used for the submitted result |
| `result.json` | The Engine result of that configuration |
| `data/btcusdt-1h-binance-2025-01_2026-11.csv` | 16,776 hourly bars, 2025-01-01 00:00 UTC to 2026-11-30 23:00 UTC |
| `data/btcusdt-instrument.json` | The BTCUSDT spot instrument definition |
| `data/SOURCE_CHECKSUMS.txt` | SHA-256 of each Binance archive the CSV was built from |

## Trading idea

Volatility clusters: quiet ranges tend to be followed by larger moves. A squeeze says the
market has been quiet; it does not say which way the move will go. The strategy therefore
does not trade the squeeze itself. It arms on the squeeze and waits for the release, a
close above the prior range, and it only takes the upward release when the slower trend is
already up. If no release comes while the squeeze is armed, nothing is traded.

The trend filter and the capped position size are there to keep the strategy out of
downtrends and to bound how much of the account one trade can use, because a stop close to
the entry would otherwise buy a large position under risk-based sizing.

## Rules

All conditions are evaluated once per closed 1-hour bar.

**Squeeze.** Bollinger Bands (20, 2) give the bandwidth `width`. A squeeze is a bandwidth
whose z-score over the last 120 bars is at or below −1, i.e. the bands are at least one
standard deviation narrower than their own recent average.

**Arming.** A squeeze turns a latch on. The latch turns off 12 bars after the squeeze bar
(`flow.delay`), so a release is only considered shortly after the market was quiet. A new
squeeze while armed schedules its own expiry.

**Entry.** Buy at market on the close when all of these hold:

1. the squeeze latch is on;
2. the close crosses above the highest high of the previous 20 bars (the current bar is excluded from the range);
3. the close is above the 200-bar EMA;
4. the 200-bar EMA is higher than it was 24 bars earlier (its 24-bar slope is positive);
5. the strategy is flat;
6. at least 12 bars have passed since the last losing trade (`risk.cooldown`);
7. the realized loss so far today is less than 3% of the free balance (`risk.dailyLoss`).

**Position sizing.** `riskPercent`: the quantity is chosen so that a move from the entry to
the stop loses 1% of the balance, capped at 25% of the balance
(`maxPercentOfBalance`). In the submitted run the cap was binding: every entry was worth
between 23,338.51 and 24,999.99 USDT.

**Exits** (`risk.exit`, placed as resting orders when the entry fills):

- **Stop:** the lowest low of the previous 20 bars, minus 0.5 × ATR(14).
- **Target:** 3R, three times the distance from entry to stop.
- **Trail:** once the trade is 1.5R in profit, the stop moves to the entry plus 0.2%.
- **Time stop:** close the position after 72 bars (3 days) if nothing else has closed it.

## Market, data and assumptions

- Engine: BYTEX 1.0.1, commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`.
- Market: Binance spot BTCUSDT, simulated as venue `BINANCE`, cash account, starting balance **100,000 USDT**.
- Data: Binance public data archive, spot monthly 1-hour klines, January 2025 through November 2026, 16,776 bars with no gaps. Each downloaded archive matched the SHA-256 in its published `.CHECKSUM` file (listed in `data/SOURCE_CHECKSUMS.txt`).
- CSV SHA-256: `42927981dcf842b8ed99503d8d5a0e5392c12e58b5f6ec1982ddd2f1d6eb7112`.
- Fees: the instrument definition uses maker and taker fees of 0.001 (0.1%). Fills in this run are taker fills.
- The data is public and free to download; no subscription is needed.

## Reproduce

From the repository root, with the .NET 10 SDK. `B` is the CLI built from source.

```sh
dotnet build src/Bytex.Cli
B=src/Bytex.Cli/bin/Debug/net10.0/bytex.dll
D=examples/community/stognushenko12-squeeze-release

sha256sum $D/data/btcusdt-1h-binance-2025-01_2026-11.csv

dotnet $B catalog add-instrument --path $D/catalog --file $D/data/btcusdt-instrument.json
dotnet $B catalog import-csv --path $D/catalog --file $D/data/btcusdt-1h-binance-2025-01_2026-11.csv \
  --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider --timestamp-format unix_us
dotnet $B catalog check --path $D/catalog

dotnet $B documents validate --document $D/strategy.json
dotnet $B documents validate --document $D/strategy.json --catalog $D/catalog

dotnet $B backtest --config $D/backtest.json --output ./reports
```

To rebuild the CSV from the original archives instead of using the committed file:

```sh
mkdir -p /tmp/squeeze-src && cd /tmp/squeeze-src
for m in 2025-01 2025-02 2025-03 2025-04 2025-05 2025-06 2025-07 2025-08 2025-09 2025-10 2025-11 2025-12 \
         2026-01 2026-02 2026-03 2026-04 2026-05 2026-06 2026-07 2026-08 2026-09 2026-10 2026-11; do
  curl -sfO https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-$m.zip
  curl -sfO https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-$m.zip.CHECKSUM
  echo "$(awk '{print $1}' BTCUSDT-1h-$m.zip.CHECKSUM)  BTCUSDT-1h-$m.zip" | sha256sum -c
  unzip -p BTCUSDT-1h-$m.zip
done > all.csv
cd -
{ echo timestamp,open,high,low,close,volume; awk -F, 'BEGIN{OFS=","} NF>=6 {print $1,$2,$3,$4,$5,$6}' /tmp/squeeze-src/all.csv; } \
  > $D/data/btcusdt-1h-binance-2025-01_2026-11.csv
```

The Engine writes `reports/squeeze-release/result.json`. `runStarted`, `runFinished` and
`elapsedSeconds` differ between runs; everything else is deterministic.

## Result

Both validation commands reported `Squeeze release: valid (0 warnings)`. The backtest was
run twice more after the submitted run, and the parsed `result.json` of all three runs was
identical once `runStarted`, `runFinished` and `elapsedSeconds` were removed. `fills.csv`,
`orders.csv` and `positions.csv` were byte-identical between runs.

| Figure | Value |
| --- | ---: |
| Period | 2025-01-01 00:00 UTC to 2026-11-30 23:00 UTC |
| Bars processed | 16,776 |
| Orders | 111 |
| Fills | 66 |
| Positions (closed) | 33 (33) |
| Winners / losers | 11 / 22 |
| Win rate | 33.33% |
| Starting balance | 100,000.00 USDT |
| Ending balance | 93,354.33590395 USDT |
| Total P&L | −6,645.66409605 USDT (−6.65%) |
| Commissions | 1,581.09540809 USDT |
| Max drawdown | 6,750.44966058 USDT (6.75%) |
| Sharpe / Sortino | −1.20 / −1.48 |
| Profit factor | 0.35 |
| Expectancy | −201.38 USDT per position |
| Exits by reason | 20 stop, 12 market (time stop), 1 target |

For context, buying at the first open (93,576.00 USDT) and holding to the last close
(59,612.76 USDT) lost 36.29% over the same bars, with a maximum drawdown of 55.72% on
closing prices. The strategy lost less than that, mostly because it was flat most of the
time and capped each position at a quarter of the balance. It still lost money after fees,
and only one of 33 trades reached the 3R target. These figures describe this period only
and are not a forecast.

The parameters were chosen before looking at the result and were not tuned to it.
