# Aroon/CMO/VWAP reclaim

A long-only trend-reclaim strategy document (Engine strategy document format
version 2) for BTCUSDT 1-minute bars. It combines three independent
confirmations before entering, and protects every position with a
Supertrend-anchored stop, a 2R target, a breakeven trail and a time stop.

## Trading idea

Aroon tells you *when* the most recent high/low happened, the Chande
Momentum Oscillator (CMO) tells you whether up-moves are dominating
down-moves, and VWAP tells you whether price is trading above the
volume-weighted fair value of the session. A reclaim is only traded when
all three agree: fresh highs are arriving (Aroon Up crosses above Aroon
Down), momentum is net positive (CMO > 0), and buyers are in control of
the session average (close above VWAP). Any one signal alone is noisy;
the conjunction is the strategy.

## Rules

- **Market / input:** BTCUSDT, 1-minute bars (`last` price type).
- **Entry (all must hold on the bar close):**
  1. Aroon Up (25) crosses above Aroon Down (25);
  2. CMO (14) > 0;
  3. Close > VWAP.
  Market buy, fixed size 0.05 BTC, only when flat.
- **Exit / risk (`risk.exit`):**
  - Stop anchored to the Supertrend (10, ×3) line, offset 0.5×ATR(14)
    below it;
  - Target at 2R;
  - Trail to breakeven after +1R;
  - Time stop after 240 bars.
- **Position sizing:** fixed 0.05 BTC per trade (`size` parameter);
  one position at a time.

Parameters (`aroonPeriod`, `cmoPeriod`, `cmoFloor`, `size`) are declared
in `strategy.json` and can be swept by the Engine.

## Reproduce the reported run

Engine commit: `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d`.
.NET SDK 10.0.405.

The backtest uses the repository's deterministic generated sample data
(seed 7, start price 50,000, 5,000 one-minute bars) — synthetic data, so
the figures below demonstrate that the document runs and behaves as
described; they are **not** evidence of profitability on real markets.

From the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/taekwonayala806-design-aroon-cmo-vwap/strategy.json

dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/taekwonayala806-design-aroon-cmo-vwap/backtest.json \
  --output ./reports
```

`backtest.json` sets: SIM venue, cash account, starting balances
1,000,000 USDT + 10 BTC, the generated catalog above, and parameter
overrides `aroonPeriod=25, cmoPeriod=14, cmoFloor=0, size=0.05`.
Fees and fills are the simulated venue's defaults (taker commissions
apply; see `result.json`).

## Reported figures (checkable in `result.json`)

Period 2025-01-01T00:01Z → 2025-01-04T11:20Z, 5,000 iterations:

| Figure | Value |
| --- | --- |
| Orders | 103 |
| Positions | 33 (32 closed, 1 open) |
| Win rate | 40.6 % (13 winners / 19 losers) |
| USDT PnL | +43.20 USDT (realized +42.93, unrealized +0.27) |
| Commissions | 173.56 USDT |
| Max drawdown | 64.68 USDT (0.01 %) |
| Profit factor | 1.28 |
| Expectancy | +1.43 USDT per closed position |

Currency is USDT; size is in BTC. Rerunning the commands above
reproduces these figures exactly (deterministic generated data).

## AI use disclosure

This submission was prepared with an AI coding agent at the account
owner's request; the strategy document was validated and the backtest
was actually run as described above, and all reported numbers come from
that run.
