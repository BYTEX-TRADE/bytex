# Segregated-custody cash-and-carry with a decimal CVaR risk engine

Long spot, short perpetual, BTC and ETH on Binance, 1h bars. Spot coins sit in a cash account that
cannot support the perp margin; money moves between the two wallets with a 24 h delay. C# strategy and
venue module in `src/SegregatedCarry`, run by the BYTEX backtest engine.

## 1. Headline result, with the unflattering part

Out of sample, 2024-01-01 to 2026-12-28, one run, 100,000 USDT, parameters locked beforehand:

| measure | value |
|---|---|
| net PnL after fees, slippage and funding | +12,278 USDT (+12.3 %) |
| CAGR | 3.95 % |
| max drawdown (hourly equity) | 0.38 % |
| Sharpe, daily, zero risk-free rate | 9.91 (sqrt 365) / 8.24 (sqrt 252) |
| liquidations | 0 |
| Sharpe in excess of 3-month US Treasury yields | **-1.49** (sqrt 365) / **-1.24** (sqrt 252) |

Read these beside the headline:

- **It did not beat cash.** Compounding the 3-month Treasury yield over the same days gives +14.2 %
  (4.54 % a year) against +12.3 %. The yield was above the strategy's 3.95 % CAGR on 72 % of days.
  The strategy beat cash in 2024 only (7.9 % vs 5.3 %; 2025: 2.5 % vs 4.3 %; 2026: 1.5 % vs 4.0 %).
  The high zero-rate Sharpe comes from very low volatility (0.39 % annualised), not from a high return.
- **The naive version earned about the same.** Run 02, with the risk engine off, made +12,300 USDT out of
  sample with 3 liquidations (in an engine that charges no liquidation penalty), and +17,771 against
  +14,376 in sample.
- **Unified margin earned about twice as much** (+24,261 USDT), using about twice the notional.
- **The sample is one venue and two coins**, chosen in hindsight.

Cash benchmark source: FRED series DGS3MO
(`https://fred.stlouisfed.org/graph/fredgraph.csv?id=DGS3MO`), retrieved 2026-12-30, last observation
2026-12-28; 746 observations from 2024-01-01, mean 4.44 %. Convention: yield / 365 per calendar day,
forward-filled over non-publication days. Not computed for the in-sample window. No data file is included.

## 2. Mechanism

### Custody and wallets

- `BINANCESPOT`: cash account, holds USDT and coins, starts with 60,000 USDT. Never liquidated.
- `BINANCEPERP`: margin account, netting, 20x leverage for initial margin, starts with 40,000 USDT.
  Liquidated when balance plus unrealised PnL falls below maintenance (0.4 % of notional).
- `BRIDGE`: cash account holding money in transit, so equity shows no hole.

After FTX, a fund may require that exchange margin and assets held in custody are separate. With pooled
(unified) margin the spot coins' gains offset the short's losses at once, so a delta-neutral book is
hard to liquidate. Segregated, a rally fills the spot wallet with coin value while the perp wallet
drains, and only USDT freed by selling coins can be sent across, a day later.

### Clock and orders

A dispatch runs at T+1 s after each hourly bar stamp T. Entries, carry exits and upsizes happen at
00:00, 08:00 and 16:00 UTC; the liquidity trim is checked every hour. Orders are limit, at-the-open
(1 % band to open, 10 % to reduce), filled at the next bar's open. Both legs carry the same quantity; if
they differ afterwards the longer one is trimmed. Venue taker fees include 2 bps slippage: spot 12 bps,
perp 7 bps.

### Carry signal and entry hurdle

```
phi_i = (sum of funding rates settled over the last 14 days) / 14
b_i   = (perp_close - spot_close) / spot_close
c     = 2 * (0.0012 + 0.0007) = 0.0038
enter or upsize : phi_i > 0  and  phi_i * 30 + b_i > 1 * c
exit            : position held and phi_i < 0
```

After a liquidation the asset may not re-enter for 24 h. No trade before 60 days of history. From
`flattenAt` (2026-12-28 21:00 out of sample) everything is closed.

