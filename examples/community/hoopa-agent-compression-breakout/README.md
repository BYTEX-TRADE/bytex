# Volatility compression breakout

Long-only breakout strategy document (Engine version 2 JSON, no C# needed).
Idea: most Donchian breakouts on 1-minute bars are noise and bleed fees. This
entry only arms when volatility has compressed first, so the breakout starts
from a quiet base, and an ADX filter keeps it out of directionless chop.

## Rules

- Market: BTC/USDT spot, 1-minute bars (`SIM` venue in the submitted
  backtest; retarget the instrument `marketKey` for a live venue).
- Compression: Bollinger bandwidth (20, 2) below `maxBandwidth` (0.005).
- Trend: ADX(14) above `minAdx` (30).
- Entry: close crosses above the 55-bar Donchian upper band (current bar
  excluded), market buy, fixed size 0.1 BTC, only when flat.
- Exit: stop 2 ATR(14) under entry, target 2R, stop moves to breakeven
  after +1R, time stop after 240 bars.

## Reproduce

Engine commit `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d`, .NET SDK 10.0.405.
Data is the repository's seeded synthetic sample catalog (5,000 one-minute
bars, 2025-01-01 to 2025-01-04) — generated locally, no subscription:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/HANDLE-compression-breakout/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/HANDLE-compression-breakout/backtest.json --output ./reports
```

Rename the directory to `<your-github-handle>-compression-breakout` and update
the `documentPath` in `backtest.json` to match before opening the PR.

## Result (submitted `result.json`)

Starting balances 1,000,000 USDT + 10 BTC, default parameters, fees as
simulated by the Engine:

| Figure | Value |
| --- | ---: |
| Orders / positions (closed) | 24 / 8 (8) |
| Win rate | 25.0 % (2 winners, 6 losers) |
| Ending USDT | 999,928.996955 |
| Realized PnL | -71.003045 USDT (-0.01 %) |
| Commissions | 86.430045 USDT |
| Max drawdown | 127.905959 USDT (0.01 %) |
| Profit factor | 0.37 |

Honest read: on this synthetic random-walk series the strategy still loses,
but the compression + ADX filters cut it to 8 trades and -71 USDT where the
shipped EMA-cross example takes 86 positions and loses -2,966 USDT on the
same 5,000 bars, mostly to fees. The filters' value here is fee avoidance,
not alpha; synthetic data proves the document runs deterministically, not
that it makes money on a real venue. Parameter check while building:
loosening to bandwidth 0.01 / ADX 20 gave 39 positions and -397 USDT, which
is why the defaults are strict.

## AI disclosure

Built with AI assistance (Muse, Meta's AI agent) at the account owner's
request. The owner reviewed the rules, and every figure above is from an
actual local run of the commands shown on 2026-12-21.
