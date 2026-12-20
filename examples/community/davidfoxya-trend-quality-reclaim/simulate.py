#!/usr/bin/env python3
"""Independent logic check for strategy.json (NOT an Engine backtest).

Generates synthetic 1-minute bars with the same *distribution shape* as the
repository's sample catalog (seeded random walk, start 50,000, drift term
(uniform-0.48)*price*0.002, wicks up to 0.1% of price) using our own seeds,
then replays the document's entry/exit rules in plain Python:

  entry: linreg(240) slope > 0 and R^2 >= 0.45, close crosses above EMA(120),
         RSI(14) < 70, 0.0004 < ATR(14)/close < 0.004, flat, cooldown ok,
         daily realised loss < 2% of balance
  size : risk 0.5% of balance to a 3*ATR stop, capped at 20% notional
  exit : stop -3 ATR, target +2.5R, stop to breakeven after +1.5R,
         time stop 480 bars; 0.1% taker fee each side (SIM instrument fee)

Synthetic data proves the rules fire and the risk caps bind as designed.
It is not evidence about real markets and must not be quoted as performance.
The submission's result.json must come from the Engine itself.
"""
import json, math, random, statistics

BARS, SEEDS = 20000, [7, 11, 23, 42, 101]
START_BALANCE, FEE = 100_000.0, 0.001


def gen(seed, n=BARS):
    rng, price, bars = random.Random(seed), 50_000.0, []
    for _ in range(n):
        drift = (rng.random() - 0.48) * price * 0.002
        o, c = price, max(1.0, price + drift)
        h = max(o, c) + rng.random() * price * 0.001
        l = min(o, c) - rng.random() * price * 0.001
        bars.append((o, h, l, c))
        price = c
    return bars


def ema_series(xs, period):
    k, out, cur = 2 / (period + 1), [], None
    for x in xs:
        cur = x if cur is None else x * k + cur * (1 - k)
        out.append(cur)
    return out


def rsi_series(closes, period=14):
    out, gains, losses = [None] * len(closes), [], []
    avg_g = avg_l = None
    for i in range(1, len(closes)):
        d = closes[i] - closes[i - 1]
        g, l = max(d, 0.0), max(-d, 0.0)
        if avg_g is None:
            gains.append(g); losses.append(l)
            if len(gains) == period:
                avg_g, avg_l = statistics.fmean(gains), statistics.fmean(losses)
            else:
                continue
        else:
            avg_g = (avg_g * (period - 1) + g) / period
            avg_l = (avg_l * (period - 1) + l) / period
        out[i] = 100.0 if avg_l == 0 else 100 - 100 / (1 + avg_g / avg_l)
    return out


def atr_series(bars, period=14):
    out, trs, cur = [None] * len(bars), [], None
    for i, (o, h, l, c) in enumerate(bars):
        pc = bars[i - 1][3] if i else c
        tr = max(h - l, abs(h - pc), abs(l - pc))
        if cur is None:
            trs.append(tr)
            if len(trs) == period:
                cur = statistics.fmean(trs); out[i] = cur
        else:
            cur = (cur * (period - 1) + tr) / period
            out[i] = cur
    return out


def linreg(ys):
    n = len(ys); mx, my = (n - 1) / 2, statistics.fmean(ys)
    sxx = sum((i - mx) ** 2 for i in range(n))
    sxy = sum((i - mx) * (y - my) for i, y in enumerate(ys))
    slope = sxy / sxx
    ss_tot = sum((y - my) ** 2 for y in ys)
    ss_res = sum((y - (my + slope * (i - mx))) ** 2 for i, y in enumerate(ys))
    return slope, (1 - ss_res / ss_tot if ss_tot else 1.0)


def run(seed):
    bars = gen(seed)
    closes = [b[3] for b in bars]
    ema, rsi, atr = ema_series(closes, 120), rsi_series(closes), atr_series(bars, 30)
    balance, trades, pos = START_BALANCE, [], None
    cooldown_until, day_pnl, cur_day = -1, 0.0, 0
    peak, max_dd = balance, 0.0
    for i in range(240, len(bars)):
        day = i // 1440
        if day != cur_day:
            cur_day, day_pnl = day, 0.0
        o, h, l, c = bars[i]
        if pos:
            stop, target, qty, entry, opened, be = pos
            if not be and h >= entry + 1.5 * (entry - stop):
                stop, be = entry, True
            exit_price = reason = None
            if l <= stop:
                exit_price, reason = stop, ("breakeven" if be else "stop")
            elif h >= target:
                exit_price, reason = target, "target"
            elif i - opened >= 480:
                exit_price, reason = c, "time"
            if exit_price is not None:
                pnl = qty * (exit_price - entry) - FEE * qty * (entry + exit_price)
                balance += pnl; day_pnl += pnl
                trades.append({"reason": reason, "pnl": round(pnl, 2)})
                if pnl < 0:
                    cooldown_until = i + 120
                pos = None
            peak = max(peak, balance); max_dd = max(max_dd, peak - balance)
            continue
        if i <= cooldown_until or day_pnl <= -0.02 * balance:
            continue
        if rsi[i] is None or atr[i] is None:
            continue
        slope, r2 = linreg(closes[i - 239:i + 1])
        reclaim = closes[i - 1] <= ema[i - 1] and c > ema[i]
        if not (slope > 0 and r2 >= 0.45 and reclaim and rsi[i] < 70
                and 0.0004 < atr[i] / c < 0.004):
            continue
        stop_dist = 3.0 * atr[i]
        qty = min(0.005 * balance / stop_dist, 0.20 * balance / c)
        pos = (c - stop_dist, c + 2.5 * stop_dist, qty, c, i, False)
    wins = sum(1 for t in trades if t["pnl"] > 0)
    return {"seed": seed, "bars": BARS, "trades": len(trades), "wins": wins,
            "win_rate": round(wins / len(trades), 3) if trades else None,
            "final_balance_usdt": round(balance, 2),
            "max_drawdown_usdt": round(max_dd, 2),
            "exit_reasons": {r: sum(1 for t in trades if t["reason"] == r)
                             for r in ("stop", "target", "breakeven", "time")}}


if __name__ == "__main__":
    results = [run(s) for s in SEEDS]
    print(json.dumps({"data": "synthetic random walk, own generator/seeds; "
                              "logic check only, not market performance",
                      "fee_per_side": FEE, "runs": results}, indent=2))
