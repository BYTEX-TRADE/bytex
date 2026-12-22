# Inventory-skew market maker

A two-sided, post-only limit-quote strategy written as a BYTEX strategy
document (`strategy.json`, schema 2.0, no C#). It quotes a bid and an ask
around a **reservation price** that shifts against current inventory, in the
spirit of Avellaneda–Stoikov market making, linearised so the document graph
can express it exactly:

```
fair        = EMA(close, 60)
reservation = fair − skewFraction × inventoryNotional   (skewFraction = 0.012)
bid         = reservation − halfSpreadAtr × ATR(14)     (halfSpreadAtr = 1.5)
ask         = reservation + halfSpreadAtr × ATR(14)
```

The longer the book, the lower both quotes sit: the ask gets keener and the
bid backs away, so fills themselves push inventory back toward flat. Flat,
the quotes are symmetric around fair value. This is the opposite of a grid:
levels are not pinned to a price range, they move with fair value *and* with
what the strategy already holds.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (spot) for the submitted backtest;
  the document only names the instrument once, so retargeting is one edit.
- Input: 1-minute bars (`main` candle series), evaluated on bar close.
- Quote refresh: every 5 bars (`flow.timer`); unfilled quotes expire after
  5 bars (`cancelAfterBars`), so a stale quote never rests through a move.
- Quote size: 0.05 BTC per side, post-only, GTC, per-order notional ceiling
  5,000 USDT. The ask is reduce-only and is only quoted while inventory is
  at least one quote size, so the strategy never shorts spot.

## Entry, exit and risk rules

Quoting is gated, per side, by all of:

| Gate | Rule |
| --- | --- |
| Calm regime | z-score of close (60 bars) inside (−2, +2); outside it the market is trending and a passive quote is adversely selected |
| Inventory cap | bid only while inventory < 0.5 BTC (`maxInventory`) |
| Inventory floor | ask only while inventory notional ≥ 2,000 USDT (about one quote size) |
| Daily loss | `risk.dailyLoss` at 2% of free balance (UTC day) |
| Exposure | `risk.exposure` net notional cap 30,000 USDT |

Kill switch: if the z-score breaks ±3, or the daily loss limit is hit, the
document cancels every working order (`act.cancel`, scope all) and flattens
the position at market (`act.close`). There is no averaging down: the only
way inventory grows is a bid fill, and every bid fill makes the next bid
worse and the next ask better by construction.

Parameters (`fairPeriod`, `quoteSize`, `halfSpreadAtr`, `skewFraction`,
`maxInventoryNotional`) are document parameters and can be swept or overridden in
the backtest configuration without editing the graph.

## Reproduce the backtest

Engine commit: `9a6856b11a0cf7aad80eb03e0866953200437563` (2026-12-21).
.NET SDK 10.0.405, Ubuntu 24.04.5 LTS x86_64.

The backtest runs on the repository's own deterministic synthetic catalog —
no downloaded or licensed data. `write-sample-catalog` generates 20,000
one-minute BTCUSDT bars from a seeded random walk (seed 7, start price
50,000 USDT, `examples/Bytex.Examples/TestData.cs`), starting
2025-01-01T00:00Z. The simulated instrument charges 0.1% maker and 0.1%
taker fees. Starting balance: 100,000 USDT, no BTC. The walk has a slight
upward drift by construction; treat the figures as a mechanics check
(quotes fill, inventory oscillates, caps bind), not as evidence of edge on a
real venue.

From the repository root:

```sh
dotnet build
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/lor4irdrop-inventory-skew-mm/strategy.json
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/lor4irdrop-inventory-skew-mm/backtest.json \
  --output ./reports
```

`backtest.json` points `payload.documentPath` at the submitted
`strategy.json`, reads bars from `./catalog`, and writes
`reports/lor4irdrop-inventory-skew-mm/result.json`. The submitted
`result.json` is the unedited output of that run; rerunning the commands
above reproduces it figure for figure (deterministic replay, seeded data).

## Result (check these figures)

| Figure | Value |
| --- | ---: |
| Period | 2025-01-01T00:01Z → 2025-01-14T21:20Z (20,000 one-minute bars) |
| Starting balance | 100,000 USDT |
| Ending balance | 100,068.9751225 USDT |
| Net PnL after fees | +68.9751225 USDT (+0.069%) |
| Total commissions | 1,653.5283775 USDT |
| Max drawdown | 362.8869595 USDT (0.36%) |
| Orders | 2,781 (474 filled, 2,023 cancelled unfilled/expired, 284 rejected) |
| Fills | 243 maker buys, 211 maker sells, 20 taker sells (kill-switch flattens) |
| Positions | 112, all closed, 0 open at the end; peak inventory 0.35 BTC |
| Win rate | 72.3% (81 winners / 31 losers), profit factor 1.08, Sharpe 0.77 |

The 284 rejected orders are post-only quotes the venue refused because they
would have crossed the book — mostly asks left below the last price while
the EMA fair value lagged an up-move. That is the protection working: the
strategy would rather miss a requote than pay taker fees, and the next
5-bar refresh reprices from the new reservation price. Inventory never
reached the 25,000 USDT cap (peak 0.35 BTC); the skew, not the cap, is what
kept it bounded. Twenty positions were closed by the kill switch
(z-score break or daily-loss limit), the rest by ask fills.

Rerunning the backtest reproduces `result.json` exactly except for the
run timestamps and elapsed time; `orders.csv` and `fills.csv` are
byte-identical between runs.

### Ablation: what the skew term does

Same configuration, only `skewFraction` overridden
(`parameterOverrides` in a copy of `backtest.json`):

| skewFraction | Net PnL (USDT) | Fees | Max drawdown | Peak inventory |
| ---: | ---: | ---: | ---: | ---: |
| 0 (control, symmetric quotes) | +1,959.78 | 2,619 | 522 | 0.55 BTC |
| 0.012 (submitted) | +68.98 | 1,654 | 363 | 0.35 BTC |
| 0.024 (double) | +186.93 | 1,474 | 241 | 0.25 BTC |

On this upward-drifting synthetic series the control "wins" by
accumulating inventory and riding the drift — exactly the exposure a
market maker is paid *not* to carry. The skew term trades that drift
capture for bounded inventory (peak 0.55 → 0.35 BTC), lower drawdown
and lower fees. Gross trading profit before fees is about 1,722 USDT;
the simulated 0.1% maker fee consumes most of it, which is why the net
figure is small. Judge the entry on the inventory control, not on
beating a drift the data was built with.

## Honest limitations

- Bar-close evaluation and bar-path fill simulation are not a queue model:
  real maker fills depend on queue position, and a 1-minute bar cannot show
  it. Post-only is set so a live node would not cross the spread, but the
  backtest cannot prove the quotes would have been filled live.
- The 0.1% simulated maker fee is high versus real BTCUSDT spot maker fees;
  the half-spread (1.5 × ATR) is set to clear it with room for adverse
  selection on this synthetic series. On a real venue both numbers need recalibration.
- Inventory is long-only (spot, reduce-only ask). A perpetual version could
  quote through flat into a short, which the same graph supports by
  retargeting the instrument and dropping the inventory-floor gate.
- Inventory is read from `risk.exposure` (net notional, always published,
  0 when flat), not from `data.position:quantity`, which is only published
  while a position is open. A first version of this document computed the
  skew from `data.position:quantity`; while flat that port is unset, the
  arithmetic published nothing, and the strategy silently placed zero
  orders over 20,000 bars with a clean validation. Worth knowing before
  wiring position quantity into `ind.math` or `cond.compare`.
- Fair value is a plain EMA. A production version would anchor to the book
  mid / microprice (`data.book` is in the catalog) and widen the spread
  with realised volatility and time-to-horizon, as in the full
  Avellaneda–Stoikov formula.

## AI disclosure

This strategy, its README and its backtest were produced with AI assistance
and then built, validated and backtested by the author on the commands
above; every figure in `result.json` is engine output from that run.