### Tail statistics (pure decimal)

For n losses sorted ascending x(1..n), k = ceil(n * a):

```
VaR_a  = x(k)
CVaR_a = [ sum_{i>k} x(i) + (k - n*a) * x(k) ] / (n * (1 - a))
       = min_z { z + E[max(L - z, 0)] / (1 - a) }        (Rockafellar-Uryasev)
```

Samples are taken every 8 h, window 365 days (growing from the start). A 1-day hedged return is
`(dSpot - dPerp) / Spot_prior + funding rates summed over the day`; loss is its negative.

### Sizing

```
w_i    proportional to max(phi_i, 0) / max(CVaR99_i, 0.0001)         (CVaR99 of asset i's hedged loss)
N_BaR  = 0.01 * E / CVaR99(weighted unit book)                        (Basis-at-Risk)
g      = clamp((E - 0.95*Peak) / (0.05*Peak), 0, 1), 12 decimals      (Grossman-Zhou)
cap    = min(g * 0.60 * E, N_BaR)
want_i = w_i * cap - current_i ;  buy only if want_i > 0.10 * E       (deadband)
```

E is equity. Peak rises only when every held leg has a bar with volume at that stamp. Purchases are then
scaled to the room left under the cap, free spot USDT, perp initial margin and the liquidity level
below. Reductions (pro rata) happen when the held notional exceeds N_BaR, or g * 0.60 * E once
Grossman-Zhou's own cut is larger than the deadband or g = 0; the excess must also exceed the deadband
unless the cap is zero. An order is sent only if its size after scaling still exceeds the deadband.

### Liquidity-at-Risk buffer

```
U      = max(perp high over the next 3 days) / close - 1     (completed samples only)
C      = CVaR99 of U, notional-weighted over assets
B      = (W - M) / N        W = perp cash - pending debit + unrealised PnL
                            M = maintenance, N = short notional
if B < 1.5 * C : close fraction f of both legs of every asset
r = 1.25 * 1.5 * C ;  f = (N*(r + M/N) - W) / (N*(r + M/N - 0.0007))
```

Entries and upsizes must leave B at or above r.

### Transfers

At 00:00, if the spot wallet is more than 5 % of E away from 0.60 * E, one transfer is requested. From
spot at most the free USDT; from perp at most the balance less initial margin and unrealised losses,
and only if the restore level still holds. The source is debited at the next engine clock instant (up to
1 h later); the destination is credited 24 h after the request. No fee.

## 3. Literature

- Rockafellar and Uryasev (2000): CVaR as a minimisation; used as the tail measure.
- Acerbi and Tasche (2002): expected shortfall with a fractional weight at the quantile; the estimator.
- Brunnermeier and Pedersen (2009): funding and market liquidity spirals; why the margin wallet has its
  own buffer.
- Constantinides (1986): no-trade region under proportional costs; the deadband.
- Garleanu and Pedersen (2013): trade only part of the way when costs matter; the cost hurdle and
  deadband are a much cruder rule.
- Grossman and Zhou (1993): exposure proportional to the distance from a drawdown floor.
- Kupiec (1995): proportion-of-failures test of VaR.
- Christoffersen (1998): independence and conditional coverage of VaR exceedances.
- Bailey and Lopez de Prado (2014): Deflated Sharpe Ratio for the number of trials.

## 4. Protocol

- Market: Binance spot and USD-M perpetual, BTCUSDT and ETHUSDT (SOLUSDT was in the grid), 1h bars and
  funding from data.binance.vision archives with checksums; December 2026 funding from REST.
- In sample (IS) 2021-01-01..2023-12-31 (first eligible trading day 2021-03-02). Out of sample (OOS)
  2024-01-01..2026-12-28, with 2023 as a non-trading warm-up.
- Firewall: no OOS price, funding rate or return was looked at before the freeze.
- Engine base commit `0cc833d`; freeze commit `7c3fff90063f36c7417048d9f09240f0b5c4e977`.
- 36 trials: 24 grid points, 5 neighbours, 5 ablations, 1 withdrawn code variant (a broader transfer
  guard), 1 pre-freeze code revision (Peak and rounding). All are in `configs/trial-ledger.json`.
