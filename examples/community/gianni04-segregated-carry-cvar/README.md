# Segregated-custody cash-and-carry with a decimal CVaR risk engine

Long spot, short perpetual, BTC and ETH on Binance, 1h bars. Spot coins sit in a cash account that cannot support the perp
margin; money moves between the two wallets with a 24 h delay. C# strategy and venue module in `src/SegregatedCarry`, run by
the BYTEX backtest engine.
## 1. Headline result, with the unflattering part
Out of sample, 2024-01-01 to 2026-12-28, one run, 100,000 USDT, parameters locked beforehand:

| measure | value |
|---|---|
| net PnL after fees, slippage and funding | +12,278 USDT (+12.3 %) |
| CAGR | 3.95 % |
| max drawdown (hourly equity) | 0.38 % |
| Sharpe, daily, zero risk-free rate | 9.91 (sqrt 365) / 8.24 (sqrt 252); **3.63** autocorrelation-corrected (ex-post) |
| liquidations | 0 |
| Sharpe in excess of 3-month US Treasury yields | **-1.49** (sqrt 365) / **-1.24** (sqrt 252); -0.56 corrected (ex-post) |

Read these beside the headline:

- **It did not beat cash.** Compounding the 3-month Treasury yield over the same days gives +14.2 % (4.54 % a year) against
  +12.3 %. The yield was above the strategy's 3.95 % CAGR on 72 % of days. The strategy beat cash in 2024 only (7.9 % vs 5.3
  %; 2025: 2.5 % vs 4.3 %; 2026: 1.5 % vs 4.0 %). The high zero-rate Sharpe comes from very low volatility (0.39 %
  annualised), not from a high return.
- **9.91 is overstated.** Daily returns are autocorrelated (0.49 at lag 1, still 0.34 at lag 14). The corrected values above
  use Bartlett weights over 14 lags (sqrt 365). 3.63 is still flattering; -0.56 is nearer zero only because volatility is
  scaled up. The shortfall against cash is not statistically significant (Newey-West t = -0.97). See the risk review, added
  after the run.
- **The naive version earned about the same.** Run 02, with the risk engine off, made +12,300 USDT out of sample with 3
  liquidations (in an engine that charges no liquidation penalty), and +17,771 against +14,376 in sample.
- **Unified margin earned about twice as much** (+24,261 USDT), using about twice the notional.
- **The sample is one venue and two coins**, chosen in hindsight.

Cash benchmark source: FRED series DGS3MO (`https://fred.stlouisfed.org/graph/fredgraph.csv?id=DGS3MO`), retrieved
2026-12-30, last observation 2026-12-28; 746 observations from 2024-01-01, mean 4.44 %. Convention: yield / 365 per calendar
day, forward-filled over non-publication days. In-sample figures over cash were computed only later, in the risk review. No
data file is included.
## 2. Mechanism
**Custody and wallets.**
- `BINANCESPOT`: cash account, holds USDT and coins, starts with 60,000 USDT. Never liquidated.
- `BINANCEPERP`: margin account, netting, 20x leverage for initial margin, starts with 40,000 USDT. Liquidated when balance
  plus unrealised PnL falls below maintenance (0.4 % of notional).
- `BRIDGE`: cash account holding money in transit, so equity shows no hole.

After FTX, a fund may require that exchange margin and assets held in custody are separate. With pooled (unified) margin the
spot coins' gains offset the short's losses at once, so a delta-neutral book is hard to liquidate. Segregated, a rally fills
the spot wallet with coin value while the perp wallet drains, and only USDT freed by selling coins can be sent across, a day
later.

**Clock and orders.** A dispatch runs at T+1 s after each hourly bar stamp T. Entries, carry exits and upsizes happen at
00:00, 08:00 and 16:00 UTC; the liquidity trim is checked every hour. Orders are limit, at-the-open (1 % band to open, 10 %
to reduce), filled at the next bar's open. Both legs carry the same quantity; if they differ afterwards the longer one is
trimmed. Venue taker fees include 2 bps slippage: spot 12 bps, perp 7 bps.

**Carry signal and entry hurdle.**
```
phi_i = (sum of funding rates settled over the last 14 days) / 14
b_i   = (perp_close - spot_close) / spot_close
c     = 2 * (0.0012 + 0.0007) = 0.0038
enter or upsize : phi_i > 0  and  phi_i * 30 + b_i > 1 * c
exit            : position held and phi_i < 0
```
After a liquidation the asset may not re-enter for 24 h. No trade before 60 days of history. From `flattenAt` (2026-12-28
21:00 out of sample) everything is closed.

**Tail statistics (pure decimal).** For n losses sorted ascending x(1..n), k = ceil(n * a):
```
VaR_a  = x(k)
CVaR_a = [ sum_{i>k} x(i) + (k - n*a) * x(k) ] / (n * (1 - a))
       = min_z { z + E[max(L - z, 0)] / (1 - a) }        (Rockafellar-Uryasev)
```
Samples are taken every 8 h, window 365 days (growing from the start). A 1-day hedged return is `(dSpot - dPerp) /
Spot_prior + funding rates summed over the day`; loss is its negative.

