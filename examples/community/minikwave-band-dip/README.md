# Bollinger band dip (`minikwave-band-dip`)

A long-only spot mean-reversion strategy for OKX BTC-USDT 5-minute candles. It buys the bar
whose close first drops below the lower Bollinger band while RSI is oversold and ADX shows
no strong trend, takes profit at the middle band, and stops out two ATR below the fill.

The complete strategy is `strategy.json`, a Bytex Engine version 2 strategy document
(`schemaVersion` `2.0`). It uses only built-in nodes (`data.bars`, `ind.bbands`, `ind.rsi`,
`ind.adx`, `ind.atr`, `cond.cross`, `cond.compare`, `cond.all`, `act.order`, `risk.exit`).
No C#, no plugins, no AI annotations.

## Trading idea

A close below the lower Bollinger band is a stretched move: the price is two standard
deviations under its own 20-bar mean. Two filters decide whether that stretch is worth
fading rather than following:

- **RSI(14) < 30** says the move is oversold, not merely a drift down the band.
- **ADX(14) < 25** says the market is not in a strong trend. In a trend a band breach is
  often the start of the move, not the end of it; staying out then is the filter that did
  most of the work in the window below (BTC fell 36% over it).

The entry fires once, on the bar where the close crosses the lower band from above. The
trade is closed at the middle band (the 20-bar mean the price is reverting to), at a stop
2 × ATR(14) below the fill, or after 20 bars, whichever comes first. One position at a
time, spot cash account, so there is no short side.

## Market, timeframe and data

| Item | Value |
| --- | --- |
| Venue / instrument | OKX spot `BTC-USDT` (`bx-market:v2/OKX/BTC-USDT`) |
| Candle series | `bx-candle:v2/OKX/BTC-USDT/minute/5/last/provider` — 5-minute, last price, provider |
| Window | 2026-09-01 00:00 UTC → 2026-12-31 00:00 UTC (121 days, **34,848 bars**) |
| Bar timestamp | close time (OKX open time + 300,000 ms): 2026-09-01 00:05 → 2026-12-31 00:00 UTC |
| Source | OKX public REST `GET https://www.okx.com/api/v5/market/history-candles?instId=BTC-USDT&bar=5m` (no API key) |
| Download script | `fetch_okx_btc_usdt_5m.py` in this folder |
| CSV SHA-256 | `ccb5f6cb153d94e62cb5b57dc7347ca6919271b301271d5cf487b3e534284ba4` (file with header, 34,848 rows) |
| Instrument record | `okx-btc-usdt.instrument.json` (the exact record used: tick 0.1, maker 0.0008, taker 0.001) |
| Engine | Bytex **1.0.3** (`bytex version`), repository commit `3019939dab7045b6fc9102ba1a93f1e6407f760e` (`main`, 2026-12-31), .NET SDK 10.0.405 |

The CSV is not committed: the download script regenerates it from OKX, and the SHA-256
above identifies the exact file the reported result was produced from. The script pages
`history-candles` backwards from the end of the window, keeps only closed candles
(`confirm = 1`), sorts ascending and stamps each bar at its close time. `volume` is the
base-currency (BTC) amount, which is what OKX field 5 carries for SPOT.

## Rules as written in `strategy.json`

Entry phase — *Waiting for a band breach* (initial), all three conditions must hold on the
same bar close:

1. `bars:close` crosses **below** `bb:lower` — Bollinger Bands, period **20**, k **2**
   (`cond.cross`, `direction: below`, `confirm: barClose`).
2. `rsi:value < 30` — RSI period **14** (`cond.compare`, `lt`).
3. `adx:value < 25` — ADX period **14** (`cond.compare`, `lt`).

On entry (`act.order`): market **buy 0.10 BTC** (`sizing.mode: fixed`), `onlyWhenFlat: true`.

Position management (`risk.exit`, connected when `buy:filled`):

- **Stop** — anchor `entry` (the fill price), offset `2 × ATR(14)` (`atr` input from
  `ind.atr`, period 14).
- **Target** — `unit: level` at the Bollinger **middle band** (SMA 20) as it stood when
  the position opened (`bb:middle → protect:targetLevel`).
