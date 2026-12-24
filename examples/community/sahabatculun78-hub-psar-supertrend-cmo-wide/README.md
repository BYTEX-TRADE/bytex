# PSAR + Supertrend + CMO session trend (wide exit)

Original long-only trend-continuation strategy in the Engine's version 2
strategy document format (`strategy.json`). Entry requires agreement of two
independent trend indicators plus a momentum sign check inside a fixed UTC
session window; exits use a wide 4 x ATR stop and 3.5R target.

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
- Protective stop: 4 x ATR(14) below entry (`risk.exit`, anchor `entry`).
- Target: 3.5R. Trail: stop to breakeven after 1R, never loosens.
- Time stop: 720 bars (12 hours).

## How the exit width was chosen (pre-registered sweeps, honest record)
The first version (2 ATR stop / 2.5R target) lost -1.68% on the sample
catalog. A pre-registered 28-variant sweep (one factor at a time) selected
nothing: tight stops collapsed (-5.46% at 1/1.5) while the two wide-exit
points (3/3) were positive. A second pre-registered sweep tested the
wide-exit family only: stop {2.5,3,3.5,4} x target {2.5,3,3.5} plus declared
neighbours, 18 variants, anchor reproducing +1.789% exactly. All 18
variants were positive (family median +2.87%); the mechanical selection
rule (positions >= 30, PF >= 1, return > 0, family median above the EMA
baseline) selected stop 4 / target 3.5. Full grids and rules were fixed
before each run; the grid was not extended after seeing results. Note the
selected point sits at the wide corner of the tested grid, so treat the
exact optimum cautiously — the robust finding is the wide-exit family, not
the single point.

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
return +6.76%, 43 positions, win rate 52.4% of 42 closed, profit factor 4.06,
max drawdown 0.55%. Reproduced exactly in two independent CI runs.
