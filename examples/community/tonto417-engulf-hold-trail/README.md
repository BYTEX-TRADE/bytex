# Bullish Engulfing Hold + Trailing Stop (`tonto417-engulf-hold-trail`)

## Trading Idea & Market
A long candle-pattern and persistence strategy on `bx-market:v2/SIM/BTCUSDT` using 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`). It evaluates a bullish engulfing pattern (`cond.pattern.engulfing`) through a hold condition (`cond.holdFor`, default `holdBars=1`) to trigger a market buy, and uses a percentage trailing stop (`act.trail`) enabled via `cond.compare` while in position.

## Entry, Exit, and Risk Rules
- **Entry:** `cond.pattern.engulfing` (`direction: "bullish"`) gated through `cond.holdFor` (`holdBars`, default `1`) while flat (`onlyWhenFlat: true`), buying a fixed `0.25 BTC` (`size`).
- **Exit / Stop:** Configures `act.trail` (`unit: "percent"`, `trailPercent`, default `1.5%`) with `bars:close` as `reference` and `trailEnable:out` (`cond.compare`) wired to `enable`.
- **Risk & Sizing:** Fixed `0.25 BTC` order size per trade on a `SIM` cash account starting with `1000000 USDT` and `10 BTC` using `ohlcPath` bar execution.

## Reported Results (`result.json`)
- **Engine commit:** `a0e400c`
- **Period:** `2025-01-01T00:01:00.0000000Z` to `2025-01-04T11:20:00.0000000Z` (5,000 bars in 0.615s, `TestData.RandomWalkBars` default seed `7`)
- **Orders & Positions:** 0 orders, 0 positions (0 closed, 0 open), avg duration `00:00:00`
- **USDT:** Start `1000000.00 USDT`, end `1000000.00 USDT`, PnL `0.00 USDT`, fees `0.00 USDT`, max drawdown `0.00 USDT`
- **BTC:** Start `10.00 BTC`, end `10.00 BTC`, PnL `0.00 BTC`

## Reproduce the Run
From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/tonto417-engulf-hold-trail/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/tonto417-engulf-hold-trail/backtest.json --output ./reports
```

Copy the generated `./reports/tonto417-engulf-hold-trail-run/result.json` into `examples/community/tonto417-engulf-hold-trail/result.json` before committing.

## Validation Notes (Fixture vs. Control)

- **Control (`result.json`):** Unchanged zero-trade baseline preserved.
- **Deterministic fixture (`fixture-gen` + `fixture-backtest.json`):** Generates an 11-bar `BTCUSDT` minute catalog exercising the downward gap, bullish engulfing reversal, `holdBars=1`, upward ratchet bars, and a sharp drop. The run confirms entry and position tracking (`Orders: 1, Positions: 1 (closed 0, open 1)`).
- **`act.trail` behavior:** In `ActionNodes.cs`, `TrailNode` only amends existing open `StopMarket` / `StopLimit` orders with `IsReduceOnly == true` (via `ProtectiveStops`). Because `strategy.json` enters with a plain market `act.order` and no upstream protective stop, `act.trail` does not emit an exit order on its own, leaving the position open at run end.
