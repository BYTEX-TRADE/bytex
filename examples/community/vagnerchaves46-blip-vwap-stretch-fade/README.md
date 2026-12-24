# VWAP stretch fade (range-regime only)

A mean-reversion entry that fades a stretched dip back toward VWAP — but
refuses to trade when the market is trending. The shipped examples cover
trend following (EMA cross), breakout continuation (breakout-retest) and
support bounce; this one is the regime-gated fade: the ADX veto is the
point, not a parameter tweak.

## Idea

Most dip-buying loses money in a downtrend and pays taker fees for the
privilege. So entry needs three things at once, on 1-minute BTCUSDT bars:

- **Stretched**: 60-bar price z-score below **-2.2** (statistically far
  from its own recent mean, not just "down a bit").
- **Oversold**: RSI(14) below **35**.
- **Ranging**: ADX(14) below **25** — if a trend is in charge, the fade
  stands aside instead of catching the knife.

Exit is the thesis itself: target at the **VWAP** (120-bar VWAP bands
node), stop **2 ATR** under entry, and a **240-bar time stop** so a
position that never reverts does not sit forever. A **30-bar cooldown**
after every close stops the strategy re-entering the same stretch and
paying fees twice for one idea.

## Market and risk rules

- Market: `bx-market:v2/SIM/BTCUSDT`, 1-minute last-price bars.
- Position size: **10% of free quote balance** per entry, hard-capped at
  15% (`maxPercentOfBalance`), one position at a time (`onlyWhenFlat`).
- Max exposure: that single capped position; no averaging down, no
  safety orders.
- Stop: 2 ATR(14) below entry, resting at the venue via `risk.exit`.
- Parameters `zEntry`, `rsiCap`, `adxCap`, `atrMult`, `sizePct` are
  document parameters, sweepable without editing the graph.

## Reproduce

Engine commit `0cc833d`. Data is the repository's seeded synthetic
catalog, generated exactly as the CLI guide describes:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/vagnerchaves46-blip-vwap-stretch-fade/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/vagnerchaves46-blip-vwap-stretch-fade/backtest.json --output ./reports
```

`backtest.json` is the exact configuration: SIM venue, cash account,
1,000,000 USDT + 10 BTC starting balances, 5,000 one-minute bars
(2025-01-01T00:01Z to 2025-01-04T11:20Z), no parameter overrides — the
document defaults are what ran. `result.json` is the Engine's own JSON
result from that run.

## Result (check these figures)

- Orders **43**, positions **15** (all closed), win rate **26.7%**
  (4 winners / 11 losers), average duration about 1h12m.
- USDT: 1,000,000.00 → **1,000,040.42**, PnL **+40.42 USDT (+0.00%)**.
- Fees paid: **3,001.93 USDT** — roughly 75x the net PnL. That is the
  honest headline: on this synthetic series the gross edge exists
  (profit factor **1.01**) but taker fees consume almost all of it.
- Max drawdown **2,255.28 USDT (0.23%)**, Sharpe 0.12, Sortino 0.17,
  expectancy +2.69 USDT per position.

Two things I checked while tuning, reported so nobody repeats them
blind: loosening `zEntry` to -1.8 traded more (18 positions) and lost
1,327 USDT after 3,598 USDT of fees; tightening to -2.5 with RSI 30
traded only 4 times and lost on all four. The -2.2 default is where
this series breaks even after fees — a starting point for a real-data
test with maker fills, not a claim of alpha. AI tools were used to
draft the document; every figure above is from runs executed locally.
