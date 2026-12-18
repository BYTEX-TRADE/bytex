#!/usr/bin/env python3
"""Independent Python mirror of strategy.json on SYNTHETIC seeded data.

This is NOT a Bytex engine result and must never be submitted as result.json.
It exists so the logic can be checked before the engine run: same entry
conditions, same stop/target/breakeven/time-stop rules, long only, paper only.
Data: regime-switching geometric random walk, seed 42, 17520 hourly bars
(2 years), start price 60000. Fees 0.1% per side. Entry at next bar open.
Intrabar stop is checked before target (conservative). Breakeven trail after
1R applies from the next bar. Position size 25% of balance.
"""
import json, math, random, statistics

SEED, BARS, START = 42, 17520, 60000.0
FEE = 0.001

def gen():
    rng = random.Random(SEED)
    price, bars, regime, left = START, [], 0.0, 0
    for i in range(BARS):
        if left <= 0:
            regime = rng.choice([-0.0006, -0.0002, 0.0, 0.0003, 0.0007, 0.0011])
            left = rng.randint(120, 720)
        left -= 1
        vol = 0.004 + 0.003 * abs(math.sin(i / 900.0))
        o = price
        c = o * math.exp(regime + rng.gauss(0, vol))
        h = max(o, c) * math.exp(abs(rng.gauss(0, vol / 2)))
        l = min(o, c) * math.exp(-abs(rng.gauss(0, vol / 2)))
        bars.append((o, h, l, c))
        price = c
    return bars

def wma(vals, n):
    w = list(range(1, n + 1)); s = sum(w)
    return [None] * (n - 1) + [sum(v * wi for v, wi in zip(vals[i - n + 1:i + 1], w)) / s
                                for i in range(n - 1, len(vals))]

def hma(closes, n):
    half, root = max(1, n // 2), max(1, round(math.sqrt(n)))
    a, b = wma(closes, half), wma(closes, n)
    raw = [None if x is None or y is None else 2 * x - y for x, y in zip(a, b)]
    out = [None] * len(closes)
    vals = [v for v in raw if v is not None]
    sm = wma(vals, root)
    j = 0
    for i, v in enumerate(raw):
        if v is not None:
            out[i] = sm[j]; j += 1
    return out

def run(bars, aroon_n=25, aroon_floor=50.0, hma_n=50, cci_cap=100.0,
        atr_mult=2.0, size_pct=25.0, target_r=2.0, time_stop=72):
    closes = [b[3] for b in bars]; highs = [b[1] for b in bars]; lows = [b[2] for b in bars]
    h = hma(closes, hma_n)
    # ATR(14) Wilder
    atr = [None] * len(bars); trs = []
    for i in range(len(bars)):
        tr = highs[i] - lows[i] if i == 0 else max(highs[i] - lows[i],
             abs(highs[i] - closes[i - 1]), abs(lows[i] - closes[i - 1]))
        trs.append(tr)
        if i == 13: atr[i] = sum(trs) / 14
        elif i > 13: atr[i] = (atr[i - 1] * 13 + tr) / 14
    bal, peak, maxdd, fees, trades = 100000.0, 100000.0, 0.0, 0.0, []
    pos = None
    for i in range(len(bars) - 1):
        o, hi, lo, c = bars[i]
        if pos:
            pos['held'] += 1
            exit_px = None
            if lo <= pos['stop']: exit_px = pos['stop']
            elif hi >= pos['target']: exit_px = pos['target']
            elif pos['held'] >= time_stop: exit_px = c
            if exit_px is None and hi >= pos['entry'] + pos['risk']:
                pos['stop'] = max(pos['stop'], pos['entry'])  # breakeven, next bar on
            if exit_px is not None:
                gross = pos['qty'] * (exit_px - pos['entry'])
                fee = pos['qty'] * exit_px * FEE
                bal += gross - fee; fees += fee
                trades.append(gross - pos['entry_fee'] - fee)
                pos = None
            peak = max(peak, bal); maxdd = max(maxdd, peak - bal)
            continue
        if i < max(aroon_n, hma_n + 6, 20) or h[i] is None or h[i - 5] is None or atr[i] is None:
            continue
        window_h, window_l = highs[i - aroon_n + 1:i + 1], lows[i - aroon_n + 1:i + 1]
        since_high = aroon_n - 1 - window_h.index(max(window_h))
        since_low = aroon_n - 1 - window_l.index(min(window_l))
        aroon_osc = ((aroon_n - since_high) - (aroon_n - since_low)) / aroon_n * 100
        tp = [(highs[j] + lows[j] + closes[j]) / 3 for j in range(i - 19, i + 1)]
        mean_tp = statistics.mean(tp)
        mad = statistics.mean(abs(x - mean_tp) for x in tp)
        cci = 0.0 if mad == 0 else (tp[-1] - mean_tp) / (0.015 * mad)
        slope_pct = (h[i] - h[i - 5]) / h[i - 5] * 100
        if aroon_osc > aroon_floor and c > h[i] and slope_pct > 0 and cci < cci_cap:
            entry = bars[i + 1][0]
            notional = bal * size_pct / 100.0
            qty = notional / entry
            entry_fee = notional * FEE
            bal -= entry_fee; fees += entry_fee
            risk = atr_mult * atr[i]
            pos = {'entry': entry, 'qty': qty, 'stop': entry - risk,
                   'target': entry + target_r * risk, 'risk': risk,
                   'held': 0, 'entry_fee': entry_fee}
    wins = [t for t in trades if t > 0]; losses = [t for t in trades if t <= 0]
    return {
        'data': 'SYNTHETIC seeded regime-switching random walk, NOT market data, NOT a Bytex engine result',
        'seed': SEED, 'bars': BARS, 'timeframe': '1h synthetic', 'start_price': START,
        'starting_balance_usdt': 100000.0, 'ending_balance_usdt': round(bal, 2),
        'pnl_usdt': round(bal - 100000.0, 2), 'pnl_pct': round((bal / 100000.0 - 1) * 100, 2),
        'closed_positions': len(trades), 'winners': len(wins), 'losers': len(losses),
        'win_rate_pct': round(100 * len(wins) / len(trades), 1) if trades else None,
        'fees_usdt': round(fees, 2), 'max_drawdown_usdt': round(maxdd, 2),
        'profit_factor': round(sum(wins) / abs(sum(losses)), 2) if losses and sum(losses) else None,
        'params': {'aroonPeriod': aroon_n, 'aroonFloor': aroon_floor, 'hmaPeriod': hma_n,
                   'cciCap': cci_cap, 'atrMult': atr_mult, 'sizePct': size_pct,
                   'targetR': target_r, 'timeStopBars': time_stop, 'feePerSide': FEE},
    }

if __name__ == '__main__':
    bars = gen()
    base = run(bars)
    neighbours = {}
    for label, kw in [('aroonFloor40', {'aroon_floor': 40}), ('aroonFloor60', {'aroon_floor': 60}),
                      ('hma40', {'hma_n': 40}), ('hma60', {'hma_n': 60}),
                      ('cciCap80', {'cci_cap': 80}), ('cciCap120', {'cci_cap': 120}),
                      ('atrMult1.5', {'atr_mult': 1.5}), ('atrMult2.5', {'atr_mult': 2.5})]:
        r = run(bars, **kw)
        neighbours[label] = {'pnl_usdt': r['pnl_usdt'], 'closed_positions': r['closed_positions'],
                             'max_drawdown_usdt': r['max_drawdown_usdt']}
    print(json.dumps({'base': base, 'parameter_neighbours': neighbours}, indent=2))
