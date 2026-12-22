# BTC leads, ETH lags: buy the laggard (ETHUSDT, 4 hours)

**Idea.** In crypto, BTC usually moves first and ETH follows with a lag. This
strategy watches both markets at once and buys the laggard only after the
leader has already proven the move: when BTCUSDT is up at least 3% over the
last 9 four-hour bars (36 hours) while ETHUSDT has underperformed BTC by at
least 2 percentage points over the same window, it buys ETHUSDT, betting on
partial catch-up rather than on predicting the initial breakout. If BTC has
not moved, or ETH has already kept up, there is no trade — the entry is the
*gap* between the two, not a signal on either chart alone.

**Market.** Binance spot, long only. Trades ETHUSDT; BTCUSDT is a signal-only
second instrument. 4-hour candles, evaluated at each candle close.

**Entry.** All must hold at a close, and the strategy must be flat:

- BTCUSDT rate of change over `lookbackBars` (9) bars >= `leaderMinRoc` (3%);
- BTC ROC minus ETH ROC over the same window >= `lagMin` (2 percentage
  points), via `ind.distance` in absolute (percentage-point) units;
- the post-loss cooldown (6 bars) is not active.

Then a market buy sized at 25% of the balance (cash account, no leverage).
While the setup persists after a position closes, the strategy may re-enter
on a later bar; the cooldown only pauses re-entry after a losing close.

**Exit.** Whichever comes first:

- protective stop 1.5 x ATR(14) below the entry fill;
- profit target at 2R (twice the entry-to-stop distance);
- trailing stop to breakeven once the trade is 1R in profit;
- time stop after 30 bars (5 days).

**Sizing and risk.** One position at a time, no pyramiding, no leverage.
25% of the balance per trade with a 1.5-ATR stop means a full stop-out costs
roughly 0.6-1.1% of the balance plus fees at the ETH volatility in this
window. After a losing close, entries pause for 6 bars.

All eight numbers (`lookbackBars`, `leaderMinRoc`, `lagMin`, `stopAtr`,
`targetR`, `sizePercent`, `timeStopBars`, `cooldownBars`) are document
parameters and can be overridden from a backtest configuration.

One implementation note: the `atr -> buy:atr` edge is listed before the
`entry -> buy:trigger` edge on purpose. The document runtime resolves a
node's instrument from its first wired input, and the trigger chain reads
BTC bars; wiring the ETH ATR first keeps `act.order` (and the `risk.exit`
behind it) on ETHUSDT, the instrument actually traded. Without that ordering
the order is sent to BTCUSDT sized off the ETH price and is denied for
insufficient balance — related to the sizing fault in issue #2121.

## Parameter choice, honestly

The shipped defaults are round numbers chosen before the final run, not the
best point in the neighbourhood. Neighbouring settings over the same window,
run through the same engine and configuration with parameter overrides
(ending balance, USDT):

| Variation | Ending balance | Max drawdown | Positions |
| --- | ---: | ---: | ---: |
| Shipped defaults | 109,822.82 | 5.42% | 120 |
| lookback 6 bars | 103,506.36 | 8.26% | 127 |
| lookback 12 bars | 118,701.03 | 5.23% | 132 |
| leaderMinRoc 2% | 106,974.27 | 7.67% | 157 |
| leaderMinRoc 4% | 103,864.70 | 6.64% | 84 |
| lagMin 1.5 pp | 116,369.36 | 6.79% | 140 |
| lagMin 3 pp | 108,922.07 | 6.04% | 89 |
| stop 1 ATR | 102,561.82 | 5.09% | 142 |
| stop 2 ATR | 118,144.80 | 6.10% | 110 |
| target 1.5R | 113,075.11 | 5.43% | 132 |
| target 3R | 111,082.67 | 5.33% | 114 |

Every neighbour tested stayed positive, and several beat the shipped
defaults, which is the shape wanted: the result does not depend on one exact
parameter point. It is still in-sample over a single window with no
out-of-sample validation, and buy-and-hold ETH rose about 39.5% over the same
period (1,194.04 to 1,665.49 USDT). With only 25% of the balance deployed per
trade this entry's claim is the risk shape — 5.42% maximum drawdown over 120
trades — not raw return, and commissions (6,155.09 USDT) are large relative
to the 9,822.82 USDT net profit.