**Sizing.**
```
w_i    proportional to max(phi_i, 0) / max(CVaR99_i, 0.0001)         (CVaR99 of asset i's hedged loss)
N_BaR  = 0.01 * E / CVaR99(weighted unit book)                        (Basis-at-Risk)
g      = clamp((E - 0.95*Peak) / (0.05*Peak), 0, 1), 12 decimals      (Grossman-Zhou)
cap    = min(g * 0.60 * E, N_BaR)
want_i = w_i * cap - current_i ;  buy only if want_i > 0.10 * E       (deadband)
```
E is equity. Peak rises only when every held leg has a bar with volume at that stamp. Purchases are then scaled to the room
left under the cap, free spot USDT, perp initial margin and the liquidity level below. Reductions (pro rata) happen when the
held notional exceeds N_BaR, or g * 0.60 * E once Grossman-Zhou's own cut is larger than the deadband or g = 0; the excess
must also exceed the deadband unless the cap is zero. An order is sent only if its size after scaling still exceeds the
deadband.

**Liquidity-at-Risk buffer.**
```
U      = max(perp high over the next 3 days) / close - 1     (completed samples only)
C      = CVaR99 of U, notional-weighted over assets
B      = (W - M) / N        W = perp cash - pending debit + unrealised PnL
                            M = maintenance, N = short notional
if B < 1.5 * C : close fraction f of both legs of every asset
r = 1.25 * 1.5 * C ;  f = (N*(r + M/N) - W) / (N*(r + M/N - 0.0007))
```
Entries and upsizes must leave B at or above r.

**Transfers.** At 00:00, if the spot wallet is more than 5 % of E away from 0.60 * E, one transfer is requested. From spot
at most the free USDT; from perp at most the balance less initial margin and unrealised losses, and only if the restore
level still holds. The source is debited at the next engine clock instant (up to 1 h later); the destination is credited 24
h after the request. No fee.
## 3. Literature
Rockafellar and Uryasev (2000): CVaR as a minimisation; used as the tail measure. Acerbi and Tasche (2002): expected
shortfall with a fractional weight at the quantile; the estimator. Brunnermeier and Pedersen (2009): funding and market
liquidity spirals; why the margin wallet has its own buffer. Constantinides (1986): no-trade region under proportional
costs; the deadband. Garleanu and Pedersen (2013): trade only part of the way when costs matter; the cost hurdle and
deadband are a much cruder rule. Grossman and Zhou (1993): exposure proportional to the distance from a drawdown floor.
Kupiec (1995): proportion-of-failures test of VaR. Christoffersen (1998): independence and conditional coverage of VaR
exceedances. Bailey and Lopez de Prado (2014): Deflated Sharpe Ratio for the number of trials. Tasche (2000): Euler
allocation of a tail measure. Newey and West (1987): autocorrelation-robust errors. Lo (2002): Sharpe ratios of
autocorrelated returns. Acerbi and Szekely (2014): expected-shortfall tests. Basel Committee, MAR32: traffic light, used as
an analogy; paragraph details not verified on the BIS text.
## 4. Protocol
- Market: Binance spot and USD-M perpetual, BTCUSDT and ETHUSDT (SOLUSDT was in the grid), 1h bars and funding from
  data.binance.vision archives with checksums; December 2026 funding from REST.
- In sample (IS) 2021-01-01..2023-12-31 (first eligible trading day 2021-03-02). Out of sample (OOS) 2024-01-01..2026-12-28,
  with 2023 as a non-trading warm-up.
- Firewall: no OOS price, funding rate or return was looked at before the freeze.
- Engine base commit `0cc833d`; freeze commit `7c3fff90063f36c7417048d9f09240f0b5c4e977`.
- 36 trials: 24 grid points, 5 neighbours, 5 ablations, 1 withdrawn code variant (a broader transfer guard), 1 pre-freeze
  code revision (Peak and rounding). All are in `configs/trial-ledger.json`.
- Locked C*: alpha 0.60, kappa 1.5, lookback 14 d, horizon 30 d, BTC+ETH, carry/CVaR weights, Grossman-Zhou on. It ranked
  2nd of the 24 grid points by Sharpe. The grid, the budget and the IS gate were written in advance; the choice of C* (best
  lookback row, interior horizon, other values at the pre-declared centre) was written after the grid results, before the
  neighbour runs and before any OOS access. This was one scripted grid, not several competing teams.
- IS gate, set beforehand: net PnL > 0, Sharpe > 1.5, max DD < 5 %, no liquidation, neighbours positive.
- None of this can be verified from outside: the rules were kept in a private design log (the "SPEC" items cited in scripts
  and ledger), not included here, and the freeze commit was not pushed before the OOS run.
- OOS was run once (2026-12-30, 12:53 to 12:55 UTC). No strategy source, parameter or config changed afterwards.
## 5. In sample
2021-03-02 to 2023-12-31. Sharpe with zero risk-free rate.

| run | net USDT | CAGR % | Sharpe 365 | Sharpe 252 | max DD % | liq. | fills |
|---|---|---|---|---|---|---|---|
| 01 baseline | 14,376 | 4.85 | 8.90 | 7.39 | 1.45 | 0 | 120 |
| 02 risk engine off | 17,771 | 5.94 | 3.75 | 3.11 | 4.08 | 2 | 52 |
| 03 unified margin | 28,955 | 9.39 | 8.18 | 6.80 | 3.03 | 0 | 76 |
| 04 no hurdle, no deadband | 11,920 | 4.05 | 6.85 | 5.69 | 1.20 | 0 | 5722 |
| 05 zero funding (placebo) | -1,719 | -0.61 | -2.08 | -1.73 | 1.86 | 0 | 114 |
| 06 fees x1.5 | 12,556 | 4.26 | 7.46 | 6.19 | 1.43 | 0 | 114 |

The 1.45 % drawdown of run 01 peaks on the 2023-03-24 Binance spot halt, when a frozen spot mark against a moving perp
created phantom equity (see Limitations).

