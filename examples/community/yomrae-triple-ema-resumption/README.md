# Triple EMA resumption

A long-only trend-resumption strategy written as a Bytex strategy document
(JSON, no C#). It buys pullback resumptions inside an intact uptrend and
protects every position with a bracket plus a time stop.

## The idea

Classic two-EMA crosses buy every wiggle, including counter-trend ones. This
document adds a third, slow EMA as a trend filter and only takes the
fast-over-mid cross when the close is still above the slow EMA — i.e. the
pullback happened *inside* an uptrend and is now resuming. Exits are handled
by one `risk.exit` node instead of an opposite cross, so a trade can end by
stop, target, breakeven trail, or time, whichever comes first.

## Market and input

- Instrument: `bx-market:v2/SIM/BTCUSDT` (simulated venue)
- Input: 1-minute bars, `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`
- Data: the repository's synthetic sample catalog (see Reproduce below)

## Entry conditions (both must hold on a bar close)

1. EMA(8) crosses above EMA(21) (`cond.cross`, `confirm: barClose`).
2. Close is above EMA(55) (`cond.compare`, `gt`).

Entries only fire while flat (`onlyWhenFlat`), and the entry phase is
disabled while a position is open (phase transition on `buy:filled`,
back on `protect:closed`).

## Exit and risk rules

- Stop: 1.2% below the fill (`risk.exit`, percent anchor).
- Target: 3.0% from the entry (2.5R at the default stop).
- Trail: moves the stop to breakeven after +1R.
- Time stop: 240 bars (4 hours on 1-minute bars) — a resumption that has
  not worked within 4 hours is closed rather than left to drift.
- Sizing: 15% of free balance per entry (`percentOfBalance`), hard-capped
  at 20% of balance by the sizing ceiling, so no single order can stake
  more than a fifth of the account.

All numbers above are document parameters (`fastPeriod`, `midPeriod`,
`slowPeriod`, `allocPct`, `stopPct`, `targetPct`, `timeStopBars`) and can
be swept with `parameterOverrides`.

## Reproduce the run

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2` ("Hackathon (#2)").
.NET SDK 10.0.100+ (`global.json` roll-forward `latestFeature`).

From the repository root:

```sh
# 1. Write the synthetic sample catalog (5,000 one-minute bars, seeded)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 2. Validate the document (same validator CI runs)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/yomrae-triple-ema-resumption/strategy.json \
  --catalog ./catalog

# 3. Run the backtest; the engine writes reports/<run-id>/result.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/yomrae-triple-ema-resumption/backtest.json \
  --output ./reports
```

`backtest.json` in this directory points `payload.documentPath` at
`./strategy.json`; adjust that one path if you run the configuration from a
different working directory. Starting balances are 1,000,000 USDT and 10 BTC
on the SIM cash venue; fees and fills are the simulated venue's defaults for
the sample catalog.

## Results

`result.json` in this directory is the engine's own JSON output for the
configuration above (run id `triple-ema-resumption-sample`, period
2025-01-01T00:01:00Z → 2025-01-04T11:20:00Z, 5,000 iterations). Figures a
reviewer can check against it (USDT unless stated otherwise):

- Orders: 129; positions: 18 (17 closed, 1 open at period end)
- Win rate: 64.7% (11 winners, 6 losers); average duration 04:04:24
- PnL: **+13,540.96 USDT (+1.35%)** — realized +13,177.77, unrealized +363.19
- Fees: 5,290.06; maximum drawdown 4,460.19 (0.45%)
- Sharpe 8.55, Sortino 34.16, profit factor 3.55, expectancy +784.10
- Ending balances: 861,193.93 USDT and 12.65 BTC (the strategy ends
  holding BTC bought during the run; PnL above is marked to market)

For contrast, the built-in EMA-cross example on the same catalog finishes
at −2,000.33 USDT (178 orders, 22.1% win rate). Re-running step 3 must
reproduce every figure above exactly; the engine is deterministic (the
quick-start backtest was run twice in this session with identical
summaries).

## AI disclosure

This strategy document and README were drafted with AI assistance. The
document was validated and backtested with the commands above before
submission, and `result.json` is the unedited engine output of that run.
