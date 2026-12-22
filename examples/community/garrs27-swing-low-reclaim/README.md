# Swing-low reclaim in an uptrend (SOLUSDT, 12 hours)

**Idea.** A confirmed swing low is a price the market already defended once. This strategy does
not buy the first touch of that low, and it does not chase a breakout either. It waits until the
close has reclaimed 2% above the last confirmed swing low — evidence that buyers defended the
level and pushed away from it — while the broader trend is still up and price is not yet stretched
far above that trend. The trade is a reclaim, not a prediction of the bottom.

**Market.** Binance spot SOLUSDT, long only, 12-hour candles, evaluated at each candle close.
Cash account, no leverage, one position at a time.

**Entry.** All of these must hold at a close, and the strategy must be flat:

- the close crosses above `1.02 ×` the last confirmed swing low (swing strength 3: a pivot low
  lower than the three bars on each side of it);
- the close is above EMA(50), so the reclaim happens inside an uptrend, not against one;
- the close is less than 6% above EMA(50), so the entry is not chasing an extended move;
- the guards pass: at least 6 bars since a losing position closed, and the day's realised loss
  is under 2% of the free balance.

Then a market buy sized by risk: quantity is chosen so a stop-out costs 0.5% of the balance,
with a hard ceiling of 25% of the free balance in one position (`maxPercentOfBalance`), so a
very near stop cannot stake the account.

**Exit.** Whichever comes first:

- protective stop half an ATR(14) under the swing low, placed at the venue when the position opens;
- target at 2R (twice the entry-to-stop distance);
- after the trade is 1R in profit, the stop moves to breakeven;
- time stop after 28 bars (14 days), so a reclaim that goes nowhere is closed, not held forever.

Every number above is a document parameter (`swingStrength`, `trendPeriod`, `reclaimMult`,
`maxStretchPct`, `stopBufferAtr`, `riskPct`, `targetR`, `cooldownBars`, `timeStopBars`) and can
be overridden from a backtest configuration.

## Data

Binance spot SOLUSDT 12-hour klines, January 2023 to November 2026 (2,860 bars), from Binance's
public archive at `data.binance.vision`. The files are not redistributed here; the commands below
fetch exactly the same ones, and `data-checksums.txt` beside this README holds the SHA-256 of
every monthly zip used.

```sh
mkdir -p raw
for y in 2023 2024 2025 2026; do for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
  [ "$y$m" -gt 202611 ] && continue
  f=SOLUSDT-12h-$y-$m.zip
  curl -sfL -o raw/$f https://data.binance.vision/data/spot/monthly/klines/SOLUSDT/12h/$f
done; done
(cd raw && sha256sum -c ../examples/community/garrs27-swing-low-reclaim/data-checksums.txt \
  && for z in *.zip; do unzip -oq $z; done)
# open_time is in milliseconds before 2025 and in microseconds from 2025 on; keep the first six columns
cat raw/SOLUSDT-12h-*.csv | awk -F, '{t=$1; if (t > 100000000000000) t=int(t/1000); print t","$2","$3","$4","$5","$6}' \
  | sort -t, -k1,1n > solusdt-12h.csv
```

The instrument definition is pinned in `solusdt-instrument.json` beside this README (tick 0.01,
size step 0.001, 0.1% maker/taker fee — Binance's published SOLUSDT filters and standard spot
fee), so the run does not depend on whatever a live `fetch-instruments` returns on the day:

```sh
BX="dotnet run -c Release --project src/Bytex.Cli --"
$BX catalog add-instrument --path ./catalog \
  --file examples/community/garrs27-swing-low-reclaim/solusdt-instrument.json
$BX catalog import-csv --path ./catalog --file solusdt-12h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/SOLUSDT \
  --candle-series bx-candle:v2/BINANCE/SOLUSDT/hour/12/last/provider \
  --timestamp-format unix_ms --no-header --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5
```

## Run

From the repository root, after the data step, on engine commit
`a0e400c3438e29dd0839bca6b081491c097606b2`:

```sh
$BX documents validate --document examples/community/garrs27-swing-low-reclaim/strategy.json --catalog ./catalog
$BX backtest --config examples/community/garrs27-swing-low-reclaim/backtest.json --output ./reports
```

The validator reports `Swing-low reclaim in an uptrend: valid (0 warnings)`. The run writes
`reports/garrs27-swing-low-reclaim/result.json`; rerunning it reproduces `result.json` here
figure for figure (the backtest is deterministic). Paths in `backtest.json` are relative to the
repository root.

## Result

100,000 USDT start, 0.1% fee on every fill, simulated venue matching on the 12-hour bars.

| Figure | Value |
|---|---|
| Period | 2023-01-01 00:00 → 2026-11-30 12:00 UTC (2,860 bars) |
| Positions | 23 (9 winners, 14 losers, win rate 39.1%) |
| Orders | 71 |
| Ending balance | 101,040.45 USDT |
| Total P&L | +1,040.45 USDT (+1.04%) |
| Commissions | 420.92 USDT |
| Max drawdown | 2,013.36 USDT (1.98%) |
| Profit factor | 1.16 |
| Expectancy | +45.24 USDT per position |
| Average holding time | about 5.2 days |

### Neighbouring settings

Each row changes one parameter and keeps the others at their defaults (same data, same fees):

| Change | Positions | Total P&L (USDT) | Max drawdown | Profit factor |
|---|---:|---:|---:|---:|
| defaults | 23 | +1,040.45 | 1.98% | 1.16 |
| `swingStrength` 2 | 30 | +2,658.25 | 1.46% | 1.36 |
| `swingStrength` 5 | 18 | +3,183.09 | 2.22% | 1.66 |
| `trendPeriod` 30 | 29 | −641.13 | 2.36% | 0.92 |
| `trendPeriod` 80 | 22 | +4,421.34 | 1.83% | 1.90 |
| `reclaimMult` 1.01 | 17 | +112.34 | 3.23% | 1.02 |
| `reclaimMult` 1.03 | 27 | +6,177.25 | 1.83% | 1.96 |
| `maxStretchPct` 4 | 21 | +554.21 | 1.99% | 1.10 |
| `maxStretchPct` 9 | 27 | −707.03 | 3.02% | 0.91 |
| `stopBufferAtr` 0 | 26 | +2,313.73 | 2.17% | 1.32 |
| `stopBufferAtr` 1 | 23 | +3,811.85 | 1.57% | 1.66 |
| `targetR` 1.5 | 24 | +781.57 | 2.70% | 1.12 |
| `targetR` 3 | 23 | +3,033.31 | 1.92% | 1.47 |
| `cooldownBars` 0 | 25 | +3,036.11 | 1.97% | 1.47 |

Read honestly: this is a thin edge, not a money printer. The defaults make +1.04% over almost
four years while SOL itself rose from about 10 to about 73 USDT, so the strategy spends most of
its time in cash and gives up most of the trend it filters for. Commissions (420.92 USDT) eat
about 29% of the gross profit. Eleven of thirteen neighbouring settings stay profitable and
several do better than the defaults, which says the idea is not one lucky setting — but the two
that lose (`trendPeriod` 30, `maxStretchPct` 9) show the trend and stretch gates are load-bearing:
weaken either and the reclaim entries degrade into chasing. The defaults are kept as the plain,
un-tuned version of the idea rather than the best row of this table. These figures are a
reproducible baseline, not a recommendation.
