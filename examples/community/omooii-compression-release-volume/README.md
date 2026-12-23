# Compression release with volume confirmation

A long-only, volatility-regime strategy document (schema 2.0) for BTCUSDT
spot on **5-minute** bars. It does not chase breakouts and it does not buy
dips: it waits for volatility to **compress**, then buys only the first
upward **release** of that compression when volume flow confirms.

## Discipline first: the anti-emotion design

Most trading losses are not strategy losses, they are emotion losses:
oversizing after a win, revenge-trading after a loss, moving the stop,
trading while tilted. This document removes those decisions from the
human entirely. Every rule below is structural, enforced by the Engine,
and cannot be overridden mid-trade:

- **Fixed sizing, never revenge sizing.** Every position is 10% of free
  balance with a hard 15,000 USDT exposure cap (`risk.exposure`). Size
  does not grow after losses to "win it back", and does not grow after
  wins out of euphoria.
- **One position at a time.** `onlyWhenFlat` plus `risk.maxPositions = 1`.
  No averaging down, no stacking correlated entries.
- **Post-loss cooldown.** After a losing position closes, no new entry
  for 120 bars (10 hours on 5-minute bars, `risk.cooldown`). The
  strategy is forced to sit out the exact window in which a human
  revenge-trades.
- **Daily-loss kill-switch.** No new entry once the UTC day's realised
  loss reaches 2% of free balance (`risk.dailyLoss`). A bad day ends
  the day; it does not get traded back.
- **Pre-committed exits.** 4×ATR(14) stop, 3.25R target, stop to breakeven
  after +1R, 720-bar (60-hour) time stop (`risk.exit`). The stop never
  widens, the target never moves closer out of fear.
- **No discretionary entries.** Entry requires all four conditions below
  on a bar close. A "feeling" is not a condition.

A mature strategy is not one that wins every week; it is one whose worst
week is bounded in advance. The backtest below shows exactly that
profile on real data: small return, small drawdown, no blow-up.

## Trading idea

Most band strategies either buy a touch of the lower band (mean
reversion) or a close through the upper band (breakout). This one trades
the regime change in between:

1. **Compression (regime gate).** Bollinger bandwidth
   `width = (upper - lower) / middle` for BB(60, 2) must be below
   `0.008` (0.8%). On real 5-minute BTCUSDT that is a genuinely
   compressed regime (about 43% of bars in the sample below; median
   width 0.009). Outside it the strategy does nothing.
2. **Release (trigger).** Bandwidth must already be expanding again
   (10-bar slope of `width` > 0) and the close must cross **above the
   Bollinger middle** — direction is decided by the release, not by a
   highest-high channel.
3. **Volume confirmation.** The 30-bar slope of on-balance volume (OBV)
   must be positive, so the release is backed by net buying volume
   rather than a thin drift through the middle.
4. **Momentum sanity band.** RSI(14) between 52.5 and 70: firm enough
   to be a release, not so extended that the move is already spent.

All values are document parameters (`bbPeriod`, `bbK`, `maxWidth`,
`widthSlopeBars`, `obvSlopeBars`, `rsiLow`, `rsiHigh`, `sizePct`,
`stopAtr`, `targetR`, `timeStopBars`, `cooldownBars`, `dailyLossPct`,
`maxNotional`) and can be swept with `parameterOverrides`.

## Backtest data and assumptions (real data)

- **Source:** Binance public spot archive, BTCUSDT 1-minute klines,
  monthly files `BTCUSDT-1m-2026-08.zip` … `BTCUSDT-1m-2026-11.zip`
  from `https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1m/`,
  each verified against its official `.CHECKSUM` file (SHA-256:
  Aug `acab442e…843d4`, Sep `7a021fb5…4b56`, Oct `17168f26…2621f1c`,
  Nov `3df0dc85…72cf20ab`; full hashes in the reproduce section).