- Locked C*: alpha 0.60, kappa 1.5, lookback 14 d, horizon 30 d, BTC+ETH, carry/CVaR weights,
  Grossman-Zhou on. It ranked 2nd of the 24 grid points by Sharpe. The grid, the budget and the IS gate
  were written in advance; the choice of C* (best lookback row, interior horizon, other values at the
  pre-declared centre) was written after the grid results, before the neighbour runs and before any OOS
  access. This was one scripted grid, not several competing teams.
- IS gate, set beforehand: net PnL > 0, Sharpe > 1.5, max DD < 5 %, no liquidation, neighbours positive.
- None of this can be verified from outside: the rules were kept in a private design log (the "SPEC" items
  cited in scripts and ledger), not included here, and the freeze commit was not pushed before the OOS run.
- OOS was run once (2026-12-30, 12:53 to 12:55 UTC). No strategy source, parameter or config changed
  afterwards.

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

The 1.45 % drawdown of run 01 peaks on the 2023-03-24 Binance spot halt, when a frozen spot mark
against a moving perp created phantom equity (see Limitations).

### Parameter stability (IS)

a = alpha, k = kappa, L = funding lookback (days), H = horizon (days). Sharpe 365. No point was
liquidated. kappa 1.0 earns more than 1.5; kappa was not chosen on PnL.

| set | a | k | L | H | universe | weights | GZ | net USDT | Sharpe | max DD % |
|---|---|---|---|---|---|---|---|---|---|---|
| centre | 0.60 | 1.5 | 7 | 30 | BTC+ETH | carry/CVaR | on | 13,287 | 7.51 | 1.48 |
| grid | 0.55 | 1.0 | 7 | 30 | BTC+ETH | carry/CVaR | on | 15,804 | 7.59 | 1.77 |
| grid | 0.55 | 1.5 | 7 | 30 | BTC+ETH | carry/CVaR | on | 14,075 | 7.83 | 1.40 |
| grid | 0.55 | 2.0 | 7 | 30 | BTC+ETH | carry/CVaR | on | 11,764 | 7.66 | 1.41 |
| grid | 0.60 | 1.0 | 7 | 30 | BTC+ETH | carry/CVaR | on | 16,121 | 7.91 | 1.49 |
| grid | 0.60 | 2.0 | 7 | 30 | BTC+ETH | carry/CVaR | on | 10,793 | 7.28 | 1.34 |
| grid | 0.65 | 1.0 | 7 | 30 | BTC+ETH | carry/CVaR | on | 15,410 | 7.66 | 1.65 |
| grid | 0.65 | 1.5 | 7 | 30 | BTC+ETH | carry/CVaR | on | 12,179 | 7.22 | 1.39 |
| grid | 0.65 | 2.0 | 7 | 30 | BTC+ETH | carry/CVaR | on | 9,545 | 6.97 | 0.93 |
| grid | 0.60 | 1.5 | 3 | 15 | BTC+ETH | carry/CVaR | on | 12,347 | 7.17 | 1.13 |
| grid | 0.60 | 1.5 | 3 | 30 | BTC+ETH | carry/CVaR | on | 12,095 | 6.40 | 1.36 |
| grid | 0.60 | 1.5 | 3 | 60 | BTC+ETH | carry/CVaR | on | 10,910 | 5.36 | 1.62 |
| grid | 0.60 | 1.5 | 7 | 15 | BTC+ETH | carry/CVaR | on | 12,303 | 7.47 | 1.53 |
| grid | 0.60 | 1.5 | 7 | 60 | BTC+ETH | carry/CVaR | on | 13,623 | 7.56 | 1.05 |
| grid | 0.60 | 1.5 | 14 | 15 | BTC+ETH | carry/CVaR | on | 13,144 | 8.66 | 1.40 |
| **C\*** | 0.60 | 1.5 | 14 | 30 | BTC+ETH | carry/CVaR | on | 14,376 | 8.90 | 1.45 |
| grid | 0.60 | 1.5 | 14 | 60 | BTC+ETH | carry/CVaR | on | 14,410 | 9.10 | 1.03 |
| grid | 0.60 | 1.5 | 7 | 30 | BTC+ETH | carry/CVaR | off | 13,483 | 7.65 | 1.55 |
| grid | 0.60 | 1.5 | 7 | 30 | BTC+ETH | equal | on | 12,539 | 7.57 | 1.48 |
| grid | 0.60 | 1.5 | 7 | 30 | BTC+ETH | equal | off | 12,725 | 7.63 | 1.55 |
| grid | 0.60 | 1.5 | 7 | 30 | +SOL | carry/CVaR | on | 11,816 | 6.87 | 1.43 |
| grid | 0.60 | 1.5 | 7 | 30 | +SOL | carry/CVaR | off | 11,800 | 6.80 | 1.55 |
| grid | 0.60 | 1.5 | 7 | 30 | +SOL | equal | on | 7,375 | 4.88 | 1.53 |
| grid | 0.60 | 1.5 | 7 | 30 | +SOL | equal | off | 6,568 | 4.08 | 1.52 |
| neighbour | 0.60 | 1.5 | 21 | 30 | BTC+ETH | carry/CVaR | on | 14,353 | 8.75 | 1.04 |
| neighbour | 0.60 | 1.0 | 14 | 30 | BTC+ETH | carry/CVaR | on | 16,633 | 8.80 | 1.66 |
| neighbour | 0.60 | 2.0 | 14 | 30 | BTC+ETH | carry/CVaR | on | 11,684 | 8.76 | 1.26 |
| neighbour | 0.55 | 1.5 | 14 | 30 | BTC+ETH | carry/CVaR | on | 14,731 | 8.86 | 1.45 |
| neighbour | 0.65 | 1.5 | 14 | 30 | BTC+ETH | carry/CVaR | on | 12,802 | 8.64 | 1.15 |