- **Time stop** — **20 bars** (100 minutes).
- **No trailing stop** and no averaging in.

Phase transitions: `entry → manage` on `buy:filled`; `manage → entry` on `protect:closed`.
`repeat.enabled: true`, so the strategy keeps taking new signals after each close.

### Parameters (defaults used by the backtest — no overrides)

| Parameter | Value | Meaning |
| --- | ---: | --- |
| `bbPeriod` | 20 | Bollinger lookback (bars) |
| `bbK` | 2 | Band width (standard deviations) |
| `rsiPeriod` | 14 | RSI period |
| `rsiEntry` | 30 | RSI must be below this on the entry bar |
| `adxPeriod` | 14 | ADX period |
| `adxMax` | 25 | ADX must be below this (no strong trend) |
| `atrPeriod` | 14 | ATR period |
| `stopAtr` | 2 | Stop distance below the fill, in ATR |
| `timeStopBars` | 20 | Close the position after this many bars (0 = off) |
| `size` | 0.1 | Trade size in BTC (fixed) |

The values are conventional indicator defaults and were fixed before the backtest; no
parameter sweep or optimisation was run on this data.

## Backtest configuration (`backtest.json`)

| Setting | Value |
| --- | --- |
| Run id | `community-band-dip` (module host `BACKTESTER-001`) |
| Venue | `OKX`, simulated, `accountType: cash` |
| Starting balances | **100,000 USDT** and **1 BTC** |
| Data | `./catalog`, kind `bars`, candle series `bx-candle:v2/OKX/BTC-USDT/minute/5/last/provider` |
| Strategy | provider `bytex.document`, `documentPath: ./examples/community/minikwave-band-dip/strategy.json`, `strategyId: BandDip-001` |
| Parameter overrides | none — the document defaults above are used |
| Fees | from the instrument record: **maker 0.0008 (0.08%)**, **taker 0.001 (0.10%)**, charged in USDT |
| Fill model | engine defaults (`OhlcPath` bar execution, available-size partial fills, seeded fill model) |
| Funding / leverage / seed | none: spot cash account, no funding, no seed setting in the configuration |

## Results (`result.json`)

Produced by the run above, verbatim from `reports/community-band-dip/result.json`. All
money figures are in **USDT**; `BTC` (1.00) is untouched because the strategy only trades
the USDT side of the spot pair.

| Figure | Value |
| --- | ---: |
| Bars processed (`iterations`) | 34,848 |
| Orders submitted | 117 |
| Fills | 76 (38 buys, 38 sells; 66 taker, 10 maker) |
| Positions | 38 opened, **38 closed**, 0 open |
| Winners / losers | 10 / 28 — **win rate 26.3%** |
| Average winner / loser | +15.76 USDT / −39.02 USDT |
| Largest winner / loser | +83.57 USDT / −71.06 USDT |
| Average holding time | 32m 54s (positions total ≈ 20.8 h in the market) |
| Exit reasons | 23 stop, 10 target, 5 time stop |
| Final USDT balance | **99,065.163674 USDT** (start 100,000.00) |
| Realised PnL | **−934.836326 USDT (−0.93%)** |
| Commissions paid | **505.606326 USDT** (0.51% of the starting balance) |
| Max drawdown | **938.600286 USDT (0.94%)** |
| Sharpe (annualised, daily equity) | −5.86 |
| Sortino | −5.95 |
| Profit factor | 0.14 |
| Expectancy | −24.60 USDT per trade |

**Honest reading of the window.** Over 2026-09-01 → 2026-12-31 BTC-USDT fell from 78,582.2
to 49,997.9 (**−36.4%**). The strategy was in the market only 38 times, for about 21 hours
of the 2,904-hour window, and still lost 0.93% — 0.51% of that in fees (−429.23 USDT gross,
−505.61 USDT commission). So it did not make money in this window; what it did was stay
in cash and lose little while the asset fell by a third. The low win rate is by design:
the middle-band target usually sits farther away than the 2-ATR stop (average winner 15.76
vs average loser −39.02 USDT). The filters are the part that held: the ADX < 25 rule kept
it out of most of the downtrend.