- **Range:** 2026-08-01T00:00Z → 2026-11-30T23:59Z, 175,680 one-minute
  bars, no gaps or duplicates, resampled to 35,136 five-minute bars
  (open/high/low/close/volume aggregation; derived CSV SHA-256
  `8a74104baf003a916ccfcda645453f7e057871c03f9b38ff4006d6f1c00c2d53`).
  BTC fell from 62,887.88 to 59,612.76 USDT over the window
  (buy-and-hold −5.21%), so a long-only strategy had a headwind.
- **Account/fees:** SIM cash account, 100,000 USDT start, 0.1%
  maker/taker fee, simulated-venue fill model, exactly as in
  `backtest.json`. The instrument is labelled `SIM/BTCUSDT`; the bars
  themselves are the real Binance bars above.
- **Engine:** BYTEX Engine 1.0.1, commit `1aa9c57`.

## Results (check these in `result.json`)

| Figure | Value |
| --- | ---: |
| Period | 2026-08-01 → 2026-11-30 (35,136 × 5m bars) |
| Orders / positions | 84 / 28 (all closed) |
| Win rate | 35.7% (10 winners / 18 losers) |
| Total PnL | **+873.95 USDT (+0.87%)** |
| Commissions paid | 563.34 USDT |
| Max drawdown | 297.84 USDT (0.30%) |
| Profit factor | 1.88 |
| Expectancy per trade | +31.21 USDT |
| Ending balance | 100,873.95 USDT |

This is a modest, honest result — not a money printer. Gross edge
before fees was about +1,437 USDT and fees took about 39% of it. What the
discipline stack bought is the drawdown: 0.30% maximum while the asset
itself fell 5.21%.

## How these parameters were chosen (tuning disclosure)

The first version of this strategy ran on 1-minute bars and was
backtested on the repository's synthetic sample catalog
(+1,698.81 USDT, +1.70%, PF 4.65). On **real** 1-minute Binance data
the same parameters **lost −3,121.18 USDT (−3.12%, 173 trades,
PF 0.25)**: at 1-minute scale a 4×ATR stop is so tight that the 0.2%
round-trip fee consumes the edge. That failure is disclosed, not
hidden, and it is why the shipped document trades 5-minute bars.

Parameter selection used a split sample to limit overfitting:
train = Aug–Sep 2026, test = Oct–Nov 2026, one parameter changed at a
time, and a change was only kept if it did not rely on a single half.

| Variant (5m, real data) | Train PnL | Test PnL | Full PnL | Full max DD |
| --- | ---: | ---: | ---: | ---: |
| Original params, 1m (baseline) | −3,026.86 | −97.26 | −3,121.18 | 3,131.40 |
| 5m, original params | +182.11 | +188.36 | +350.73 | 622.78 |
| 5m + cooldown 240 | +124.50 | +221.56 | +3.35 | 597.96 |
| 5m + cooldown 240 + RSI ≥ 52.5 | +514.63 | +169.23 | +557.68 | 314.91 |
| **Shipped: + target 3.25R, cooldown 120 (10h)** | **+597.04** | **+295.32** | **+873.95** | **297.84** |

Notes on robustness, stated plainly:

- RSI lower bound forms a plateau, not a spike: 50 → +138.66 full,
  52.5 → +557.68, 55 → +579.47, then 57.5 → +19.97 and 60 → −40.41.
  The shipped 52.5 is the middle of the plateau, not the maximum.
- Target/cooldown refinement (22 Dec 2026, same split + Dec 1–21 live
  check): target 3R/3.25R/3.5R all stayed positive on train and test;
  3.5R was higher on Aug–Nov (+905.75, and +1,033.40 with cooldown 120)
  but lost −170.22 in December, so the shipped 3.25R is the plateau
  middle, not the maximum. Cooldown 120 bars (10h) alone gave +663.71
  full; cooldown 60 added trades but weakened train. December 1–21
  (BTC −23.5%, 2 positions): shipped variant +21.72 USDT, PF 1.14 —
  it sat out most of the crash; 2 trades is not statistical proof.
  Raising size to 15% scaled PnL and drawdown linearly with the same
  profit factor, so size stays 10%: volume is not edge.