## 6. Out of sample, all six runs

2024-01-01 to 2026-12-28, same definitions for every run (`scripts/audit_*.py`). "xs" is the Sharpe in
excess of the Treasury yield. Runs 02 to 06 are defined in `configs/falsification-runs.json`.

| run | net USDT | CAGR % | Sharpe 365 | Sharpe 252 | xs 365 | max DD % | liq. | fills |
|---|---|---|---|---|---|---|---|---|
| 01 baseline | 12,278 | 3.95 | 9.91 | 8.24 | -1.49 | 0.38 | 0 | 60 |
| 02 risk engine off | 12,300 | 3.95 | 8.07 | 6.70 | -1.18 | 0.49 | 3 | 48 |
| 03 unified margin | 24,261 | 7.53 | 9.79 | 8.13 | 3.86 | 0.62 | 0 | 28 |
| 04 no hurdle, no deadband | 7,809 | 2.54 | 5.91 | 4.91 | -4.63 | 1.36 | 0 | 5832 |
| 05 zero funding (placebo) | -1,189 | -0.40 | -1.68 | -1.40 | -20.15 | 1.19 | 0 | 64 |
| 06 fees x1.5 | 10,980 | 3.54 | 9.14 | 7.59 | -2.57 | 0.35 | 0 | 54 |

The liquidation count counts positions: run 02's 3 are BTC and ETH together on 2024-03-11 and ETH on
2025-08-13. Run 05 shows that without funding cash the book loses money: the return is funding.

## 7. Cost of segregated custody (run 03 minus run 01)

| window | bps/yr on starting equity | bps/yr per average notional | average notional, 01 / 03 |
|---|---|---|---|
| IS | 514 | 210 | 48,360 / 81,187 |
| OOS | 400 | 45 | 54,358 / 101,330 |

This is not a controlled comparison. The second column divides each book's PnL by its own average
notional; entry times, sizes and price paths differ between the two books.

## 8. Liquidity-at-Risk: run 01 against run 02

State at 00:00 UTC. Required buffer = 1.5 * CVaR99 of the upside excursion of the book each run holds:

| | 2024-03-11, run 01 | run 02 | 2025-08-13, run 01 | run 02 |
|---|---|---|---|---|
| perp wallet equity, USDT | 27,598 | 4,121 | 33,460 | 3,138 |
| hedged notional (target, spot price) | 74,758 | 98,746 | 60,586 | 107,092 |
| buffer B | 0.365 | 0.038 | 0.548 | 0.025 |
| required | 0.311 | 0.311 (not enforced) | 0.462 | 0.491 (not enforced) |
| at 10:00 | held | BTC 0.711 and ETH 12.819 liquidated | held | ETH 23.329 liquidated |

**The engine charges no liquidation penalty and does not floor a bankrupt wallet, which flatters run 02.
The liquidity trim did not raise net profit. What differs between the two runs is liquidations and
volatility.** Run 02 also switches off Basis-at-Risk and Grossman-Zhou, so the comparison does not
isolate LaR (out of sample, no Basis-at-Risk or Grossman-Zhou reduction fired in run 01).

| | run 01 IS | run 02 IS | run 01 OOS | run 02 OOS |
|---|---|---|---|---|
| annualised volatility % | 0.53 | 1.54 | 0.39 | 0.48 |
| max DD % | 1.45 | 4.08 | 0.38 | 0.49 |
| per-asset trim events | 24 | 0 | 8 | 0 |
| largest unhedged quantity | none | 55.756 ETH, 1 h | none | 0.711 BTC and 23.329 ETH, 1 h |

Run 01's OOS trims: 2024-02-20 (0.173 BTC, 3.109 ETH), 2024-11-12 (4.882 ETH), 2025-07-10 (6.669 ETH),
2025-07-17 (0.019 BTC, 3.722 ETH), 2025-08-12 (0.016 BTC, 3.053 ETH). Transfers to the perp wallet
landed on 2024-02-22 (15,274 USDT), 2024-03-01 (3,164 USDT) and 2025-08-09 (5,940 USDT); another
10,410 USDT, requested on 2025-08-13, landed on 08-14.

## 9. 2026

2026-01-01 to 2026-12-28.

| book | net % | max DD % | Sharpe 365 |
|---|---|---|---|
| strategy (run 01) | 1.54 | 0.38 | 5.66 |
| BTC buy and hold | -44.1 | 57.7 | -0.93 |
| ETH buy and hold | -47.0 | 62.1 | -0.72 |
| 50/50 buy and hold | -45.2 | 59.4 | -0.89 |

The run without hurdle and deadband **lost money in 2026** (-0.46 %). Run 01 earned less than cash
(3.96 %).

## 10. PnL attribution (USDT)

Accounting identity checked for every run: residual 0.

| run | gross funding | basis / price | spot fees | perp fees | slippage | net |
|---|---|---|---|---|---|---|
| IS 01 | 16,498 | -25 | 1,104 | 552 | 441 | 14,376 |
| IS 02 | 22,894 | -2,797 | 1,223 | 613 | 490 | 17,771 |
| IS 03 | 31,695 | 109 | 1,500 | 750 | 600 | 28,955 |
| IS 04 | 17,381 | -124 | 2,809 | 1,404 | 1,124 | 11,920 |
| IS 05 | 0 | -22 | 893 | 447 | 357 | -1,719 |
| IS 06 | 15,286 | 95 | 1,599 | 799 | 426 | 12,556 |
| OOS 01 | 13,615 | 41 | 725 | 362 | 290 | 12,278 |
| OOS 02 | 14,196 | -120 | 934 | 467 | 374 | 12,300 |
| OOS 03 | 25,686 | 148 | 828 | 414 | 331 | 24,261 |
| OOS 04 | 12,725 | 0 | 2,588 | 1,293 | 1,035 | 7,809 |
| OOS 05 | 0 | 27 | 640 | 320 | 256 | -1,189 |
| OOS 06 | 12,432 | 26 | 836 | 418 | 223 | 10,980 |

## 11. VaR backtest

