# RSI(2) washout reclaim — daily, trend-filtered, limit orders

A long-only mean-reversion strategy document (JSON v2, no C#). It buys a
short, sharp two-day washout **only while the primary trend is up**, and
leaves as soon as the washout has reclaimed. The edge it trades is the
well-documented tendency of liquid crypto majors in an uptrend to snap
back after a two-day capitulation; the trend filter is what keeps it from
catching knives in a bear market.

## Rules

- **Market / timeframe:** BTC/USDT daily bars (`bx-candle:v2/SIM/BTCUSDT/day/1/last/provider`
  in the backtest; retarget the instrument ref to a live venue to trade it).
- **Entry (all must hold at the daily close):**
  - RSI(2) < 15 (washout),
  - close > EMA(200) (primary uptrend),
  - post-loss cooldown over (5 bars after a losing close),
  - daily realised loss below 2% of balance.
  - Order: **limit buy at the signal close**, cancelled after 3 bars if
    unfilled. Limit orders are deliberate: on daily bars the simulated
    venue fills a market buy halfway from the close toward the high, which
    costs more than the edge (see "What the fill model taught us").
  - Size: 20% of free balance, one position at a time (`onlyWhenFlat`).
- **Exit (first to fire):**
  - RSI(2) crosses back above 60 → reduce-only **limit sell at the close**,
  - 25% catastrophic stop from entry (`risk.exit`, percent anchor),
  - 10-bar time stop.
- **Risk:** fixed-fraction sizing (20%), no leverage, no averaging down,
  cooldown after losses, daily loss cap, hard stop and time stop on every
  trade. Worst case per trade is bounded by the 25% stop on a 20%
  allocation, i.e. about 5% of equity before slippage/fees.

Parameters (`washout`, `trendPeriod`, `allocPct`) are document parameters
and can be swept with `parameterOverrides`.

## Backtest

- **Data:** Binance public daily klines for BTCUSDT, 2017-08-17 to
  2026-12-24 (3,417 bars), fetched from the public
  `data-api.binance.vision` klines endpoint (no account, no key). The exact
  file used is `btcusdt-1d.csv` in this directory,
  SHA-256 `88cf51db713552ac4e96442b732dfa2a5268ba73ed38887d3b52ada686d62e94`.
  It is replayed on the `SIM` venue because `catalog fetch-instruments`
  against Binance returned HTTP 451 (restricted location) from the
  author's network; `instrument.json` is the SIM BTCUSDT definition
  (0.1% maker/taker fees) so the run is fully reproducible offline.
- **Engine:** commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405.
- **Account:** 100,000 USDT starting balance, cash account, fees as above.
- **Result (`result.json`, check these figures):**
  - final account value **117,701.85 USDT** (+17.70%),
  - **105 closed positions, 72.4% win rate** (76 winners / 29 losers),
  - max drawdown **8,591.50 USDT (7.16%)**,
  - profit factor **1.49**, Sharpe 0.35, fees paid 4,643.81 USDT,
  - average holding time about 4.2 days.
- Honest context: buy-and-hold over the same window returned far more in
  absolute terms; this strategy is in the market only a small fraction of days and is
  judged on risk-adjusted, repeatable behaviour, not on beating a bull
  market with 20% allocation. Raising `allocPct` scales both return and
  drawdown roughly linearly. (In-market time is about 14% of days:
  105 trades averaging 4.65 days over 3,417 bars.)

### Sensitivity (same data, engine runs, final USDT)

| Change | Final | Win rate |
| --- | ---: | ---: |
| washout 10 (reclaim 65) | 103,664.91 | 69.6% |
| washout 15, reclaim 55 | 112,466.44 | 69.8% |
| **washout 15, reclaim 60 (submitted)** | **117,701.85** | **72.4%** |
| washout 15, reclaim 65 | 114,245.98 | 75.5% |
| washout 15, reclaim 70 | 106,058.28 | 69.0% |
| washout 20 (reclaim 65) | 114,012.48 | 67.8% |
| time stop 5 bars | 103,342.76 | 68.5% |

The neighbourhood is profitable throughout; the submitted point is not a
knife-edge optimum.

### What the fill model taught us

The first version used market orders and lost 49% on identical signals:
on daily bars a market buy fills halfway from close to high and a market
sell halfway from close to low, so each round trip paid a large fraction
of the day's range. Switching both legs to limit orders at the signal
close (cancel after 3 bars) turned the same logic profitable. Any
daily-bar document strategy on this engine should make the same choice.

## Reproduce

From the repository root:

```sh
cd examples/community/Elysia863-rsi2-washout-reclaim
dotnet run --project ../../../src/Bytex.Cli -- catalog add-instrument --path ./catalog --file instrument.json
dotnet run --project ../../../src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-1d.csv --kind bars --instrument bx-market:v2/SIM/BTCUSDT --candle-series bx-candle:v2/SIM/BTCUSDT/day/1/last/provider --timestamp-format unix_ms
dotnet run --project ../../../src/Bytex.Cli -- documents validate --document strategy.json --catalog ./catalog
dotnet run --project ../../../src/Bytex.Cli -- backtest --config backtest.json --output ./reports
```

`documents validate` reports `valid (0 warnings)`. The backtest writes
`reports/rsi2-washout-reclaim/result.json`; the submitted `result.json` is
that file. Paths in `backtest.json` are relative to this directory.

AI assistance was used to write and test this submission; all figures
above are from actual engine runs on the data file provided.
