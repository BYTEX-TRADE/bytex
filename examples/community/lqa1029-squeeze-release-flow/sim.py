#!/usr/bin/env python3
"""Independent reference simulator for the squeeze-release-flow strategy.

This is NOT the Bytex engine. It re-implements the documented rules in plain
Python so a reviewer can check that the logic trades, respects its risk rules,
and behaves sensibly across volatility regimes, on deterministic synthetic
data. It makes no claim about live BTCUSDT profitability.

Data: 30,000 synthetic 1-minute bars, seed 20261227, in 2,500-bar regime
blocks cycling through quiet / trend-up / chop / trend-down / volatile.
Volume rises on up bars in trend regimes so the Money Flow Index has signal.
Fees: 0.1% each side. Entry at signal-bar close. Within a bar the stop is
checked before the target; the breakeven trail arms after 1R is reached.
"""
import json, math, random, statistics

SEED = 20261227
N = 30000
FEE = 0.001
START = 100000.0
SIZE_PCT = 0.25
BAND = 20
SQUEEZE_BARS = 6
MFI_FLOOR = 55.0
COOLDOWN = 60
TIME_STOP = 240


def gen_bars(seed=SEED, n=N):
    rng = random.Random(seed)
    regimes = [  # (drift/bar, vol/bar, volume bias on up bars)
        (0.00000, 0.00035, 1.0),   # quiet (squeeze-prone)
        (0.00045, 0.00090, 1.8),   # trend up
        (0.00000, 0.00110, 1.0),   # chop
        (-0.00045, 0.00090, 0.6),  # trend down
        (0.00010, 0.00220, 1.2),   # volatile
    ]
    bars, price = [], 50000.0
    for i in range(n):
        drift, vol, bias = regimes[(i // 2500) % len(regimes)]
        o = price
        c = o * math.exp(drift + rng.gauss(0, vol))
        h = max(o, c) * (1 + abs(rng.gauss(0, vol * 0.5)))
        l = min(o, c) * (1 - abs(rng.gauss(0, vol * 0.5)))
        v = rng.uniform(1, 10) * (bias if c > o else 1.0)
        bars.append((o, h, l, c, v))
        price = c
    return bars


def ema_series(xs, period):
    k, out, cur = 2 / (period + 1), [], None
    for x in xs:
        cur = x if cur is None else x * k + cur * (1 - k)
        out.append(cur)
    return out


def atr_series(bars, period=14):
    out, cur = [], None
    for i, (o, h, l, c, v) in enumerate(bars):
        pc = bars[i - 1][3] if i else c
        tr = max(h - l, abs(h - pc), abs(l - pc))
        cur = tr if cur is None else (cur * (period - 1) + tr) / period
        out.append(cur)
    return out


def mfi_series(bars, period=14):
    out = [50.0] * len(bars)
    flows = []
    for i, (o, h, l, c, v) in enumerate(bars):
        tp = (h + l + c) / 3
        ptp = sum(bars[i - 1][:4][1:]) / 3 if i else tp
        flows.append((tp * v if tp > ptp else 0.0, tp * v if tp < ptp else 0.0))
    for i in range(period, len(bars)):
        pos = sum(f[0] for f in flows[i - period + 1:i + 1])
        neg = sum(f[1] for f in flows[i - period + 1:i + 1])
        out[i] = 100.0 if neg == 0 else 100 - 100 / (1 + pos / neg)
    return out


def run(bars, band=BAND, squeeze_bars=SQUEEZE_BARS, mfi_floor=MFI_FLOOR):
    closes = [b[3] for b in bars]
    ema = ema_series(closes, band)
    atr10, atr14 = atr_series(bars, 10), atr_series(bars, 14)
    mfi = mfi_series(bars)
    balance, pos, trades = START, None, []
    armed, squeeze_run, cooldown_until, peak, max_dd = False, 0, -1, START, 0.0
    equity = START
    for i, (o, h, l, c, v) in enumerate(bars):
        if i >= band:
            window = closes[i - band + 1:i + 1]
            mid = statistics.fmean(window)
            sd = statistics.pstdev(window)
            bb_up, bb_lo = mid + 2 * sd, mid - 2 * sd
            kc_up, kc_lo = ema[i] + 1.5 * atr10[i], ema[i] - 1.5 * atr10[i]
            squeeze_run = squeeze_run + 1 if (bb_up < kc_up and bb_lo > kc_lo) else 0
            if squeeze_run >= squeeze_bars:
                armed = True
            if c < bb_lo:
                armed = False
        else:
            bb_up = float("inf")
        if pos is None:
            prev_bb_up = bb_up
            if (armed and i >= max(band, 30) and c > bb_up and closes[i - 1] <= prev_bb_up
                    and mfi[i] > mfi_floor and c > ema[i] and i > cooldown_until):
                notional = balance * SIZE_PCT
                qty = notional / c
                balance -= notional * (1 + FEE)
                range_low = min(b[2] for b in bars[i - 30:i])  # prior 30, excl. current
                stop = range_low - 0.5 * atr14[i]
                risk = c - stop
                pos = dict(entry=c, qty=qty, stop=stop, target=c + 2 * risk,
                           risk=risk, bar=i, armed_be=False)
                armed = False
        else:
            exit_px, why = None, None
            if l <= pos["stop"]:
                exit_px, why = pos["stop"], "stop"
            elif h >= pos["target"]:
                exit_px, why = pos["target"], "target"
            elif i - pos["bar"] >= TIME_STOP:
                exit_px, why = c, "time"
            if exit_px is None and h >= pos["entry"] + pos["risk"]:
                pos["stop"] = max(pos["stop"], pos["entry"])  # breakeven after 1R
            if exit_px is not None:
                proceeds = pos["qty"] * exit_px * (1 - FEE)
                pnl = proceeds - pos["qty"] * pos["entry"] * (1 + FEE)
                balance += proceeds
                trades.append(dict(entry_bar=pos["bar"], exit_bar=i, why=why,
                                   pnl=round(pnl, 2)))
                if pnl < 0:
                    cooldown_until = i + COOLDOWN
                pos = None
        equity = balance + (pos["qty"] * c if pos else 0.0)
        peak = max(peak, equity)
        max_dd = max(max_dd, peak - equity)
    wins = [t for t in trades if t["pnl"] > 0]
    gross_w = sum(t["pnl"] for t in wins)
    gross_l = -sum(t["pnl"] for t in trades if t["pnl"] <= 0)
    return dict(
        bars=len(bars), trades=len(trades), wins=len(wins),
        win_rate_pct=round(100 * len(wins) / len(trades), 1) if trades else None,
        final_equity=round(equity, 2),
        pnl_pct=round(100 * (equity / START - 1), 3),
        profit_factor=round(gross_w / gross_l, 3) if gross_l else None,
        max_drawdown=round(max_dd, 2),
        exits={w: sum(1 for t in trades if t["why"] == w)
               for w in ("stop", "target", "time")},
        open_at_end=pos is not None,
    )


if __name__ == "__main__":
    bars = gen_bars()
    result = {"seed": SEED, "base": run(bars), "variants": {}}
    for name, kw in [("band15", dict(band=15)), ("band25", dict(band=25)),
                     ("squeeze3", dict(squeeze_bars=3)),
                     ("squeeze10", dict(squeeze_bars=10)),
                     ("mfi50", dict(mfi_floor=50.0)),
                     ("mfi60", dict(mfi_floor=60.0))]:
        r = run(bars, **kw)
        result["variants"][name] = {k: r[k] for k in
                                    ("trades", "win_rate_pct", "pnl_pct",
                                     "profit_factor", "max_drawdown")}
    print(json.dumps(result, indent=2))
