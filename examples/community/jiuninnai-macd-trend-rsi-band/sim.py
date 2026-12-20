#!/usr/bin/env python3
"""Independent reference check for jiuninnai-macd-trend-rsi-band.

Deterministic synthetic hourly bars (seed fixed, regime blocks). This proves
the rules execute and shows regime behaviour; it is NOT the engine result.json
and not a claim about live BTCUSDT. Rules mirror strategy.json:
entry = MACD(12,26,9) line crosses above signal AND close > EMA(100)
AND 50 <= RSI(14) <= 60; stop = entry - 2.5*ATR(14); target = entry + 5*ATR
(2R); breakeven trail after +1R; time stop 168 bars; risk 1% capped at 25%
notional; 0.1% fee each side; stop checked before target inside a bar.
"""
import json, math, random, statistics

SEED, N, START = 20261221, 20000, 100000.0
FEE = 0.001

def gen_bars():
    rng = random.Random(SEED)
    price, bars = 60000.0, []
    regimes = [(0.0006, 0.004), (0.0, 0.003), (-0.0006, 0.005), (0.0003, 0.008), (0.0, 0.002)]
    for i in range(N):
        drift, vol = regimes[(i // 2000) % len(regimes)]
        o = price
        c = o * math.exp(rng.gauss(drift, vol))
        h = max(o, c) * (1 + abs(rng.gauss(0, vol / 2)))
        l = min(o, c) * (1 - abs(rng.gauss(0, vol / 2)))
        bars.append((o, h, l, c)); price = c
    return bars

def ema_series(vals, period):
    k = 2 / (period + 1); out = [vals[0]]
    for v in vals[1:]: out.append(out[-1] + k * (v - out[-1]))
    return out

def rsi_series(closes, period=14):
    out = [50.0] * len(closes); gains = losses = 0.0
    for i in range(1, len(closes)):
        d = closes[i] - closes[i - 1]
        g, l = max(d, 0), max(-d, 0)
        if i <= period:
            gains += g / period; losses += l / period
        else:
            gains = (gains * (period - 1) + g) / period
            losses = (losses * (period - 1) + l) / period
        out[i] = 100.0 if losses == 0 else 100 - 100 / (1 + gains / losses)
    return out

def atr_series(bars, period=14):
    out = [0.0] * len(bars); trs = []
    for i, (o, h, l, c) in enumerate(bars):
        pc = bars[i - 1][3] if i else c
        trs.append(max(h - l, abs(h - pc), abs(l - pc)))
        out[i] = sum(trs[max(0, i - period + 1):i + 1]) / min(i + 1, period)
    return out

def run():
    bars = gen_bars(); closes = [b[3] for b in bars]
    ema100 = ema_series(closes, 100)
    macd = [a - b for a, b in zip(ema_series(closes, 12), ema_series(closes, 26))]
    signal = ema_series(macd, 9); rsi = rsi_series(closes); atr = atr_series(bars)
    cash, peak, max_dd, fees = START, START, 0.0, 0.0
    trades, pos = [], None
    for i in range(120, N):
        o, h, l, c = bars[i]
        if pos:
            stop, target, entry, qty, opened, be = pos
            if not be and h >= entry + (entry - stop):
                stop, be = entry, True; pos = (stop, target, entry, qty, opened, be)
            exit_px = None
            if l <= stop: exit_px = stop
            elif h >= target: exit_px = target
            elif i - opened >= 168: exit_px = c
            if exit_px is not None:
                proceeds = qty * exit_px; fee = proceeds * FEE
                cash += proceeds - fee; fees += fee
                trades.append(proceeds - fee - qty * entry - qty * entry * FEE)
                pos = None
        if pos is None:
            cross = macd[i - 1] <= signal[i - 1] and macd[i] > signal[i]
            if cross and c > ema100[i] and 50 <= rsi[i] <= 60 and atr[i] > 0:
                stop_dist = 2.5 * atr[i]
                qty = min(0.01 * cash / stop_dist, 0.25 * cash / c)
                cost = qty * c; fee = cost * FEE
                if cost + fee <= cash:
                    cash -= cost + fee; fees += fee
                    pos = (c - stop_dist, c + 2 * stop_dist, c, qty, i, False)
        equity = cash + (pos[3] * c if pos else 0)
        peak = max(peak, equity); max_dd = max(max_dd, peak - equity)
    wins = [t for t in trades if t > 0]; losses = [t for t in trades if t <= 0]
    result = {
        "kind": "python-reference-check (synthetic data, NOT engine result.json)",
        "seed": SEED, "bars": N, "timeframe": "1h synthetic",
        "start_usdt": START, "end_cash_usdt": round(cash, 2),
        "pnl_usdt": round(cash - START, 2),
        "closed_positions": len(trades), "wins": len(wins),
        "win_rate_pct": round(100 * len(wins) / len(trades), 1) if trades else None,
        "fees_usdt": round(fees, 2), "max_drawdown_usdt": round(max_dd, 2),
        "profit_factor": round(sum(wins) / -sum(losses), 3) if losses and sum(losses) else None,
        "open_position_at_end": pos is not None,
    }
    print(json.dumps(result, indent=2))
    with open("result-reference.json", "w") as f: json.dump(result, f, indent=2)

if __name__ == "__main__":
    run()