## Data

Binance spot BTCUSDT and ETHUSDT 4-hour klines, January 2023 to November
2026 (8,580 bars each), from Binance's public archive at `data.binance.vision`.
The files are not redistributed here; the commands below fetch exactly the
same ones, and `data-checksums.txt` beside this README holds the SHA-256 of
every monthly zip used.

```sh
mkdir -p raw
for sym in BTCUSDT ETHUSDT; do
  for y in 2023 2024 2025 2026; do for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
    [ "$y$m" -gt 202611 ] && continue
    f=$sym-4h-$y-$m.zip
    curl -sfL -o raw/$f https://data.binance.vision/data/spot/monthly/klines/$sym/4h/$f
  done; done
done
(cd raw && sha256sum -c ../examples/community/reward68-btc-lead-eth-lag/data-checksums.txt \
  && for z in *.zip; do unzip -oq $z; done)
# open_time is in milliseconds before 2025 and in microseconds from 2025 on; keep the first six columns
for sym in BTCUSDT ETHUSDT; do
  cat raw/$sym-4h-*.csv | awk -F, '{t=$1; if (t > 100000000000000) t=int(t/1000); print t","$2","$3","$4","$5","$6}' \
    | sort -t, -k1,1n > $sym-4h.csv
done

BX="dotnet run --project src/Bytex.Cli --"
$BX catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT --base-url https://data-api.binance.vision
$BX catalog import-csv --path ./catalog --file BTCUSDT-4h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms --no-header --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5
$BX catalog import-csv --path ./catalog --file ETHUSDT-4h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/ETHUSDT --candle-series bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider \
  --timestamp-format unix_ms --no-header --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5
$BX catalog check --path ./catalog
```

Note on the run reported below: in the sandbox used for this submission,
`fetch-instruments` timed out behind an egress proxy (the venue's public
`exchangeInfo` was reachable with curl but not from the engine's HttpClient),
so the two instrument definitions were added with `catalog add-instrument`
using the same public `exchangeInfo` filters: tick size 0.01 for both,
step size 0.00001 BTC / 0.0001 ETH, maker and taker fee 0.1%. On a normal
network the `fetch-instruments` command above produces the same definitions.

## Reproduce the run

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`, .NET SDK 10.0.405,
Linux x86_64.

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/reward68-btc-lead-eth-lag/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/reward68-btc-lead-eth-lag/backtest.json --output ./reports
```

Validation reported `valid (0 warnings)`. The backtest writes
`reports/btc-lead-eth-lag/result.json`; the copy beside this README is that
file. Known CI caveat: `ShippedExampleTests` currently loads every JSON under
`examples/` as a strategy document, so the required `result.json` artifact
fails that one test (issue #2114; fix proposed in #2118). The strategy
document and backtest configuration themselves load and validate cleanly.

## Result (check these figures)

Cash account, 100,000 USDT starting balance, 0.1% taker fee, market fills at
bar prices with the engine's default fill model. All figures in USDT.

| Figure | Value |
| --- | --- |
| Period | 2023-01-01 to 2026-11-30 (8,580 bars per instrument) |
| Orders / fills / positions | 375 orders, 240 fills, 120 positions (120 closed, 0 open) |
| Win rate | 40.0% (48 winners, 72 losers) |
| Ending balance | 109,822.82 USDT |
| Realized PnL | +9,822.82 USDT (+9.82%) |
| Commissions | 6,155.09 USDT |
| Max drawdown | 6,084.42 USDT (5.42%) |
| Profit factor | 1.21 |
| Sharpe / Sortino | 0.37 / 0.58 |
| Expectancy | +81.86 USDT per position |
| Average duration | 2 days 0:56 |

120 trades is a reasonable sample for a 4-hour strategy, but the edge, if
any, is thin: commissions consumed about 39% of gross profit, and the
neighbourhood table above is in-sample. Read this as "the lead-lag mechanism
runs end to end on two instruments, stayed positive across the parameter
neighbourhood, and kept drawdown near 5% at quarter size", not as evidence
of a durable edge.

AI disclosure: AI tools were used to design and write this strategy document
and README; the validation and backtest above were run for real and the
figures are the engine's own output.

Participant: reward68 (DoraHacks hackathon, Community strategy track).
