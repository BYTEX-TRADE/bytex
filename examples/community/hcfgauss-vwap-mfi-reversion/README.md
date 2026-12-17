# VWAP band reversion with MFI exhaustion

An original mean-reversion strategy for the Bytex Engine, contributed to the DoraHacks
Bytex Open-Source Trading Engine Hackathon (community-strategy track).

## Trading idea
Price mean-reverts to its daily VWAP (the engine's `level.vwapBands` session VWAP; the
session resets at 00:00 UTC). The strategy buys when the close stretches below
the **lower VWAP band** (k standard deviations) *and* the **Money Flow Index** (14)
confirms seller exhaustion (MFI below its cap). It targets reversion back to the **VWAP
midline**, protected by an ATR stop. One position at a time. Originality, re-checked
2026-12-15 against all 99 open community entries and again 2026-12-16 against the 36
entries opened since: the VWAP-band strategies enter on a reclaim *cross* of the lower
band (#701, #1149), a persistence-gated fade (#1151), a VWAP-mid reclaim (#347), a
Bollinger reclaim gated above the band (#107), a cross *below* the band that fades the
breakdown back to the VWAP behind a time stop (#1419), a trend-gated hold between the
band and the midline with an R-target scale-out (#1205), or — the closest — a level
*stretch below* the band confirmed by a pin bar and RSI (#115); the MFI strategies pair
it with a squeeze, trend, reversion or ladder gate (#694, #949, #1157, #26, #77, #41,
#19, #1099, #348, and the compiled #70) or gate a Keltner-band reclaim on an MFI floor
(#1312), none with VWAP bands. None buys the *stretch below* the band on a level
condition, confirmed by MFI exhaustion, with a fixed entry-to-stop distance — a
different entry mechanism, not a parameter variant. The two closest entries differ in
kind: #115 buys the same level stretch but confirms it with a pattern instead of money
flow, and #1149 gates on MFI but enters on a cross reclaim — both anchor their stops to
the band and add a 240-bar time stop, where this strategy anchors to the entry fill and
never times out.

## Market & timeframe
- Instrument: `bx-market:v2/SIM/BTCUSDT` (BTC/USDT), 1-minute candles, `last` price.
- Data is **synthetic random-walk** (see Reproduce) — a reproducible demonstration, not a claim of live edge.

## Entry
Long when **both** hold on the bar close:
1. `close < lower VWAP band` — VWAP ± k·σ, k = 2, deviation window = 50 bars.
2. `MFI(14) < 30` (money-flow oversold / seller exhaustion).

## Exit
- **Target:** the VWAP midline (reversion destination), set when the position opens.
- **Stop:** entry fill price − 1.5 × ATR(14). No trailing (simple stop-and-target reversion).

## Position sizing & risk
- Fixed size **0.25 BTC** per entry; `onlyWhenFlat` → at most one open position.
- ATR protective stop; target at the VWAP mid; single-position exposure by design.
- The document is a two-phase state machine (Entry ↔ In position): the entry conditions
  are only evaluated while flat, and `repeat` keeps the strategy running after each exit.

## Parameters
| name | default | meaning |
|---|---|---|
| `k` | 2 | VWAP band width (σ) |
| `mfiCap` | 30 | MFI oversold cap |
| `atrMult` | 1.5 | stop distance (× ATR) |
| `size` | 0.25 | trade size (BTC) |

## Files
- `strategy.json` — Engine v2 strategy document.
- `backtest.json` — runnable backtest config (SIM venue, catalog, this document).
- `result.json` — Engine JSON result from the run below.
- `README.md` — this file.

## Reproduce
Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2` (BYTEX-TRADE/bytex `main`).

1. Generate the deterministic sample catalog (seed 7 — the generator's built-in default;
   the command takes no seed argument — 5000 one-minute bars, start price 50,000, first
   bar stamped 2025-01-01T00:01Z):
   ```sh
   dotnet run --project examples/Bytex.Examples -- write-sample-catalog catalog 5000
   ```
2. Validate the document (same validator CI uses; `--catalog` also checks the document
   against the instruments and coverage in the catalog):
   ```sh
   dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/hcfgauss-vwap-mfi-reversion/strategy.json --catalog ./catalog
   ```
   → `VWAP band reversion with MFI exhaustion: valid (0 warnings)`
3. Run the backtest:
   ```sh
   dotnet run --project src/Bytex.Cli -- backtest --config examples/community/hcfgauss-vwap-mfi-reversion/backtest.json --output ./reports
   ```
   → writes `reports/hcfgauss-vwap-mfi-reversion/result.json`.

## Run assumptions
- **Fees:** the sample instrument `bx-market:v2/SIM/BTCUSDT` carries maker 0.001 /
  taker 0.001 (0.10% each side); the run paid 294.64 USDT in commissions.
- **Fills:** the engine's simulated bar fills, evaluated at the bar close (the document
  default); fills are capped at 10% of the bar's volume (`result.json`
  `participation.barVolumeShare = 0.1`). Market entries and triggered stops fill as
  taker; the resting VWAP-mid limit fills as maker.
- **Parameter overrides:** none — the run uses the document's default values.
- **Seed:** 7 (the generator default), 5000 one-minute bars, start price 50,000.

## Reported figures (from `result.json`; currency USDT unless noted)
- Period: 2025-01-01T00:01Z → 2025-01-04T11:20Z (5,000 one-minute bars).
- Orders: **33** (11 market entries + 11 stop-market exits + 11 limit-target exits);
  fills: **27** — 22 orders filled, 1 stop-market partially filled (liquidity-capped),
  10 exit orders cancelled when the other exit of the same position fired.
- Closed positions: **11** (win rate **45.5%**, 5 winners / 6 losers).
- Start 1,000,000.00 USDT → final **999,966.06 USDT**; PnL **−33.94 USDT**; fees **294.64 USDT**.
- Max drawdown **205.29 USDT** (0.02%); profit factor **0.86**; Sharpe −2.62; expectancy −3.09.
- The run is slightly fee-negative on synthetic random-walk data — an honest, reproducible result, not curve-fitted.

## AI usage
AI coding tools were used to draft the document; the strategy was validated and the
backtest executed and verified locally. The figures above are real outputs.