### Parameter stability (IS)
Sets are a/k/L/H: alpha, kappa, funding lookback (days), horizon (days). BTC+ETH, carry/CVaR weights and Grossman-Zhou on
unless the label says otherwise. Sharpe with sqrt 365. No point was liquidated. kappa 1.0 earns more than 1.5; kappa was not
chosen on PnL.

| set a/k/L/H | net USDT / Sharpe / max DD % | set a/k/L/H | net USDT / Sharpe / max DD % |
|---|---|---|---|
| centre 0.60/1.5/7/30 | 13,287 / 7.51 / 1.48 | grid 0.55/1.0/7/30 | 15,804 / 7.59 / 1.77 |
| grid 0.55/1.5/7/30 | 14,075 / 7.83 / 1.40 | grid 0.55/2.0/7/30 | 11,764 / 7.66 / 1.41 |
| grid 0.60/1.0/7/30 | 16,121 / 7.91 / 1.49 | grid 0.60/2.0/7/30 | 10,793 / 7.28 / 1.34 |
| grid 0.65/1.0/7/30 | 15,410 / 7.66 / 1.65 | grid 0.65/1.5/7/30 | 12,179 / 7.22 / 1.39 |
| grid 0.65/2.0/7/30 | 9,545 / 6.97 / 0.93 | grid 0.60/1.5/3/15 | 12,347 / 7.17 / 1.13 |
| grid 0.60/1.5/3/30 | 12,095 / 6.40 / 1.36 | grid 0.60/1.5/3/60 | 10,910 / 5.36 / 1.62 |
| grid 0.60/1.5/7/15 | 12,303 / 7.47 / 1.53 | grid 0.60/1.5/7/60 | 13,623 / 7.56 / 1.05 |
| grid 0.60/1.5/14/15 | 13,144 / 8.66 / 1.40 | **C\*** 0.60/1.5/14/30 | 14,376 / 8.90 / 1.45 |
| grid 0.60/1.5/14/60 | 14,410 / 9.10 / 1.03 | grid 0.60/1.5/7/30, GZ off | 13,483 / 7.65 / 1.55 |
| grid 0.60/1.5/7/30, equal | 12,539 / 7.57 / 1.48 | grid 0.60/1.5/7/30, equal, GZ off | 12,725 / 7.63 / 1.55 |
| grid 0.60/1.5/7/30, +SOL | 11,816 / 6.87 / 1.43 | grid 0.60/1.5/7/30, +SOL, GZ off | 11,800 / 6.80 / 1.55 |
| grid 0.60/1.5/7/30, +SOL, equal | 7,375 / 4.88 / 1.53 | grid 0.60/1.5/7/30, +SOL, equal, GZ off | 6,568 / 4.08 / 1.52 |
| neighbour 0.60/1.5/21/30 | 14,353 / 8.75 / 1.04 | neighbour 0.60/1.0/14/30 | 16,633 / 8.80 / 1.66 |
| neighbour 0.60/2.0/14/30 | 11,684 / 8.76 / 1.26 | neighbour 0.55/1.5/14/30 | 14,731 / 8.86 / 1.45 |
| neighbour 0.65/1.5/14/30 | 12,802 / 8.64 / 1.15 |  |  |
## 6. Out of sample, all six runs
2024-01-01 to 2026-12-28, same definitions for every run (`scripts/audit_*.py`). "xs" is the Sharpe in excess of the
Treasury yield. Runs 02 to 06 are defined in `configs/falsification-runs.json`.

| run | net USDT | CAGR % | Sharpe 365 | Sharpe 252 | xs 365 | max DD % | liq. | fills |
|---|---|---|---|---|---|---|---|---|
| 01 baseline | 12,278 | 3.95 | 9.91 | 8.24 | -1.49 | 0.38 | 0 | 60 |
| 02 risk engine off | 12,300 | 3.95 | 8.07 | 6.70 | -1.18 | 0.49 | 3 | 48 |
| 03 unified margin | 24,261 | 7.53 | 9.79 | 8.13 | 3.86 | 0.62 | 0 | 28 |
| 04 no hurdle, no deadband | 7,809 | 2.54 | 5.91 | 4.91 | -4.63 | 1.36 | 0 | 5832 |
| 05 zero funding (placebo) | -1,189 | -0.40 | -1.68 | -1.40 | -20.15 | 1.19 | 0 | 64 |
| 06 fees x1.5 | 10,980 | 3.54 | 9.14 | 7.59 | -2.57 | 0.35 | 0 | 54 |

The liquidation count counts positions: run 02's 3 are BTC and ETH together on 2024-03-11 and ETH on 2025-08-13. Run 05
shows that without funding cash the book loses money: the return is funding.
## 7. Cost of segregated custody (run 03 minus run 01)
| window | bps/yr on starting equity | bps/yr per average notional | average notional, 01 / 03 |
|---|---|---|---|
| IS | 514 | 210 | 48,360 / 81,187 |
| OOS | 400 | 45 | 54,358 / 101,330 |

This is not a controlled comparison. The second column divides each book's PnL by its own average notional; entry times,
sizes and price paths differ between the two books.
## 8. Liquidity-at-Risk: run 01 against run 02
State at 00:00 UTC. Required buffer = 1.5 * CVaR99 of the upside excursion of the book each run holds:

