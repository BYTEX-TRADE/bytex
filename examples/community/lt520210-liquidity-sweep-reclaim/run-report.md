# Run report: BYTEX engine from source (Linux x64, .NET 10)

Real run on 2026-12-28. AI assistance was used to operate the terminal
and write this report, as allowed by the hackathon rules; every number
below is real output, full logs in `engine-run/`.

## Environment

- OS: Ubuntu 24.04, Linux x64 (kernel 7.0.0-58-generic)
- .NET SDK: 10.0.405 (installed user-locally via dotnet-install,
  channel 10.0; repo `global.json` pins 10.0.100 with
  `rollForward: latestFeature`, accepted without changes)
- Repo: BYTEX-TRADE/bytex at commit `0cc833d`

## What was run

1. `dotnet build` (full solution) — **Build succeeded, 0 warnings,
   0 errors**, 4m31s cold (restore + all adapters/tests/bench).
   Log: `engine-run/01-build.log`.
2. Shipped example: `dotnet run --project examples/Bytex.Examples --
   backtest-ema-cross` — 5,000 synthetic bars, 178 orders, 86 closed
   positions, −0.30% on the sample (fees dominate the toy example;
   reported as-is). Log: `engine-run/02-ema-example.log`.
3. `bytex documents validate --document strategy.json` →
   `Liquidity sweep reclaim: valid (0 warnings)`, also valid with
   `--catalog`. Logs: `04-validate.log`, `06-validate-with-catalog.log`.
4. Catalog: `catalog add-instrument` (SIM BTCUSDT spot, 0.1% maker/taker)
   then `catalog import-csv` of 10,770 real Binance BTCUSDT 4h bars
   (2022-01→2026-11, monthly files verified against Binance official
   SHA-256) → `Imported 10770 bars`, catalog info shows no streaming
   blockers. Logs: `05a/05/05b-*.log`.
5. `bytex backtest --config backtest.json`, **run twice**: identical
   positions both times (`positions.csv` SHA-256
   `93ca073d79509ef8049338aa098a328d117e929ee0903c1c71b2353b6e185f07`;
   `result.json` differs only in run timestamps/elapsed).
   Logs: `07-backtest-run1.log`, `08-backtest-run2.log`.

## Engine result (liquidity-sweep-reclaim, BTCUSDT 4h)

- 56 positions, all closed; 168 orders; 10,770 iterations in ~3.5s
- 100,000 → 126,419.74 USDT (**+26.42%**), fees 6,089.88 USDT
- Max drawdown 6.07%, win rate 48.2% (27W/29L), profit factor 2.25
- Expectancy +471.78 USDT, Sharpe 1.07, Sortino 2.26

Cross-check: an independent Python mirror of the same document logic
(`verify.py`, conservative fills) gives 56 trades, +27.16%, PF 2.27 —
agreement within 0.74pp, difference is fill modelling. Details and
weaknesses (thin 2025–26 out-of-sample, loses on ETH/BNB) are in the
strategy README; nothing is hidden.

## Friction found (honest notes)

- First `catalog import-csv` fails with an unhandled exception if the
  instrument is not yet in the catalog ("add it first with
  'catalog add-instrument'"). The message is clear, but a clean error
  instead of a stack trace would help first-time users. The docs'
  CLI page does show `add-instrument` before `import-csv`; the
  strategy README now includes both steps in order.
- `dotnet-install` extraction initially failed because the machine's
  `/tmp` is a 512MB tmpfs; setting `TMPDIR` to a disk path fixed it.
  Not a BYTEX issue, recorded for reproducibility.
- Cold full-solution build took 4m31s on this VM; subsequent CLI runs
  start in well under a second, backtest itself ~3.5s for 10,770 bars.

## Reproduce

See the strategy README "Reproduce" section (validate → add-instrument
→ import-csv → backtest), plus `python3 verify.py` for the mirror.

GitHub: @lt520210 · Discord: pending verification
