# Session stretch fade

Fades a stretch below the UTC session open, inside a fixed part of the day, and
takes the session open as the target.

- **Market:** `SIM` `BTCUSDT` spot, one-minute bars from the seeded random walk
  the repository's examples use.
- **Entry:** the close is more than 0.5 % below the session open (the open at
  00:00 UTC), the session already has 60 bars behind it, and the bar is inside
  the 01:00–20:00 UTC window. Market buy, only while flat.
- **Exit:** the session open as a limit target, a 2 × ATR(14) stop below the fill,
  or a flatten at 20:00 UTC if the position is still open.
- **Sizing:** 1 % of equity risked against the stop distance, capped at 50 % of
  balance as notional.

## Why these pieces

The session open is the one price every participant in a UTC day can see, so a
stretch away from it is a move that has to be explained. The window is there to
keep the strategy out of the illiquid hours and out of the roll itself: an entry
at 23:50 has no time to reach anything before the session resets, and a position
carried over the boundary is a different bet from the one that was made. The
20:00 flatten is the same argument at the other end.

The first version used a 1.2 % stretch and a 01:00–06:00 window and produced no
trades at all on this data — 1.2 % below the session open simply never happens on
a one-minute random walk. 0.5 % over the trading day gives four.

## Parameters

| Name | Default | Meaning |
| --- | --- | --- |
| `stretchPct` | −0.5 | How far below the session open, in percent (negative by design) |
| `minSessionBars` | 60 | Bars the session must have before an entry |
| `atrMult` | 2 | Stop distance in ATR |
| `riskPct` | 1 | Equity risked per trade, in percent |

The window (01:00–20:00 UTC) and the flatten time (20:00–20:30 UTC) are node
parameters rather than strategy parameters, so they are edited in the document
rather than overridden per run.

## Reproduce

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/StarryuB-session-stretch-fade/strategy.json \
  --catalog ./catalog

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/StarryuB-session-stretch-fade/backtest.json
```

## Figures to check

From `reports/session-stretch-fade/result.json` (the copy in this directory):

| Figure | Value |
| --- | --- |
| Bars processed | 5,000 (2025-01-01 00:01 to 2025-01-04 11:20 UTC) |
| Orders | 13 |
| Positions | 4, all closed |
| Win rate | 100 % (4 of 4) |
| Net PnL | +4,073.01 USDT (0.41 %) |
| Commission paid | 4,015.02 USDT |
| Maximum drawdown | 7,550.06 USDT (0.75 %) |
| Starting balances | 1,000,000 USDT and 10 BTC |

## What these numbers do not say

- **Four trades.** This is not a result, it is a demonstration that the document
  runs. A win rate of 100 % over four trades on generated data says nothing.
- **Fees are half the gross result:** about 8,088 USDT gross, 4,015 USDT to the
  venue. The edge and the cost are the same size.
- **The data covers three and a bit UTC days**, so the session logic is exercised
  four times, not across weeks of different regimes.
- **The data is synthetic**, and nothing here has run against live or archived
  market data.