| | 2024-03-11, run 01 | run 02 | 2025-08-13, run 01 | run 02 |
|---|---|---|---|---|
| perp wallet equity, USDT | 27,598 | 4,121 | 33,460 | 3,138 |
| hedged notional (target, spot price) | 74,758 | 98,746 | 60,586 | 107,092 |
| buffer B | 0.365 | 0.038 | 0.548 | 0.025 |
| required | 0.311 | 0.311 (not enforced) | 0.462 | 0.491 (not enforced) |
| at 10:00 | held | BTC 0.711 and ETH 12.819 liquidated | held | ETH 23.329 liquidated |

**The engine charges no liquidation penalty, which flatters run 02. It also has no floor for a bankrupt wallet, which does
not flatter run 02: the unfloored loss (-2,884 USDT, 2023-04-14) is already in its P&L, and a socialised loss would make run
02 higher. The liquidity trim did not raise net profit. What differs between the two runs is liquidations and volatility.**
Run 02 also switches off Basis-at-Risk and Grossman-Zhou, so the comparison does not isolate LaR (out of sample, no
Basis-at-Risk or Grossman-Zhou reduction fired in run 01).

| | run 01 IS | run 02 IS | run 01 OOS | run 02 OOS |
|---|---|---|---|---|
| annualised volatility % | 0.53 | 1.54 | 0.39 | 0.48 |
| max DD % | 1.45 | 4.08 | 0.38 | 0.49 |
| per-asset trim events | 24 | 0 | 8 | 0 |
| largest unhedged quantity | none | 55.756 ETH, 1 h | none | 0.711 BTC and 23.329 ETH, 1 h |

Run 01's OOS trims: 2024-02-20 (0.173 BTC, 3.109 ETH), 2024-11-12 (4.882 ETH), 2025-07-10 (6.669 ETH), 2025-07-17 (0.019
BTC, 3.722 ETH), 2025-08-12 (0.016 BTC, 3.053 ETH). Transfers to the perp wallet landed on 2024-02-22 (15,274 USDT),
2024-03-01 (3,164 USDT) and 2025-08-09 (5,940 USDT); another 10,410 USDT, requested on 2025-08-13, landed on 08-14.
## 9. 2026
2026-01-01 to 2026-12-28, as net % / max DD % / Sharpe (sqrt 365): strategy (run 01) 1.54 / 0.38 / 5.66; BTC buy and hold
-44.1 / 57.7 / -0.93; ETH buy and hold -47.0 / 62.1 / -0.72; 50/50 buy and hold -45.2 / 59.4 / -0.89.

The run without hurdle and deadband **lost money in 2026** (-0.46 %). Run 01 earned less than cash (3.96 %).
## 10. PnL attribution (USDT)
Accounting identity checked for every run: residual 0.

| run, IS / OOS | gross funding | basis / price | spot fees | perp fees | slippage | net |
|---|---|---|---|---|---|---|
| 01 | 16,498 / 13,615 | -25 / 41 | 1,104 / 725 | 552 / 362 | 441 / 290 | 14,376 / 12,278 |
| 02 | 22,894 / 14,196 | -2,797 / -120 | 1,223 / 934 | 613 / 467 | 490 / 374 | 17,771 / 12,300 |
| 03 | 31,695 / 25,686 | 109 / 148 | 1,500 / 828 | 750 / 414 | 600 / 331 | 28,955 / 24,261 |
| 04 | 17,381 / 12,725 | -124 / 0 | 2,809 / 2,588 | 1,404 / 1,293 | 1,124 / 1,035 | 11,920 / 7,809 |
| 05 | 0 / 0 | -22 / 27 | 893 / 640 | 447 / 320 | 357 / 256 | -1,719 / -1,189 |
| 06 | 15,286 / 12,432 | 95 / 26 | 1,599 / 836 | 799 / 418 | 426 / 223 | 12,556 / 10,980 |
## 11. VaR backtest
Forecast at 00:00 for the next day. "static" is the price and funding PnL of the target position with no trading costs
(primary series); "actual" is the change in equity. LR_POF is Kupiec, LR_IND and LR_CC are Christoffersen; p-values shown.
Run 01:

| series, IS / OOS | days | exceptions (expected) | Kupiec p | independence p | conditional p |
|---|---|---|---|---|---|
| static95 | 952 / 946 | 41 (47.6) / 38 (47.3) | 0.315 / 0.151 | 0.573 / 0.253 | 0.515 / 0.186 |
| static99 | 952 / 946 | 6 (9.5) / 6 (9.5) | 0.219 / 0.226 | 0.801 / 0.800 | 0.454 / 0.465 |
| actual95 | 952 / 946 | 58 (47.6) / 57 (47.3) | 0.134 / 0.160 | 0.908 / 0.016 | 0.324 / 0.021 |
| actual99 | 952 / 946 | 18 (9.5) / 23 (9.5) | 0.014 / 0.0002 | 0.473 / 0.011 | 0.038 / <0.0001 |

