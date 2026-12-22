# Squeeze release long

Long-only volatility-compression breakout as a version 2 strategy document.
Distinct from the shipped examples: entry requires Bollinger bandwidth to have
been compressed (width z-score over 50 bars below -0.5, held 3 bars) *before*
price closes above the upper band, with an RSI cap so the release is not bought
after it is already extended.

## Rules

- Market/timeframe: BTCUSDT, 1-minute bars in `strategy.json` (retarget the
  instrument ref for other symbols/timeframes).
- Entry (all true, bar close): width z-score < -0.5 held 3 bars; close crosses
  above Bollinger(20, 2) upper; RSI(14) < 65; not in post-loss cooldown (12 bars).
- Sizing: risk 1% of balance against the stop, capped at 25% of balance notional.
- Exit: stop 1.5 x ATR(14) below entry, target 2R, trail to breakeven after 1R.

## How this differs from Phased Squeeze Breakout (PR #3066)

Another community submission, "Phased Squeeze Breakout" (PR #3066), also
trades a volatility squeeze, so the distinguishing combination of this
strategy is stated explicitly. Entry here is not a plain band breakout: it
requires the Bollinger width z-score (over 50 bars) to stay below -0.5 for
3 held bars before the close crosses above the upper band, plus an RSI(14)
cap of 65 so an already-extended release is skipped, plus a 12-bar
post-loss cooldown. Sizing is risk-based (1% of balance against the stop,
capped at 25% of balance notional), and exits are fixed by rule: 1.5 x
ATR(14) stop, 2R target, breakeven trail after 1R. That gate + cap +
cooldown + risk-cap + ATR/R-exit combination is what a reviewer should
compare against #3066; the shared "squeeze" idea alone is not the claim.

## Data, seed, fee and fill assumptions

Two different runs are reported below; do not mix their assumptions.

- Engine run (`result.json`): data is the repo's own synthetic catalog,
  written by `write-sample-catalog ./catalog 5000`. That command calls
  `TestData.RandomWalkBars` with no seed argument, so the generator uses
  its default `seed = 7` (start price 50,000, first bar 2025-01-01T00:01Z,
  5,000 x 1m SIM BTCUSDT bars) — same seed and bar count reproduces the
  same series. `backtest.json` itself sets no fee or fill fields; fills and
  fees are whatever the Engine simulated for that catalog/instrument, and
  the total fees it reported are 2,808.43 USDT in `result.json`.
- Independent Python harness (`harness-result.json`, not Engine output):
  its own assumptions — next-open fills, 0.10% fee per side, intrabar
  stop/target checks. Its synthetic series is a separate 3,000-bar
  generator (also labelled seed 7, but not the Engine catalog series), so
  harness figures are a logic sanity check only and are not comparable
  line-by-line with the Engine `result.json` fee total above.

## Reproduce

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/satriapertala-squeeze-release-long/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/satriapertala-squeeze-release-long/backtest.json --output ./reports
```

`backtest.json` expects a local catalog at `./catalog` with
`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` bars, starting balance
100,000 USDT. Contributor directory: satriapertala-squeeze-release-long (GitHub: satriapertala).

## Independent check (author-run, not Engine output)

The author also ran the same rules in a small independent Python harness
(next-open fills, 0.10% fee per side, intrabar stop/target) to sanity-check the
logic before submission; figures are in `harness-result.json`:

- Synthetic seeded series (3,000 x 1m, seed 7): 6 trades, 3 wins,
  net -94.23 USDT on 100,000, max drawdown 270.88.
- Kraken XBTUSD 1h public OHLC (721 bars): 3 trades, 1 win,
  net +385.56 USDT on 100,000, max drawdown 471.32.

Small samples; no profitability claim. The Engine `result.json` from the
command above is the figure a reviewer should check.

## Engine run (author-run, 22 Dec 2026)

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.100,
Linux x86_64. Catalog generated with the repo's own sample writer
(synthetic SIM BTCUSDT 1m bars, not market data; `TestData.RandomWalkBars`
default seed 7, see "Data, seed, fee and fill assumptions" above):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/satriapertala-squeeze-release-long/strategy.json --catalog ./catalog
# Squeeze release long: valid (0 warnings)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/satriapertala-squeeze-release-long/backtest.json --output ./reports
```

`result.json` in this directory is that Engine output. Checkable figures
(USDT): period 2025-01-01T00:01Z to 2025-01-04T11:20Z, 5,000 bars,
171 orders, 57 closed positions (17 winners / 40 losers, win rate 29.8%),
start 100,000.00, end 97,703.47, PnL -2,296.53 (-2.30%),
fees 2,808.43, max drawdown 2,496.70 (2.50%). The synthetic series is a
random walk and 1-minute churn makes fees dominate; this is a correctness /
reproducibility result, not a profitability claim. Sizing note: riskPercent
sizing measures risk against the Bollinger middle band wired into the order
node's stop input (validator requires a stop price); the protective exit
remains 1.5 x ATR.
