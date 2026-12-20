# Backtest — local simulator (not the engine)

Method (reproduce: `python3 sim.py`, included): deterministic synthetic
hourly bars, seed 20261220, 20,000 bars, regime blocks of 2,000 bars
(trend-up / chop / trend-down / volatile-chop), start 100,000 USDT,
25% of balance per position, 0.1% fee each side, entry at signal bar
close, stop checked before target within a bar, one position at a time.
Synthetic data proves the rules execute and shows regime behaviour; it is
not a claim about live BTCUSDT. Engine validation/backtest on real data
is done: `documents validate` valid (0 warnings) and the real-data
engine headline is in README.md / result.json (ending 100276.66404704
USDT, 372 closed, PF 1.0025014996825126); this synthetic simulator is
secondary evidence only, entrant jin0502.

Base (EMA8 / Donchian30 / 1.5% / 4.5% / 120 bars): 265 trades,
win rate 35.1%, PnL +16031.19 USDT (+16.03%),
final 116031.19, max drawdown 16498.77,
profit factor 1.2, exits {'stop': 168, 'target': 71, 'time': 25, 'end': 1}.

Losing and winning periods side by side (by entry block):

| Bars | Regime | Trades | PnL USDT |
|---|---|---:|---:|
| 0-1999 | trend-up | 18 | +13282.96 |
| 2000-3999 | chop | 18 | +2991.18 |
| 4000-5999 | trend-down | 30 | -4339.77 |
| 6000-7999 | volatile-chop | 42 | -3238.00 |
| 8000-9999 | trend-up | 23 | +12789.96 |
| 10000-11999 | chop | 18 | -28.69 |
| 12000-13999 | trend-down | 27 | -9899.46 |
| 14000-15999 | volatile-chop | 47 | -2291.77 |
| 16000-17999 | trend-up | 23 | +8298.85 |
| 18000-19999 | chop | 19 | -1534.08 |

Parameter neighbourhood (same data/method):

| Variant | Trades | Win % | PnL % | Profit factor |
|---|---:|---:|---:|---:|
| base | 265 | 35.1 | +16.03 | 1.2 |
| ema6 | 274 | 34.3 | +12.16 | 1.15 |
| ema12 | 255 | 34.5 | +15.19 | 1.19 |
| don20 | 322 | 32.0 | +4.67 | 1.05 |
| don40 | 227 | 35.7 | +15.19 | 1.22 |

Honest read: the rule makes money in trend-up blocks and loses in
trend-down and volatile-chop blocks; a long-only reclaim has no defence
in a downtrend beyond the stop. That is the named improvement in
BENCHMARK.md.
