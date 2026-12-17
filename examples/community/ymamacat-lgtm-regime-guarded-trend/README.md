# Regime-Guarded Trend

A long-only C# strategy that treats an EMA cross as a suggestion, not an
order. It was written against one observed failure: the bundled EMA-cross
example, run on the deterministic sample catalog, opens 86 positions in
5,000 one-minute bars and pays 4,544.20 USDT in fees to lose 2,000.33 USDT.
Most of those crosses are noise — the fast EMA barely clears the slow one,
and the 0.10% taker fee on each side costs more than the move earns. This
strategy refuses those entries and exits on volatility stops instead of
waiting for the opposite cross.

- **Market / input:** SIM BTCUSDT spot, 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`), the sample instrument from `examples/Bytex.Examples/TestData.cs` (0.10% maker/taker fee).
- **Indicators:** EMA(10), EMA(30), ATR(14), all from `Bytex.Indicators`.
- **One position at a time, long only, flat on stop.** No API key, no live venue: backtest/sandbox only as submitted.

## Entry — every guard must pass

1. **Separated trend:** `(EMA10 − EMA30) / close ≥ 0.0012`. A fresh cross where the EMAs merely touch is not enough.
2. **Price confirms:** close above EMA30.
3. **Slow EMA rising:** EMA30 higher than it was 10 bars ago.
4. **Tradable volatility regime:** `0.0003 ≤ ATR / close ≤ 0.0035`. Below the band the expected move cannot pay the fee; above it the regime is too disorderly to size safely.
5. **Cooldown:** at least 60 bars since the last exit, so a choppy range cannot re-enter on the next bar.

## Exit — first trigger wins

- **Hard stop:** close at or below `entry − 2 × ATR`.
- **Trailing stop:** close at or below `peak close since entry − 2.5 × ATR`.
- **Trend break:** EMA10 crosses below EMA30.

## Position sizing and risk

Quantity is derived from the loss the hard stop would realise, not fixed:
`quantity = riskBudget / (2 × ATR)`, where `riskBudget` is 0.005% of the
quote-currency (USDT) balance — 50 USDT on the sample account — capped at
0.5 BTC however small the ATR gets. A wider ATR therefore buys less, never
more. The decision rules live in `RegimeGuard.cs` as plain decimals in,
decision out, so they are unit-tested without an engine
(`tests/RegimeGuardTests.cs`, 10 cases); `RegimeGuardedTrend.cs` only wires
them to the strategy SDK and exposes the assembly as a plugin.

## Reproduce the reported run

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`, .NET SDK 10.0.405,
Linux. The dataset is generated, not downloaded: `write-sample-catalog`
writes the sample instrument and 5,000 deterministic random-walk minute bars
(seed 7, start price 50,000, from 2025-01-01T00:01Z) — the same catalog the
bundled EMA-cross config consumes. Starting balances 1,000,000 USDT + 10 BTC,
cash account, `ohlcPath` bar execution, parameters exactly as in
`backtest.json`. From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet build examples/community/ymamacat-lgtm-regime-guarded-trend/RegimeGuardedTrend.csproj
mkdir -p plugins/regime-guarded-trend
cp examples/community/ymamacat-lgtm-regime-guarded-trend/bin/Debug/net10.0/RegimeGuardedTrend.dll plugins/regime-guarded-trend/
dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest \
  --config examples/community/ymamacat-lgtm-regime-guarded-trend/backtest.json --output ./reports
```

Copy **only** `RegimeGuardedTrend.dll` into the plugin directory. Pointing
`--plugins` at a build output folder that also contains venue adapter
assemblies registers those adapters twice and the run fails before the
backtest starts. The engine writes `reports/regime-guarded-trend-sample/result.json`;
the submitted `result.json` is that file. Rerunning reproduces every figure
below exactly (only the run timestamps and elapsed time differ).

Unit tests:

```sh
dotnet test examples/community/ymamacat-lgtm-regime-guarded-trend/tests/RegimeGuardedTrend.Tests.csproj
```

## Results — read the caveat first

The sample catalog is a **synthetic random walk**. It has no exploitable
trend by construction, so a near-zero result is not evidence of an edge and
this README does not claim one. What the run does show is the mechanism the
strategy was built for: turnover and fees collapse relative to trading every
cross, on identical data, balances, and fee schedule. Sizing also differs
(risk-based, ≈0.31 BTC average, vs the example's fixed 0.5 BTC), which
accounts for part of the fee difference; the rest is 25 positions instead
of 86.

| 5,000 bars, USDT | EMA-cross example | Regime-Guarded Trend |
| --- | ---: | ---: |
| Orders | 178 | 50 |
| Positions (closed) | 86 | 25 |
| Win rate | 22.1% | 44.0% (11 W / 14 L) |
| Fees | 4,544.20 | 832.84 |
| PnL | −2,000.33 (−0.20%) | −11.06 (−0.001%) |
| Ending USDT balance | 997,999.67 | 999,988.94 |
| Max drawdown | 2,359.88 (0.24%) | 529.47 (0.05%) |
| Profit factor | 0.60 | 0.99 |

Figures a reviewer can check in `result.json`: `totalOrders` 50,
`totalPositions` 25, USDT `endingBalance` 999988.94, `totalCommissions`
832.84, `maxDrawdown` 529.47, win rate 0.44. All amounts are USDT; the BTC
balance ends where it started (10 BTC) because every position is closed.

### Parameter sensitivity, disclosed

The defaults above were not the only values tried on this catalog, and the
spread is the honest part: on a random walk these differences are mostly
noise, which is exactly why no parameter set here should be read as tuned.

| min separation | cooldown | trailing ATR | positions | fees (USDT) | PnL (USDT) |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 0.0008 | 60 | 2.5 | 36 | 1,203.30 | −496.23 |
| **0.0012 (submitted)** | **60** | **2.5** | **25** | **832.84** | **−11.06** |
| 0.0015 | 120 | 2.5 | 19 | 621.08 | −690.52 |
| 0.0020 | 120 | 3.0 | 11 | 364.76 | −239.08 |
| 0.0015 | 240 | 3.0 | 12 | 394.17 | −122.94 |

Every variant loses less than the 86-position baseline and pays a fraction
of its fees; none of them proves profitability. The next honest step is the
same configuration on archived real bars, which needs a data catalog this
submission does not redistribute.

## Files

| File | What it is |
| --- | --- |
| `RegimeGuard.cs` | Entry/exit/sizing rules, engine-free and unit-tested. |
| `RegimeGuardedTrend.cs` | Strategy + plugin registration for `--plugins`. |
| `RegimeGuardedTrend.csproj` | Builds the plugin assembly against `Bytex.Core` + `Bytex.Indicators`. |
| `backtest.json` | Runnable backtest configuration (paths relative to the repository root). |
| `result.json` | Engine result from the run documented above. |
| `tests/` | xUnit tests for the guard rules, linking `RegimeGuard.cs` directly. |
