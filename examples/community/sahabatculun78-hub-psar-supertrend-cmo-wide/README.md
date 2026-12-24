# PSAR + Supertrend + CMO session trend (wide exit, robust point)

Original long-only trend-continuation strategy in the Engine's version 2
strategy document format (`strategy.json`). Entry requires agreement of two
independent trend indicators plus a momentum sign check inside a fixed UTC
session window; exits use a wide 3.5 x ATR stop and 4R target.

## Market and timeframe
- Instrument: `BTCUSDT` on the SIM venue (cash account, long only).
- Input: 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).

## Entry conditions (all must hold)
1. Supertrend (period 10, multiplier 3) direction is up.
2. Parabolic SAR (step 0.02, maximum 0.2) direction is up.
3. Chande Momentum Oscillator (period 14) is positive.
4. Bar time inside 07:00-21:00 UTC.
5. Risk gates pass: 60-bar cooldown after a losing close, realised daily
   loss below 2% of balance, fewer than 1 open position.

Entry is a market buy, only when flat. Position size 20% of balance.

## Exit and risk rules
- Protective stop: 3.5 x ATR(14) below entry (`risk.exit`, anchor `entry`).
- Target: 4R. Trail: stop to breakeven after 1R, never loosens.
- Time stop: 720 bars (12 hours).

## How the exit width was chosen (pre-registered sweeps, honest record)
The first version (2 ATR stop / 2.5R target) lost -1.68% on the sample
catalog. A pre-registered 28-variant sweep (one factor at a time) selected
nothing under its mechanical rule: tight stops collapsed (-5.46% at 1/1.5)
while the wide-exit points were positive. A second pre-registered sweep of
the wide-exit family (18 variants, 20,000 bars) found all 18 positive
(family median +2.87%). A third pre-registered robustness sweep then ran
20 wide-exit configurations on three nested sample catalogs
(10,000 / 20,000 / 40,000 bars, same generator seed, so the catalogs are
prefix/extensions of each other, NOT independent out-of-sample data).
All 20 configurations were eligible under the frozen rule (return > 0 and
profit factor > 1 on at least 2 of 3 catalogs, median return > 0, at
least 30 positions at 20k/40k, wide-grid median at 20k above the EMA
baseline); the mechanical ranking (median catalog return, then minimum
profit factor) selected stop 3.5 / target 4. Grids and rules were fixed
before each run and were not extended after seeing results. The robust
finding is the wide-exit family, not the single selected point.

Selected point on the three nested catalogs (engine runs):
- 10,000 bars: return +3.03%, profit factor 3.63, 24 positions.
- 20,000 bars: return +6.59%, profit factor 3.87, 47 positions
  (46 closed, win rate 47.8%), max drawdown 0.55%.
- 40,000 bars: return +14.86%, profit factor 3.79, 97 positions.

## Data and result
Generated sample data from the repository's own generator (any reviewer can
reproduce it without a subscription):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

20,000 synthetic 1-minute bars (random walk, seed 7). This is short
synthetic data (~13.9 days): the result below is evidence the document
runs and behaves as designed, NOT evidence of live profitability.

Result on that catalog (engine run, `result.json` in this folder):
return +6.59%, 47 positions, win rate 47.8% of 46 closed, profit factor
3.87, max drawdown 0.55%.