Forecast at 00:00 for the next day. "static" is the price and funding PnL of the target position with no
trading costs (primary series); "actual" is the change in equity. LR_POF is Kupiec, LR_IND and LR_CC are
Christoffersen; p-values shown. Run 01:

| window, series | days | exceptions (expected) | Kupiec p | independence p | conditional p |
|---|---|---|---|---|---|
| IS static95 | 952 | 41 (47.6) | 0.315 | 0.573 | 0.515 |
| IS static99 | 952 | 6 (9.5) | 0.219 | 0.801 | 0.454 |
| IS actual95 | 952 | 58 (47.6) | 0.134 | 0.908 | 0.324 |
| IS actual99 | 952 | 18 (9.5) | 0.014 | 0.473 | 0.038 |
| OOS static95 | 946 | 38 (47.3) | 0.151 | 0.253 | 0.186 |
| OOS static99 | 946 | 6 (9.5) | 0.226 | 0.800 | 0.465 |
| OOS actual95 | 946 | 57 (47.3) | 0.160 | 0.016 | 0.021 |
| OOS actual99 | 946 | 23 (9.5) | 0.0002 | 0.011 | <0.0001 |

**actual99 FAILS in sample and out of sample.** The forecast covers basis and funding, not trading costs.
On 17 of the 23 OOS exception days (12 of 18 in sample) there were fills and the static loss stayed
within VaR: the breach came from what the static series leaves out. The VaR amounts are small (the
book's daily risk is tens of USDT), so one rebalance fee exceeds them.

Other runs, 99 % level, exceptions (expected), Kupiec p:

| run | IS static99 | IS actual99 | OOS static99 | OOS actual99 |
|---|---|---|---|---|
| 02 | 5 (9.5), 0.107 | 16 (9.5), 0.054 | 6 (9.4), 0.228 | 21 (9.4), 0.001 |
| 03 | 5 (9.5), 0.105 | 15 (9.5), 0.100 | 5 (9.2), 0.128 | 11 (9.2), 0.563 |
| 04 | 4 (10.0), 0.030 | 19 (10.0), 0.011 | 7 (10.3), 0.269 | 29 (10.3), <0.0001 |
| 05 | 30 (9.1), <0.0001 | 44 (9.1), <0.0001 | 20 (9.5), 0.003 | 38 (9.5), <0.0001 |
| 06 | 4 (8.9), 0.063 | 20 (8.9), 0.001 | 6 (9.0), 0.285 | 19 (9.0), 0.004 |

(Run 05 is expected to fail: its forecast includes funding that is never paid.)

ES99 severity of run 01 (mean loss on exception days / mean CVaR99 forecast): static 1.04 IS and
**1.58 OOS**; actual 0.91 IS and 1.45 OOS. The OOS static figure rests on 6 days. Losses exceeded the
CVaR forecast on 4 of them, the largest on 2025-10-11 (101 USDT against a CVaR99 of 23). ES95 cannot be computed: the log has no CVaR95.

## 12. Deflated Sharpe Ratio

| window | days | Sharpe (annual) | benchmark for N=36 | skew | kurtosis | DSR |
|---|---|---|---|---|---|---|
| IS | 1035 | 8.90 | 4.61 | 1.44 | 10.3 | 1.000 |
| OOS | 1093 | 9.91 | 4.61 | 1.12 | 15.5 | 1.000 |

This corrects for having tried 36 variants, and little else. It assumes independent returns, while carry
returns are autocorrelated; it uses a zero risk-free rate, and in excess of cash the OOS Sharpe is
negative; it says nothing about regimes absent from the sample.

## 13. Sub-periods against buy and hold (OOS)

Benchmarks on the same dates, hourly. Each pair is sqrt 252 / sqrt 365. Calmar = CAGR / max DD.

| book, period | net % | max DD % | Sharpe | Sortino | Calmar |
|---|---|---|---|---|---|
| strategy 2024 | 7.9 | 0.29 | 12.14 / 14.61 | 38.86 / 46.77 | 27.05 |
| strategy 2025 | 2.5 | 0.14 | 8.70 / 10.47 | 14.98 / 18.02 | 18.24 |
| strategy 2026 | 1.5 | 0.38 | 4.71 / 5.66 | 6.24 / 7.51 | 4.09 |
| strategy full | 12.3 | 0.38 | 8.24 / 9.91 | 18.90 / 22.75 | 10.38 |
| BTC 2024 | 121.3 | 32.3 | 1.46 / 1.76 | 2.35 / 2.83 | 3.74 |
| BTC 2025 | -6.3 | 34.8 | 0.04 / 0.05 | 0.06 / 0.07 | -0.18 |
| BTC 2026 | -44.1 | 57.7 | -0.77 / -0.93 | -1.03 / -1.24 | -0.77 |
| BTC full | 15.9 | 67.2 | 0.29 / 0.34 | 0.42 / 0.50 | 0.08 |
| ETH 2024 | 46.3 | 46.7 | 0.75 / 0.90 | 1.17 / 1.41 | 0.99 |
| ETH 2025 | -11.0 | 61.8 | 0.18 / 0.21 | 0.27 / 0.32 | -0.18 |
| ETH 2026 | -47.0 | 62.1 | -0.60 / -0.72 | -0.84 / -1.01 | -0.76 |
| ETH full | -31.0 | 74.0 | 0.13 / 0.15 | 0.19 / 0.22 | -0.16 |
| 50/50 2024 | 83.8 | 38.8 | 1.14 / 1.37 | 1.79 / 2.15 | 2.16 |
| 50/50 2025 | -8.2 | 40.8 | 0.07 / 0.08 | 0.10 / 0.12 | -0.20 |
| 50/50 2026 | -45.2 | 59.4 | -0.74 / -0.89 | -1.00 / -1.21 | -0.77 |
| 50/50 full | -7.5 | 69.5 | 0.18 / 0.21 | 0.26 / 0.31 | -0.04 |

Run 01 in excess of cash, sqrt 365: 2024 +4.65, 2025 -7.52, 2026 -8.78.

## 14. Verification

- C# tests: 786 passed. Python tests: 24 passed (21 at the freeze, 3 added for the replay fix below).
- Mutation testing: 155 mutants on the earlier source, 141 killed, 8 equivalent, 6 survived; then 15
  new mutants for the pre-freeze revision, 15 killed.
- Lookahead: with data cut at 2021-06-15, 2022-06-01 and 2022-11-10, event log, risk log, fills, funding
  and transfers before the cut were identical to the full run (IS only).
- Determinism: two runs of 01 gave the same hash of result and logs (IS `f859cee7...`, OOS
  `cba20fa0...`).
- Accounting: 76 checks in each window, 0 failed (`scripts/verify_backtest.py`).
- Independent replay (`scripts/resimulate.py`): a Python re-implementation from the CSV files matches
  fills, final equity and every 00:00 equity for all 12 runs (6 IS, 6 OOS).

**Disclosure on the replay.** The original OOS run of `run_all.sh` exited with status 1: the replay did
not match run 02 (same 48 fills, final equity gap 155.91 USDT, engine lower). At the 2024-03-11 double
liquidation the engine closed ETH, whose latest price was its previous bar's close, at halfway between
that close and the bar high (4028.72), and the replay used the close (4024.20). No two-position
liquidation had occurred in sample, so the branch had never been exercised. After OOS, the check script
`scripts/resim_venue.py` was corrected to mirror the engine rule and 3 tests were added. The strategy,
plugin, configurations and results were not touched; the engine figure is the official one.

The replay's author read the C# source to resolve points the specification left open, so its
independence is limited.

## 15. Limitations and disclosures

- OOS is parameter-blind, not path-blind: the author already knew of the 2024 bull and the 2026 fall and
  had backtested BTC on 2024-2026 in other work.
- A data probe printed one live BTC funding rate and mark price dated 2026-12-30, after the window. It
  was not used.
- 2021 funding was high and flatters the IS Sharpe (13.53 in 2021, 3.36 in 2022).
- A broader guard on transfers to a bankrupt wallet was tried in sample and withdrawn (trial 35).
- The Peak rule covers only zero-volume and missing bars. The 2023-03-24 spot halt began inside a bar:
  its spike remains in the IS max drawdown and cut exposure. A phantom gain of about 5 % would lock the
  strategy in cash permanently.
- The source of a transfer is debited up to 1 h late (flatters survival only). Transfers are a model:
  fixed 24 h, no fee, no failure.
- No liquidation penalty and no bankruptcy floor in the engine.
- Liquidation uses last-trade highs, not the mark price.
- The engine's initial-margin check ignores unrealised losses at entry.
- The liquidity trim acts on closes. A one-bar rise larger than the buffer still liquidates; a synthetic
  test liquidates on a +90 % jump from a fresh entry. The buffer at 00:00 was as low as 0.30 OOS, so
  much smaller jumps would do so at those times.
- Thin tail: about 1,095 overlapping 8 h samples in a year, so the 99 % CVaR rests on about 11 points.
- Some spot bars are missing; fills on zero-volume bars are possible.
- No custodian default, withdrawal halt or USDT depeg risk is modelled.
- BTC+ETH was chosen in hindsight. Idle USDT earns 0.
- Today's tick, lot, fee and margin tiers are applied to the whole history.
- December 2026 funding comes from REST without a checksum.
- 2 bps slippage is assumed; there is no market impact.
- Not run on Linux.
- Not tested: a real process restart mid-position (only an in-run save, wipe and load).

## 16. Reproduce

Needs the .NET 10 SDK, Python 3.10+ (standard library only) and bash (Git Bash on Windows). Run from the
repository root. Dataset sources and SHA-256 checksums are in `DATA_MANIFEST.json`; catalog content
hashes: IS `afc169f9ac01dbe89f6e25ac32c79015c7d837dd1ca1dd8a051899d096fa5ac7`, OOS
`565785fed286cad70ceca437957c44bd51a29ad3a2f36cd28920f8931f62e08f`.

bash:

```sh
E=examples/community/gianni04-segregated-carry-cvar
for W in is oos; do
  python $E/scripts/fetch_data.py fetch --window $W && python $E/scripts/fetch_data.py csv --window $W
done
dotnet run -c Release --project $E/tools/CatalogBuilder -- is data/carry
dotnet run -c Release --project $E/tools/CatalogBuilder -- oos_warm data/carry
bash $E/scripts/run_all.sh is
bash $E/scripts/run_all.sh oos --allow-oos
dotnet test $E/tests/SegregatedCarry.Tests
(cd $E/scripts && python -B -m unittest test_verify_backtest)
```

PowerShell:

```powershell
$E = "examples/community/gianni04-segregated-carry-cvar"
foreach ($W in "is", "oos") {
  python $E/scripts/fetch_data.py fetch --window $W
  python $E/scripts/fetch_data.py csv --window $W
}
dotnet run -c Release --project $E/tools/CatalogBuilder -- is data/carry
dotnet run -c Release --project $E/tools/CatalogBuilder -- oos_warm data/carry
& "C:\Program Files\Git\bin\bash.exe" $E/scripts/run_all.sh is
& "C:\Program Files\Git\bin\bash.exe" $E/scripts/run_all.sh oos --allow-oos
```

The header of `scripts/run_all.sh` lists its options. It renames an existing output folder, never
deletes it.

Single run of the submitted configuration (`backtest.json`, the OOS baseline), after the data steps
(bash or Git Bash; these steps were executed with the IS config of run 01 only, and reproduced its result):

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

### Figures to check in `result.json` (USDT)

| field | value |
|---|---|
| starting balance | 100,000.00 |
| ending balance | 112,278.3763327 |
| total commissions (fees and slippage) | 1,376.97 |
| max drawdown percent | 0.380 |
| total orders (all filled) | 60 |

The engine's own `sharpeRatio` (6.83) is defined differently from the tables above: daily realised PnL of
closed positions over starting balance, annualised with sqrt 252. Its `profitFactor` (0.98) and
`expectancy` are per closed leg, so they do not describe a hedged pair.
