# Lower-band reclaim

A long-only mean-reversion strategy document (Engine strategy document format
v2, no C#) for `bx-market:v2/SIM/BTCUSDT` on 1-minute bars.

## Idea

Most "buy the lower band" rules catch a falling knife: they buy while price is
still stretching away from the mean, and a tight stop under the band gets
shaken out by 1-minute noise. This strategy waits for evidence that the
washout is over, and gives the trade room to breathe:

- **Entry:** the close crosses back **above** the lower Bollinger band
  (20 bars, 2σ, confirmed on bar close) **and** RSI(14) is still below 35 —
  price has reclaimed the band, but momentum has not recovered yet, so the
  trade is not chasing a move that already left.
- **Exit (`risk.exit`):** stop at the lower band minus **4×ATR(14)** (wide
  enough that ordinary 1-minute noise does not stop the trade out), target at
  the **upper band**, time stop after **1440 bars** (one day).
- **Sizing:** `riskPercent` 0.5% per trade, capped at 25% of the free quote
  balance. One position at a time, long only, market orders.

Parameters (`bandPeriod`, `bandK`, `rsiCap`, `bufferAtr`, `riskPct`) are
exposed in `strategy.json` with the defaults above.

Honest note on tuning: the first version of this idea (stop 0.5×ATR under the
band, target at the middle band) lost heavily on the sample data — 886 trades,
fees ate everything. The wide stop and upper-band target are what make the
reclaim trigger workable at 1-minute resolution with 0.1% fees. That is a
finding about fee drag and stop placement, not a claim of live profitability.

## Data

Synthetic sample catalog written by the examples project — deterministic
random-walk 1-minute bars, seed 7, starting 2025-01-01T00:00Z at 50,000 USDT.
This run used **50,000 bars** (2025-01-01T00:01Z → 2025-02-04T17:20Z).
Instrument fees in the sample catalog: 0.1% maker / 0.1% taker.
Starting balances: 100,000 USDT, 0 BTC. No parameter overrides.

Catalog file checksums from this run (SHA-256):

- bars parquet segment: `4a49ccc819d3dbaeb5b3cc723935117c4c3ad15ac2d2ceb4200efe576f6a1a7a`
- instrument definition: `1609235db73fe2f6091842c8ee0a6834e39d9e16f8c3a51e27835f711cb1fe3a`

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2` (.NET SDK 10.0.405,
Ubuntu 24.04.5 LTS x86_64).

## Reproduce

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 50000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/akravane-lower-band-reclaim/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/akravane-lower-band-reclaim/backtest.json \
  --output ./reports
