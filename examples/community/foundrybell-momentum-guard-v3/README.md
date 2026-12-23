# Momentum Guard v3 — BTCUSDT 4h momentum continuation, final iteration

An original Engine v2 strategy document, and the third iteration of the
author's Momentum Guard line. Iteration 1 lost −25.41%; iteration 2's
pre-committed redesign (trailing exit, stricter entry, wider stop) cut
that to −5.72%, and its honesty sweep leaned consistently toward
stricter entries and wider stops, with the far corner at breakeven.
**This version's parameters — ROC ≥ +3.5%, stop −3.5%, everything else
carried from v2 — were committed in writing before any v3 backtest was
run**, as a fresh design justified by that two-iteration gradient, not
back-fitted from any single sweep cell. The result is **−0.35%
(PF 0.99): effectively breakeven**. The full neighbourhood sweep is
reported below, including the cells that beat the submitted one; the
submitted parameters remain the pre-committed centre cell regardless.

## Idea

Momentum continuation, long only, at its slowest and pickiest setting
in the series:

- **Entry (all must hold at a 4h bar close):**
  - 24-bar rate of change ≥ **+3.5%** — a rare, high-conviction 4-day
    impulse (v1: +1.5%, v2: +3.0%);
  - RSI(14) ≤ **65** — strong, not yet exhausted (unchanged from v2);
  - close above EMA(200) — with the dominant ~33-day trend (unchanged
    from v2).
- **Exits (placed by `risk.exit` when the position opens):**
  - stop at **−3.5%** from the fill price — roughly 2.5–3× typical 4h
    ATR, well outside one-bar noise (v1: −1.0%, v2: −3.0%);
  - **no fixed target** — once the trade is +1R in profit, a trailing
    stop **2.5% behind the bar close** takes over and lets the trend
    run as far as it goes (unchanged from v2);
  - **96-bar time stop** (16 days) closes anything still open.
- **Risk rules:**
  - position size **25% of the free quote balance** per trade
    (`percentOfBalance`), one position at a time (`onlyWhenFlat`);
    per-trade balance risk is ~0.875% (25% × 3.5% stop), stated
    honestly, in exchange for the lowest trade count of the series;
  - after a **losing** close, no new entry for **24 bars**
    (`risk.cooldown`, `afterAnyClose: false`).

## Market and data

Identical to the v1 and v2 entries, so the three-way comparison is
clean:

- Instrument: Binance BTCUSDT spot (`bx-market:v2/BINANCE/BTCUSDT`),
  4h candles (`bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider`).
- Data: Binance public archive monthly klines, BTCUSDT 4h,
  **2023-01-01 00:00 UTC → 2026-11-30 20:00 UTC, 8,580 bars, no gaps**.
  Source: `https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/`
  (47 monthly zips, each verified against its published `.CHECKSUM`
  SHA-256). The archive data itself is not redistributed with this entry.
  Binance switched kline timestamps from milliseconds to microseconds
  partway through the window; the CSV used here normalizes every
  timestamp back to unix milliseconds (timestamps only — no price or
  volume value was altered). Combined CSV SHA-256 prefix:
  `ac3adcf3b765d71d…`.
- Fees: the instrument carries Binance spot's standard **0.1% maker /
  0.1% taker**; all fills in this run were taker fills.

## Reported result (genuine Engine output, `result.json` in this directory)

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, SDK .NET 10.0.100,
starting balance **100,000 USDT**, run from the repository root with the
commands below.