**actual99 FAILS in sample and out of sample.** The forecast covers basis and funding, not trading costs. On 17 of the 23
OOS exception days (12 of 18 in sample) there were fills and the static loss stayed within VaR: the breach came from what
the static series leaves out. The VaR amounts are small (the book's daily risk is tens of USDT), so one rebalance fee
exceeds them.

Other runs, 99 % level, exceptions (expected), Kupiec p:

| run | IS static99 | IS actual99 | OOS static99 | OOS actual99 |
|---|---|---|---|---|
| 02 | 5 (9.5), 0.107 | 16 (9.5), 0.054 | 6 (9.4), 0.228 | 21 (9.4), 0.001 |
| 03 | 5 (9.5), 0.105 | 15 (9.5), 0.100 | 5 (9.2), 0.128 | 11 (9.2), 0.563 |
| 04 | 4 (10.0), 0.030 | 19 (10.0), 0.011 | 7 (10.3), 0.269 | 29 (10.3), <0.0001 |
| 05 | 30 (9.1), <0.0001 | 44 (9.1), <0.0001 | 20 (9.5), 0.003 | 38 (9.5), <0.0001 |
| 06 | 4 (8.9), 0.063 | 20 (8.9), 0.001 | 6 (9.0), 0.285 | 19 (9.0), 0.004 |

(Run 05 is expected to fail: its forecast includes funding that is never paid.)

ES99 severity of run 01 (mean loss on exception days / mean CVaR99 forecast): static 1.04 IS and **1.58 OOS**; actual 0.91
IS and 1.45 OOS. The OOS static figure rests on 6 days. Losses exceeded the CVaR forecast on 4 of them, the largest on
2025-10-11 (101 USDT against a CVaR99 of 23). ES95 cannot be computed: the log has no CVaR95.
## 12. Deflated Sharpe Ratio
| window | days | Sharpe (annual) | benchmark for N=36 | skew | kurtosis | DSR |
|---|---|---|---|---|---|---|
| IS | 1035 | 8.90 | 4.61 | 1.44 | 10.3 | 1.000 |
| OOS | 1093 | 9.91 | 4.61 | 1.12 | 15.5 | 1.000 |

**DSR = 1.000 is not robust to autocorrelation.** At a zero rate the OOS value runs from 0.04 (corrected Sharpe, 14 lags) to
1.00 depending on the correction; the sample size correction alone, the consistent one, leaves 0.998. In excess of cash it
is about 0 either way (table in the risk review). The table above corrects for having tried 36 variants, and little else: it
assumes independent returns and a zero risk-free rate, and it says nothing about regimes absent from the sample.
## 13. Sub-periods against buy and hold (OOS)
Benchmarks on the same dates, hourly. Sharpe and Sortino are given as sqrt 252/sqrt 365. Calmar = CAGR / max DD. Fields
within a cell are separated by semicolons.

| period | strategy: net % / max DD % / Sharpe / Sortino / Calmar | BTC: net % / max DD % / Sharpe / Sortino / Calmar |
|---|---|---|
| 2024 | 7.9; 0.29; 12.14/14.61; 38.86/46.77; 27.05 | 121.3; 32.3; 1.46/1.76; 2.35/2.83; 3.74 |
| 2025 | 2.5; 0.14; 8.70/10.47; 14.98/18.02; 18.24 | -6.3; 34.8; 0.04/0.05; 0.06/0.07; -0.18 |
| 2026 | 1.5; 0.38; 4.71/5.66; 6.24/7.51; 4.09 | -44.1; 57.7; -0.77/-0.93; -1.03/-1.24; -0.77 |
| full | 12.3; 0.38; 8.24/9.91; 18.90/22.75; 10.38 | 15.9; 67.2; 0.29/0.34; 0.42/0.50; 0.08 |

| period | ETH: net % / max DD % / Sharpe / Sortino / Calmar | 50/50: net % / max DD % / Sharpe / Sortino / Calmar |
|---|---|---|
| 2024 | 46.3; 46.7; 0.75/0.90; 1.17/1.41; 0.99 | 83.8; 38.8; 1.14/1.37; 1.79/2.15; 2.16 |
| 2025 | -11.0; 61.8; 0.18/0.21; 0.27/0.32; -0.18 | -8.2; 40.8; 0.07/0.08; 0.10/0.12; -0.20 |
| 2026 | -47.0; 62.1; -0.60/-0.72; -0.84/-1.01; -0.76 | -45.2; 59.4; -0.74/-0.89; -1.00/-1.21; -0.77 |
| full | -31.0; 74.0; 0.13/0.15; 0.19/0.22; -0.16 | -7.5; 69.5; 0.18/0.21; 0.26/0.31; -0.04 |

Run 01 in excess of cash, sqrt 365: 2024 +4.65, 2025 -7.52, 2026 -8.78.
## Risk review (ex-post)
This layer was designed **after the out-of-sample result had been seen**. It is not pre-registered, it is read-only and it
changed nothing in the strategy, the parameters, the runs or the 76 accounting checks; failures are listed with the rest.
`verify_backtest.py` writes it under `cro` (`scripts/audit_cro_*.py`); figures over cash need `--cash`. Run 01 unless
stated. 8 h samples overlap (1-day returns 3 times, 3-day excursions 9 times). lambda(q) is the share of BTC exceedances of
its q quantile on which ETH also exceeds its own. J is the equal rise of the held perps that takes the perp wallet to
maintenance, at each hourly close.

| measure | IS | OOS |
|---|---|---|
| **(a)** BTC/ETH Pearson/Spearman: hedged returns; funding | 0.644 / 0.525; 0.738 / 0.746 | 0.735 / 0.547; 0.827 / 0.688 |
| Pearson / Spearman, 3-day upside excursions | 0.674 / 0.784 | 0.699 / 0.757 |
| lambda .95, .99 (joint / BTC), hedged losses | 0.265 (41/155), 0.387 (12/31) | 0.209 (34/163), 0.156 (5/32) |
| same, lowest funding | 0.310 (48/155), 0.258 (8/31) | 0.301 (49/163), 0.125 (4/32) |
| same, highest funding | 0.645 (100/155), 0.645 (20/31) | 0.785 (128/163), 0.656 (21/32) |
| same, upside excursions | 0.390 (60/154), 0.133 (4/30) | 0.423 (69/163), 0.281 (9/32) |
| Pearson on the worst 1 % of the 50/50 loss (normal pair) | -0.474 (-0.369) | -0.192 (-0.224) |
| **(b)** Euler share of basis CVaR99, BTC (of notional) | 46.4 % (57.8 %) | 26.8 % (39.8 %) |
| ETH share (of notional); days, under 5 tail points | 53.6 % (42.2 %); 428, 76 | 73.2 % (60.2 %); 519, 0 |
| tail diversification ratio, mean (min to max) | 0.264 (0.028 to 0.623) | 0.140 (0.044 to 0.333) |
| upside CVaR99: comonotone sum (as run) against joint | 0.3581 against 0.3001 | 0.2350 against 0.2140 |
| extra USDT of the comonotone sum, before kappa | 3,048 | 1,346 |
| **(c)** VaR99 exceptions, empirical; Kupiec p (days) | 6; 0.219 (952) | 6; 0.226 (946) |
| Gaussian: exceptions; Kupiec p; conditional coverage p | 3; **0.013**; **0.046** | 5; 0.109; 0.272 |
| Gaussian / empirical VaR99: mean of ratios; ratio of means | 1.889; 1.449 | 1.313; 1.305 |
| Gaussian / empirical CVaR99: mean of ratios; ratio of means | 1.434; 0.829 | 0.958; 0.973 |
| excess kurtosis of the window book returns, mean | 37.3 | 5.9 |
| **(d)** beta BTC (t); beta ETH (t) | -0.00170 (-2.26); 0.00123 (2.04) | 0.00036 (0.84); -0.00027 (-0.92) |
| beta change in BTC volatility (t) | -0.00033 (-0.60) | 0.00008 (0.19) |
| R2; p that both price betas are 0 | 0.0126; 0.077 | 0.0008; 0.642 |
| PnL in USDT per 100,000 if BTC and ETH fall 10 % (se) | +4.7 (2.9) | -0.9 (2.8) |
| mean run return, bps (se), worst 5 % BTC days; worst day | 1.36 (0.49); -9.7 | 1.52 (0.37); -2.7 |
| same, best 5 % BTC days (squeeze) | 0.51 (0.54); -8.4 | 1.28 (0.41); -5.8 |
| **(e)** Sharpe (sqrt 365), rf 0: raw; Bartlett 5 / 14 lags | 8.90; 4.80 / 3.42 | 9.91; 5.29 / 3.63 |
| over cash: raw; Bartlett 5 / 14 lags | 3.76; 1.95 / 1.35 | -1.49; -0.81 / -0.56 |
| Lo (2002) q = 365, rho 0 past 14: rf 0; over cash | 2.66; 1.03 | 2.77; -0.43 |
| autocorrelation lag 1 / 14: rf 0; over cash | 0.514 / 0.269; 0.572 / 0.354 | 0.493 / 0.344; 0.464 / 0.309 |
| Newey-West t of the mean: rf 0; over cash | 5.76; 2.28 | 6.29; -0.97 |
| DSR uncorrected: rf 0; over cash | 1.000; 0.054 | 1.000; 0.000 |
| DSR effective sample size only, 5 / 14 lags: rf 0 | 1.000 / 0.999 | 1.000 / 0.998 |
| the same over cash | 0.203 / 0.282 | 0.000 / 0.000 |
| DSR corrected Sharpe only, 5 / 14 lags: rf 0; over cash | 0.642 / 0.013; 0.000 / 0.000 | 0.883 / 0.038; 0.000 / 0.000 |
| DSR both corrections, 5 / 14 lags: rf 0; over cash | 0.577 / 0.198; 0.006 / 0.019 | 0.737 / 0.259; 0.000 / 0.000 |
| **(f)** 250-day windows green/yellow/red % (max), static VaR99 | 100/0/0 (3) | 100/0/0 (3) |
| actual P&L with fees | 72.0/28.0/0 (9) | 15.9/65.4/**18.7** (12) |
| static, Gaussian VaR99 | 100/0/0 (2) | 100/0/0 (3) |
| **(g)** Acerbi-Szekely Z2 (p); Z1, severity (p) | 0.277 (0.715); -0.147 (0.252) | -0.040 (0.368); -0.640 (**0.005**) |
| Z1: p given the exceedance count; Z1 without its largest day | 0.291; 0.071 | **0.011**; -0.098 |
| smoothed null: p of Z2, Z1; bootstrap p of Z2 | 0.766, 0.179; 0.730 | 0.423, 0.003; 0.419 |
| Gaussian forecast: Z2 (p); Z1 (p) | 0.549 (0.963); not estimable (3) | 0.022 (0.495); -0.850 (**<= 0.0001**, floor) |
| power at 5 %: Z2, losses x1.25; Z1, excess over VaR x1.25 | 0.494; 0.180 | 0.670; 0.156 |
| **(h)** net 02 minus 01 (USDT), no liquidation fee (as run) | +3,395 | +22 |
| fee 0.75 / 1.00 / 1.50 % of liquidated notional | +1,682 / +1,111 / -30 | -1,574 / -2,106 / -3,170 |
| any of those, capped at cash left; break-even rate | +3,265; 1.487 % | -248; 0.0102 % |
| **(i)** lowest J; 1st percentile, run 01 | 35.83 %; 42.42 % | 28.76 %; 32.43 % |
| the same, run 02 | 0.67 %; 8.82 % | 0.30 %; 11.28 % |
| hours J below worst close-to-close bar, run 01; run 02 | 0; 316 | 0; 197 |
| hours J below worst wick, one J (each asset's own), run 01 | 0 (0) | **125 (87)** |
| the same, run 02 | 1,744 (827) | 1,314 (1,274) |
| **(j)** perp venue fails: share of equity lost, mean (max) | 39.3 % (51.8 %) | 37.4 % (49.4 %) |
| long spot then unhedged, mean (max) | 44.3 % (73.3 %) | 50.3 % (77.4 %) |
| break-even annual default probability p* as run, recovery 0 / 20 % | 7.47 / 9.33 % | 5.73 / 7.16 % |
| at equal notional, range over both books and recoveries | 1.67 to 3.50 % | 0.39 to 0.92 % |
| USDT at 0.95 USD: mean (worst) USD PnL, USDT quotes rising | -5,453 (-5,730) | -5,415 (-5,619) |
| net USDT with a 24 / 48 / 72 h bridge | 14,376 / 14,202 / 14,062 | 12,278 / 12,220 / 12,302 |

How to read it, failures included:

- lambda(.99) rests on 4 to 21 joint points. Selecting on an extreme sum biases correlation down, so the negative
  correlations in (a) are no evidence of diversification. BTC and ETH spot price returns correlate at 0.836 and 0.821, so
  single betas are unstable.
- In sample the Gaussian VaR is rejected for being too conservative; out of sample it passes, as the empirical one does. The
  in-sample CVaR99 conclusion flips with the aggregator (Gaussian higher by mean of ratios, lower by ratio of means).
- Run 02 had two unhedged hours in each window, each about 100 % of equity directional. Their PnL was only -123 to -140 USDT
  each because the closing order fills at the next open (at the hour's close: +151, +1,048 IS; -326, -286 OOS).
- Both DSR corrections together apply the variance factor twice; the sample size one is the consistent choice. The trial
  threshold is not corrected, and autocorrelation is still about 0.3 at lag 14. The OOS shortfall against cash is not
  statistically significant.
- Only 3 of the Basel windows do not overlap, flat days are left out and this is not a regulated desk.
- Out of sample Z2 is not rejected and the severity test Z1 is: 6 exceedances, mostly 2025-10-11 (4.35 times CVaR99),
  without which Z1 is about -0.10. Z tests are one-sided, days simulated independently; 0.0001 is the simulation floor.
- The fee rates are scenarios, not a Binance tariff. Naive still wins in sample at 0.75 % and 1.00 %, and at all capped.
- The worst bars of 2021 to 2026 are BTC 12.67 % and ETH 9.54 % close to close, and BTC 31.12 % (2021-07-26) and ETH 13.37 %
  from previous close to high; one J is the largest worst jump among the assets held that hour. Run 01 survives the former
  at all hours but would have been liquidated out of sample under the latter; without that one BTC bar the count is 0. Highs
  are last trades, not mark prices.
- p* is the annual venue-failure probability above which unified margin's extra CAGR no longer pays for its extra expected
  loss. The default figures assume a risk-neutral desk, spot with a custodian that cannot default (in the simulation it is
  on `BINANCESPOT`) and no loss on the unhedged spot. The hedged book is long USDT for about all its equity, hence a PnL of
  about -5.4 % of initial capital. Unified margin (run 03) is not reverse stressed: an equal rise leaves it unchanged.
- No liquidation at any bridge delay. 72 h beating 24 h out of sample is path noise, not a recommendation.
## 14. Verification
- C# tests: 786 passed. Python tests: 24 passed (21 at the freeze, 3 added for the replay fix below), plus 33 for the
  ex-post risk review (19 deliberate formula changes in a scratch copy, 19 caught).
- Mutation testing: 155 mutants on the earlier source, 141 killed, 8 equivalent, 6 survived; then 15 new mutants for the
  pre-freeze revision, 15 killed.
- Lookahead: with data cut at 2021-06-15, 2022-06-01 and 2022-11-10, event log, risk log, fills, funding and transfers
  before the cut were identical to the full run (IS only).
- Reproduced in sample, from a clean clone of `70f6189`; tests and OOS replays passed there, data re-downloaded identical.
- Determinism: two runs of 01 gave the same hash of result and logs (IS `f859cee7...`, OOS `cba20fa0...`).
- Accounting: 76 checks in each window, 0 failed (`scripts/verify_backtest.py`).
- Independent replay (`scripts/resimulate.py`): a Python re-implementation from the CSV files matches fills, final equity
  and every 00:00 equity for all 12 runs (6 IS, 6 OOS).

**Disclosure on the replay.** The original OOS run of `run_all.sh` exited with status 1: the replay did not match run 02
(same 48 fills, final equity gap 155.91 USDT, engine lower). At the 2024-03-11 double liquidation the engine closed ETH,
whose latest price was its previous bar's close, at halfway between that close and the bar high (4028.72), and the replay
used the close (4024.20). No two-position liquidation had occurred in sample, so the branch had never been exercised. After
OOS, the check script `scripts/resim_venue.py` was corrected to mirror the engine rule and 3 tests were added. The strategy,
plugin, configurations and results were not touched; the engine figure is the official one.

The replay's author read the C# source to resolve points the specification left open, so its independence is limited.
## 15. Limitations and disclosures
- OOS is parameter-blind, not path-blind: the author already knew of the 2024 bull and the 2026 fall and had backtested BTC
  on 2024-2026 in other work.
- A data probe printed one live BTC funding rate and mark price dated 2026-12-30, after the window. It was not used.
- 2021 funding was high and flatters the IS Sharpe (13.53 in 2021, 3.36 in 2022).
- A broader guard on transfers to a bankrupt wallet was tried in sample and withdrawn (trial 35).
- The Peak rule covers only zero-volume and missing bars. The 2023-03-24 spot halt began inside a bar: its spike remains in
  the IS max drawdown and cut exposure. A phantom gain of about 5 % would lock the strategy in cash permanently.
- The source of a transfer is debited up to 1 h late (flatters survival only). Transfers are a model: fixed 24 h, no fee, no
  failure.
- No liquidation penalty (which flatters run 02) and no bankruptcy floor (the desk bears the loss) in the engine.
- Liquidation uses last-trade highs, not the mark price.
- The engine's initial-margin check ignores unrealised losses at entry.
- The liquidity trim acts on closes. A one-bar rise larger than the buffer still liquidates; a synthetic test liquidates on
  a +90 % jump from a fresh entry. The buffer at 00:00 was as low as 0.30 OOS, so much smaller jumps would do so at those
  times.
- Thin tail: about 1,095 overlapping 8 h samples in a year, so the 99 % CVaR rests on about 11 points.
- Some spot bars are missing; fills on zero-volume bars are possible.
- No custodian default, withdrawal halt or USDT depeg risk is modelled in the backtest; default and depeg are only sized ex
  post, in the risk review.
- BTC+ETH was chosen in hindsight. Idle USDT earns 0.
- Today's tick, lot, fee and margin tiers are applied to the whole history.
- December 2026 funding comes from REST without a checksum. 2 bps slippage is assumed; there is no market impact.
- Not run on Linux.
- Not tested: a real process restart mid-position (only an in-run save, wipe and load). `DATA_MANIFEST.json`,
  `configs/trial-ledger.json` and `result.json` exceed 500 lines because they are data.
## 16. Reproduce
Needs the .NET 10 SDK, Python 3.10+ (standard library only) and bash (Git Bash on Windows). Run from the repository root.
Dataset sources and SHA-256 checksums are in `DATA_MANIFEST.json`; catalog content hashes: IS
`afc169f9ac01dbe89f6e25ac32c79015c7d837dd1ca1dd8a051899d096fa5ac7`, OOS
`565785fed286cad70ceca437957c44bd51a29ad3a2f36cd28920f8931f62e08f`.

bash:
```sh
E=examples/community/gianni04-segregated-carry-cvar
for W in is oos; do for S in fetch csv; do python $E/scripts/fetch_data.py $S --window $W; done; done
dotnet run -c Release --project $E/tools/CatalogBuilder -- is data/carry
dotnet run -c Release --project $E/tools/CatalogBuilder -- oos_warm data/carry
# optional, for results over cash
curl -sSfL -o data/carry/DGS3MO.csv "https://fred.stlouisfed.org/graph/fredgraph.csv?id=DGS3MO"
bash $E/scripts/run_all.sh is
bash $E/scripts/run_all.sh oos --allow-oos
dotnet test $E/tests/SegregatedCarry.Tests
(cd $E/scripts && python -B -m unittest test_verify_backtest test_audit_cro)
```
PowerShell:
```powershell
$E = "examples/community/gianni04-segregated-carry-cvar"
foreach ($W in "is", "oos") { foreach ($S in "fetch", "csv") { python $E/scripts/fetch_data.py $S --window $W } }
dotnet run -c Release --project $E/tools/CatalogBuilder -- is data/carry
dotnet run -c Release --project $E/tools/CatalogBuilder -- oos_warm data/carry
# optional, for results over cash
curl.exe -sSfL -o data/carry/DGS3MO.csv "https://fred.stlouisfed.org/graph/fredgraph.csv?id=DGS3MO"
& "C:\Program Files\Git\bin\bash.exe" $E/scripts/run_all.sh is
& "C:\Program Files\Git\bin\bash.exe" $E/scripts/run_all.sh oos --allow-oos
dotnet test $E/tests/SegregatedCarry.Tests
Push-Location $E/scripts; python -B -m unittest test_verify_backtest test_audit_cro; Pop-Location
```
The header of `scripts/run_all.sh` lists its options. It renames an existing output folder, never deletes it.

Single run of the submitted configuration (`backtest.json`, the OOS baseline), after the data steps (bash or Git Bash; these
steps were executed with the IS config of run 01 only, and reproduced its result):
```sh
A="$(pwd -W 2>/dev/null || pwd)/out/single"
dotnet build src/Bytex.Cli/Bytex.Cli.csproj -c Release "-p:ArtifactsPath=$A"
dotnet build $E/src/SegregatedCarry/SegregatedCarry.csproj -c Release "-p:ArtifactsPath=$A"
mkdir -p out/single/plugins/SegregatedCarry
cp out/single/bin/SegregatedCarry/release/SegregatedCarry.{dll,pdb,deps.json} out/single/plugins/SegregatedCarry/
dotnet out/single/bin/Bytex.Cli/release/bytex.dll --plugins out/single/plugins \
  backtest --config $E/backtest.json --output ./reports
```
The configuration also writes `risk_log.csv` and `event_log.csv` under
`out/gianni04-segregated-carry-cvar/oos/01-baseline-segregated-cvar/`.

Figures to check in `result.json` (USDT): starting balance 100,000.00; ending balance 112,278.3763327; total commissions
(fees and slippage) 1,376.97; max drawdown percent 0.380; total orders (all filled) 60.

The engine's own `sharpeRatio` (6.83) is defined differently from the tables above: daily realised PnL of closed positions
over starting balance, annualised with sqrt 252. Its `profitFactor` (0.98) and `expectancy` are per closed leg, so they do
not describe a hedged pair.
