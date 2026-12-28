# RSI dip in an uptrend

A mean-reversion strategy with a trend filter, as a version 2 strategy document
(`strategy.json`). The idea: only buy weakness when the broader trend is still
up, and get out on the recovery rather than holding for a trend move.

## Rules

- **Market / input:** BTC/USDT spot, 1-minute candles (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` in the backtest; point the document at a live venue's series to run it in a sandbox node).
- **Entry:** RSI(14) stays below 50 for 2 consecutive bars **and** the close is above the 20-bar EMA. Market buy, fixed size 0.05 BTC, only when flat.
- **Exit:** RSI(14) recovers above 60 (`act.close`), or the protective exit fires first.
- **Risk:** `risk.exit` places a stop 2 ATR below the fill and a target at 2R. No trailing.
- **Sizing:** fixed 0.05 BTC per entry, one position at a time (`onlyWhenFlat`).

All thresholds are document parameters (`rsiPeriod`, `dipLevel`, `exitLevel`,
`trendPeriod`, `holdBars`, `stopAtr`, `size`) and can be overridden from the
backtest configuration.

## Reproduce the reported run

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405.
The data is the engine's own seeded synthetic series — no subscription and no
redistribution question: `write-sample-catalog` generates 20,000 deterministic
random-walk minute bars (seed 7, starting price 50,000) for `SIM/BTCUSDT`
starting 2025-01-01. Starting balances 1,000,000 USDT + 10 BTC, cash account,
instrument maker/taker fees 0.1% as defined by the sample instrument.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/Townsvilledh-rsi-dip-trend/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/Townsvilledh-rsi-dip-trend/backtest.json --output ./reports
```

`backtest.json` writes to `./reports`; the submitted `result.json` is
`reports/townsvilledh-rsi-dip-trend/result.json` from that run. Paths in
`backtest.json` are relative to the repository root.

## Result (checkable figures, USDT)

From `result.json` / the run summary, 20,000 bars,
2025-01-01T00:01Z to 2025-01-14T21:20Z:

| Figure | Value |
| --- | ---: |
| Orders | 605 |
| Positions (closed / open) | 167 (167 / 0) |
| Win rate | 2.4% (4 winners, 163 losers) |
| Ending USDT | 998,559.098244 |
| Realized P&L | -1,440.901756 USDT |
| Fees | 1,154.608756 USDT |
| Max drawdown | 1,445.625002 USDT (0.14%) |

Honest read: on this synthetic 1-minute series the strategy loses, and fees
are most of the loss — it trades far too often for 0.1% taker fees, and the
2-ATR stop on minute bars exits most entries before the RSI recovery. The
entry rule itself does what it says (every fill is a dip inside an uptrend by
construction); making it viable would need a longer timeframe, a deeper dip
level, or a wider stop. I am submitting it as a correct, reproducible
document, not as a profitable one.

AI assistance was used; the document, validation and backtest were run and
checked by me. Contribution licensed Apache-2.0 per CONTRIBUTING.md.