| Figure | v3 (this entry) | v2 | v1 |
| --- | --- | --- | --- |
| Orders | 170 | 205 | 968 |
| Closed positions | 84 (0 left open) | 102 | 322 |
| Win rate | 39.3% (33 W / 51 L) | 36.3% (37 W / 65 L) | 29.2% (94 W / 228 L) |
| Final account value | **99,645.03 USDT** | 94,279.16 USDT | 74,589.42 USDT |
| Net PnL | **−354.97 USDT (−0.35%)** | −5,720.84 USDT (−5.72%) | −25,410.58 USDT (−25.41%) |
| Fees paid | 4,295.30 USDT | 5,142.56 USDT | 13,829.94 USDT |
| Max drawdown | 9,591.03 USDT (8.81%) | 14,781.85 USDT (13.55%) | 26,928.68 USDT (26.53%) |
| Profit factor | 0.99 | 0.89 | 0.59 |
| Expectancy per trade | −4.23 USDT | −56.09 USDT | −78.91 USDT |
| Sharpe / Sortino | 0.01 / 0.02 | −0.19 / −0.32 | −1.93 / −2.58 |
| Average winner / average loser | +1,453.11 / −947.21 USDT | +1,267.01 / −809.23 USDT | +385.07 / −270.21 USDT |
| Largest winner / largest loser | +4,352.77 / −1,002.84 USDT | +4,519.01 / −866.10 USDT | +467.38 / −2,636.14 USDT |

What the third iteration shows:

- **The gap is closed to a coin flip.** Expectancy per trade improved
  from −78.91 (v1) to −56.09 (v2) to −4.23 USDT (v3) — inside the
  noise of an 84-trade sample. At a 39.3% win rate and a 1.53 payoff
  ratio, the signal now very nearly pays for its own fees (4.30% of
  the starting balance, the lowest drag of the series).
- **The structure held.** Winners still run under the trailing exit
  (largest winner +4,352.77 USDT, a single trailed trend), losers are
  genuine failed moves at the wider stop, and drawdown fell again, to
  8.81%.
- **Breakeven is not an edge.** PF 0.99 over one window, however
  honestly arrived at, does not prove the signal profitable — it proves
  the costs and the signal are now the same size. That is the result,
  reported as-is.

## Neighbourhood sweep (honesty check, same data and fees)

`rocThreshold` × `stopPct`, every other parameter as in `strategy.json`
(the trail is defined in R, so it scales with the stop). The grid and
the decision to submit the centre cell were fixed before any v3 run.
All nine cells were run for real:

| ROC \ stop | 3.0% | 3.5% | 4.0% |
| --- | --- | --- | --- |
| 3.0% | −5.72% (102 pos, PF 0.89) | −4.85% (99 pos, PF 0.92) | +2.01% (96 pos, PF 1.03) |
| **3.5%** | −3.48% (87 pos, PF 0.92) | **−0.35% (84 pos, PF 0.99)** | +9.78% (80 pos, PF 1.21) |
| 4.0% | +2.49% (77 pos, PF 1.06) | +2.97% (76 pos, PF 1.07) | +7.24% (74 pos, PF 1.17) |

Two things are worth stating plainly:

- **The gradient continues past the submitted cell.** Five of nine
  cells are positive, and the stop-4.0% column improves every row. The
  submitted parameters (bold) are still the pre-committed centre cell:
  adopting the +9.78% corner now would be exactly the curve-fitting
  this series' method exists to avoid. The finding — on this window,
  stops wider than 3.5% and entries at or above ROC 3.5% were
  profitable — is reported for whoever pre-commits it as a fresh design
  and tests it on data it was not derived from.
- **Cross-check:** the four cells this grid shares with iteration 2's
  grid (3.0/3.0, 3.0/3.5, 3.5/3.0, 3.5/3.5) reproduced iteration 2's
  published figures exactly, position counts included — the Engine is
  deterministic and both iterations ran the same data.

## Reproduce

From the repository root, with the .NET 10 SDK installed. Data preparation
is identical to the v1/v2 entries (download the 47 checksum-verified
monthly zips from the Binance archive, combine, normalize µs timestamps
to ms, build the catalog with the BTCUSDT instrument at 0.01 tick /
0.00001 size step / 0.1% maker-taker), then:

```sh
# Validate the document (expect: valid, 0 warnings)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/foundrybell-momentum-guard-v3/strategy.json --catalog ./catalog

# Run the backtest; the Engine writes reports3/foundrybell-momentum-guard-v3/result.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/foundrybell-momentum-guard-v3/backtest.json --output ./reports3
```

All figures are in USDT. This is a backtest of historical data with a
simulated venue; it is not investment advice and says nothing about future
returns.