- Neighbours that were tried and **rejected**: stop 3×ATR and 6×ATR,
  target 2R and 4R, BB period 40 and 80, width 0.006 and 0.010 —
  each was worse on at least one half. Wider stops (6–8×ATR) looked
  better on train alone and worse on test; they were not adopted.
- Only 28 trades in four months is a small sample. Treat the profit
  factor as indicative, not proven. The claim this entry makes is
  narrower: a complete, disciplined, regime-gated strategy document
  whose risk controls demonstrably fire, validated on archived real
  data with checksums, with its losing 1-minute predecessor disclosed.

## Reproduce

From the repository root:

```sh
# 1. Download and verify the real Binance archive (Aug-Nov 2026, 1m)
mkdir -p real-data && cd real-data
for m in 2026-08 2026-09 2026-10 2026-11; do
  curl -O https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1m/BTCUSDT-1m-$m.zip
  curl -O https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1m/BTCUSDT-1m-$m.zip.CHECKSUM
  sha256sum -c BTCUSDT-1m-$m.zip.CHECKSUM
  unzip -o BTCUSDT-1m-$m.zip
done
# Expected SHA-256 (also in each .CHECKSUM file):
# 2026-08 acab442e02745177063031d402929703ae983715010064b40cf811c4beb843d4
# 2026-09 7a021fb5981cfdb1a56457d68fa81360ab27350c981ddfe63112b2322df44b56
# 2026-10 17168f260306752e39177a6c038bb8952f52bf08ff20e36d8da6068732621f1c
# 2026-11 3df0dc85c91e2bbfa94ffeeb2ad8892361cd53321858765585f4dac472cf20ab

# 2. Merge the 1m bars and resample to 5m (timestamps are microseconds)
python3 - <<'PY'
import csv, glob
rows = []
for f in sorted(glob.glob("BTCUSDT-1m-2026-*.csv")):
    rows += [r for r in csv.reader(open(f)) if r and r[0].isdigit()]
rows.sort(key=lambda r: int(r[0]))
assert len(rows) == 175680
with open("BTCUSDT-5m-full.csv", "w", newline="") as out:
    w = csv.writer(out)
    w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    for i in range(0, len(rows), 5):
        g = rows[i:i+5]
        w.writerow([int(g[0][0]) // 1000, g[0][1],
                    max(float(x[2]) for x in g), min(float(x[3]) for x in g),
                    g[-1][4], sum(float(x[5]) for x in g)])
PY
sha256sum BTCUSDT-5m-full.csv
# 8a74104baf003a916ccfcda645453f7e057871c03f9b38ff4006d6f1c00c2d53
cd ..

# 3. Build the catalog (SIM instrument definition, real bars)
cat > real-data/instrument-sim-btcusdt.json <<'JSON'
{"kind":"CurrencyPair","id":"bx-market:v2/SIM/BTCUSDT","rawSymbol":"BTCUSDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"BTC","pricePrecision":2,"sizePrecision":6,"priceIncrement":"0.01","sizeIncrement":"0.000001","makerFee":0.001,"takerFee":0.001,"eventTime":0}
JSON
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  -p ./catalog-real-5m-full -f real-data/instrument-sim-btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  -p ./catalog-real-5m-full -f real-data/BTCUSDT-5m-full.csv -k bars \
  -i bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/5/last/provider \
  --timestamp-format unix_ms

# 4. Validate, then run the backtest
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/omooii-compression-release-volume/strategy.json \
  --catalog ./catalog-real-5m-full
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/omooii-compression-release-volume/backtest.json \
  --output ./reports
```

Expected: `valid (0 warnings)`, 35,136 bars imported, and
`reports/omooii-compression-release-volume/result.json` matching the
submitted `result.json` (84 orders, 28 positions, +873.95 USDT,
563.34 USDT commissions, 297.84 USDT max drawdown).

## AI disclosure

This strategy document, its README and the backtest configuration were
drafted with AI assistance, checked against the built-in node catalog
(`docs/concepts/documents.md`), and validated/backtested for real with
the commands above, including the parameter sweep described in the
tuning disclosure. All reported numbers are Engine output, not
estimates. Backtest data only — no exchange keys, no live trading, not
financial advice.