**Two bar-data artefacts, stated plainly.** In 2 of the 38 entries (2026-09-10 12:35 UTC
and 2026-10-15 02:25 UTC) the market buy filled at the bar-close estimate while the next
quote was already through the stop level, so the simulated venue rejected the stop
(*"stop trigger … is already through the market"*) and `risk.exit` closed the position at
market on the same timestamp (−46.34 and −70.54 USDT). This comes from bar data with no
ticks inside the bar; on tick data the stop would have rested. The other 3 `market` exits
are the 20-bar time stop.

## Reproduce the run

From the repository root, with .NET SDK 10 (the build was made with 10.0.405):

```sh
# 1. Catalog: the instrument record and the 5-minute bars
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog \
  --file examples/community/minikwave-band-dip/okx-btc-usdt.instrument.json

python3 examples/community/minikwave-band-dip/fetch_okx_btc_usdt_5m.py okx-btc-usdt-5m.csv
# prints: wrote 34848 bars … sha256: ccb5f6cb153d94e62cb5b57dc7347ca6919271b301271d5cf487b3e534284ba4

dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file okx-btc-usdt-5m.csv --kind bars \
  --instrument bx-market:v2/OKX/BTC-USDT \
  --candle-series bx-candle:v2/OKX/BTC-USDT/minute/5/last/provider \
  --timestamp-format unix_ms

# 2. Validate the document against the catalog (exit 0, "valid (0 warnings)")
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/minikwave-band-dip/strategy.json --catalog ./catalog

# 3. Backtest (exit 0; writes reports/community-band-dip/)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/minikwave-band-dip/backtest.json --output ./reports
```

The run prints this summary (and writes `reports/community-band-dip/result.json`, which is
the `result.json` submitted here):

```text
Backtest community-band-dip (BACKTESTER-001)
  Period:      2026-09-01T00:05:00.0000000Z -> 2026-12-31T00:00:00.0000000Z
  Iterations:  34848 in 2.490s
  Orders:      117   Positions: 38 (closed 38, open 0)
  Win rate:    26.3 %   Winners: 10   Losers: 28   Avg duration: 00:32:53.6842105
  [USDT] start 100,000.00  end 99,065.163674  pnl -934.836326 (-0.93%)  realized -934.836326  unrealized 0.00  fees 505.606326
           max drawdown 938.600286 (0.94%)  sharpe -5.86  sortino -5.95  profit factor 0.14  expectancy -24.60
  [BTC] start 1.00  end 1.00  pnl 0.00 (0.00%)  realized 0.00  unrealized 0.00  fees 0.00
```

Running the same command twice reproduces identical orders, fills, positions and equity
(checked: the two result files are equal apart from `runStarted`, `runFinished` and
`elapsedSeconds`).

On a minimal Linux container without ICU, add `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1`
(for example as an environment variable) when running the CLI. If MSBuild's shared compiler is
unavailable there (`MSB3883 ... No such file or directory`), build once with
`dotnet build src/Bytex.Cli -p:UseSharedCompilation=false` and add `--no-build` to the
`dotnet run` commands. The steps above were executed this way for the reported result.

If OKX changes its instrument metadata, use the pinned `okx-btc-usdt.instrument.json`
above rather than re-fetching (`catalog fetch-instruments --path ./catalog --venue OKX
--quote USDT` also works today and stores the same record, with the fee rates 0.0008 /
0.001, which the result depends on).

## Files

| File | What it is |
| --- | --- |
| `README.md` | This document: idea, rules, data, results, reproduction |
| `strategy.json` | Engine version 2 strategy document (the strategy) |
| `backtest.json` | Runnable Engine backtest configuration for the run above |
| `result.json` | The Engine's JSON result of that configuration |
| `fetch_okx_btc_usdt_5m.py` | Public OKX download script that regenerates the CSV |
| `okx-btc-usdt.instrument.json` | The OKX BTC-USDT instrument record the catalog held during the run |

## Limitations

- Long-only spot strategy: it only makes money on rebounds inside the window and cannot
  profit from a sustained fall.
- One pair, one 121-day window, 38 trades: enough to verify the mechanics, not enough to
  claim an edge. The negative result above is reported as it came out of the engine.
- Decisions are made at bar close only; the stop is a venue order and fills on the bar's
  OHLC path, with the two bar-data artefacts described above.
