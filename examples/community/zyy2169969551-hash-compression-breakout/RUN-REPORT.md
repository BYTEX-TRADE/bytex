# BYTEX run report

GitHub username: `zyy2169969551-hash`
Repository: https://github.com/BYTEX-TRADE/bytex
Engine commit: `a0e400c` (Hackathon (#2))
Date run: 2026-12-18 (Asia/Shanghai)
Environment: Ubuntu 24.04, x86_64, .NET SDK 10.0.405 installed into the
user directory (`~/.dotnet`) from Microsoft's official SDK tarball.

## What I ran

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- backtest-ema-cross
# then the same command a second time (determinism check)
```

- `dotnet build`: succeeded, 0 warnings, 0 errors, 4m09s wall clock
  (first build, includes restore).
- Quick-start EMA-cross backtest: 5,000 seeded synthetic one-minute bars,
  period 2025-01-01T00:01Z to 2025-01-04T11:20Z, starting balances
  1,000,000 USDT + 10 BTC. Summary from my machine, verbatim:

```
Orders:      178   Positions: 86 (closed 86, open 0)
Win rate:    22.1 %   Winners: 19   Losers: 67   Avg duration: 00:35:41.8604651
[USDT] start 1,000,000.00  end 997,999.67  pnl -2,000.33 (-0.20%)  realized -2,000.33  unrealized 0.00  fees 4,544.20
         max drawdown 2,359.88 (0.24%)  sharpe -8.72  sortino -8.95  profit factor 0.60  expectancy -23.26
[BTC] start 10.00  end 10.00  pnl 0.00 (0.00%)
```

- Determinism: the second run produced identical orders, fills, summary
  figures and log lines. The only differences in the full logs were the
  random run/instance IDs and elapsed time (0.856s vs 0.881s). The
  engine's determinism claim held on this input.

## Observations

- The reference strategy loses money on the seeded synthetic data, and
  fees (4,544.20 USDT) are more than twice the net loss: turnover, not
  direction, is the dominant cost on 1-minute bars. The summary makes
  that impossible to miss, which is exactly what a backtester should do.
- Exact decimal money shows up in the fills (commissions to 8 decimal
  places, partial fills splitting 0.5 into 0.123680 + 0.376320), and the
  order lifecycle logging (submitted/accepted/filled) is complete enough
  to audit a run from the log alone.
- Friction for a newcomer: the .NET 10 SDK requirement (pinned in
  `global.json`) and building from source, since packages are not on
  nuget.org yet. Once the SDK exists, the quick start is two commands
  and the build is warning-free with code style enforced.
- Synthetic seeded data exercises the engine end to end; it says nothing
  about profitability. Any strategy conclusion needs archived real bars
  with source, period and checksum recorded.

## Also done in the same session

- Community strategy (compression breakout) built as a plugin and
  backtested on the 20,000-bar sample catalog; `result.json` reproduced
  exactly on re-run. See the community submission.
- Chaikin Money Flow indicator implemented with tests, factory
  registration, API surface, docs row and changelog entry. See the
  indicator issue/PR.
