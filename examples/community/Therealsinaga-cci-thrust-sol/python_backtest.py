#!/usr/bin/env python3
"""Independent Python mirror of strategy.json (NOT the Bytex engine).

Purpose: sanity-check the idea on public data before the engine run.
Rules mirrored: long only, SOLUSDT 4h; enter at next bar open when, at the
previous close, CCI(20) crossed up through +100, close > EMA(100) and
ADX(14) > 20. Size 25% of balance. Stop entry - 2*ATR(14), target 2.5R,
stop to breakeven after +1R (applies from the next bar), 42-bar time stop,
6-bar cooldown after a losing close. Fee 0.1% per side. If stop and target
are both touched in one bar, the stop is assumed first (pessimistic).

Data: Binance Vision public monthly spot klines (see README for URLs and
data-checksums.txt). Usage:
  python3 python_backtest.py SOLUSDT-4h.json [more-symbols...]
Input JSON: list of [openTimeMs, open, high, low, close, volume].
"""
import json, sys, datetime

def ema(vals, p):
    k = 2 / (p + 1); out = []; s = None
    for v in vals:
        s = v if s is None else v * k + s * (1 - k); out.append(s)
    return out

def atr(rows, p=14):
    out = []; s = None
    for i, r in enumerate(rows):
        tr = r[2] - r[3] if i == 0 else max(r[2] - r[3], abs(r[2] - rows[i-1][4]), abs(r[3] - rows[i-1][4]))
        s = tr if s is None else (s * (p - 1) + tr) / p; out.append(s)
    return out

def cci(rows, p=20):
    tp = [(r[2] + r[3] + r[4]) / 3 for r in rows]; out = [None] * len(rows)
    for i in range(p - 1, len(rows)):
        w = tp[i-p+1:i+1]; m = sum(w) / p; md = sum(abs(x - m) for x in w) / p
        out[i] = (tp[i] - m) / (0.015 * md) if md else 0.0
    return out

def adx(rows, p=14):
    n = len(rows); tr = [0]*n; pdm = [0]*n; mdm = [0]*n
    for i in range(1, n):
        tr[i] = max(rows[i][2]-rows[i][3], abs(rows[i][2]-rows[i-1][4]), abs(rows[i][3]-rows[i-1][4]))
        up = rows[i][2] - rows[i-1][2]; dn = rows[i-1][3] - rows[i][3]
        pdm[i] = up if up > dn and up > 0 else 0
        mdm[i] = dn if dn > up and dn > 0 else 0
    def wilder(x):
        out = [0]*n; s = sum(x[1:p+1]); out[p] = s
        for i in range(p+1, n):
            s = s - s/p + x[i]; out[i] = s
        return out
    st, sp, sm = wilder(tr), wilder(pdm), wilder(mdm); dx = [0]*n
    for i in range(n):
        if st[i]:
            pdi = 100*sp[i]/st[i]; mdi = 100*sm[i]/st[i]
            dx[i] = 100*abs(pdi-mdi)/(pdi+mdi) if pdi+mdi else 0
    out = [0]*n; s = sum(dx[p:2*p])/p; out[2*p-1] = s
    for i in range(2*p, n):
        s = (s*(p-1) + dx[i])/p; out[i] = s
    return out

def run(rows, cci_p=20, cci_th=100, ema_p=100, adx_min=20, atr_mult=2.0,
        target_r=2.5, timestop=42, cooldown=6, fee=0.001, frac=0.25, start=100000.0):
    closes = [r[4] for r in rows]; E = ema(closes, ema_p); A = atr(rows)
    C = cci(rows, cci_p); AD = adx(rows)
    bal = start; pos = None; trades = []; equity = []; cool = -1; fees = 0.0
    for i, r in enumerate(rows):
        t, o, h, l, c, v = r
        if pos and i > pos['i']:
            ep = why = None
            if l <= pos['stop']: ep, why = pos['stop'], 'stop'
            elif h >= pos['target']: ep, why = pos['target'], 'target'
            elif i - pos['i'] >= timestop: ep, why = c, 'time'
            if ep is not None:
                f = fee * pos['qty'] * (pos['entry'] + ep); fees += f
                pnl = pos['qty'] * (ep - pos['entry']) - f; bal += pnl
                trades.append({'entryTime': rows[pos['i']][0], 'exitTime': t, 'why': why, 'pnl': round(pnl, 2)})
                if pnl < 0: cool = i + cooldown
                pos = None
            elif h >= pos['entry'] + pos['risk'] and pos['stop'] < pos['entry']:
                pos['stop'] = pos['entry']
        if pos is None and i > 0 and i > cool:
            j = i - 1
            if j > ema_p and C[j] is not None and C[j-1] is not None \
               and C[j-1] <= cci_th < C[j] and closes[j] > E[j] and AD[j] > adx_min:
                risk = atr_mult * A[j]
                pos = {'i': i, 'entry': o, 'qty': frac * bal / o,
                       'stop': o - risk, 'target': o + target_r * risk, 'risk': risk}
        equity.append(bal + (pos['qty'] * (c - pos['entry']) if pos else 0))
    if pos:
        f = fee * pos['qty'] * (pos['entry'] + closes[-1]); fees += f
        pnl = pos['qty'] * (closes[-1] - pos['entry']) - f; bal += pnl
        trades.append({'entryTime': rows[pos['i']][0], 'exitTime': rows[-1][0], 'why': 'end', 'pnl': round(pnl, 2)})
    peak = -1e18; mdd = 0.0
    for e in equity:
        peak = max(peak, e); mdd = max(mdd, peak - e)
    wins = [x for x in trades if x['pnl'] > 0]; losses = [x for x in trades if x['pnl'] <= 0]
    pf = sum(x['pnl'] for x in wins) / abs(sum(x['pnl'] for x in losses)) if losses else None
    by_year = {}
    for x in trades:
        y = datetime.datetime.utcfromtimestamp(x['exitTime']/1000).year
        by_year[y] = round(by_year.get(y, 0) + x['pnl'], 2)
    return {
        'bars': len(rows),
        'periodUtc': [datetime.datetime.utcfromtimestamp(rows[0][0]/1000).isoformat() + 'Z',
                      datetime.datetime.utcfromtimestamp(rows[-1][0]/1000).isoformat() + 'Z'],
        'buyAndHoldPct': round(100 * (closes[-1]/closes[0] - 1), 2),
        'trades': len(trades), 'wins': len(wins), 'losses': len(losses),
        'winRatePct': round(100*len(wins)/len(trades), 1) if trades else 0,
        'startUsdt': start, 'endUsdt': round(bal, 2),
        'pnlUsdt': round(bal-start, 2), 'pnlPct': round(100*(bal-start)/start, 2),
        'feesUsdt': round(fees, 2), 'maxDrawdownUsdt': round(mdd, 2),
        'profitFactor': round(pf, 3) if pf else None,
        'exits': {w: sum(1 for x in trades if x['why'] == w) for w in sorted({x['why'] for x in trades})},
        'pnlByExitYearUsdt': by_year,
    }

if __name__ == '__main__':
    out = {}
    for path in sys.argv[1:]:
        rows = json.load(open(path))
        out[path] = {
            'base': run(rows),
            'neighbours': {
                'cciPeriod14': run(rows, cci_p=14), 'cciPeriod30': run(rows, cci_p=30),
                'cciThreshold80': run(rows, cci_th=80), 'cciThreshold120': run(rows, cci_th=120),
                'ema50': run(rows, ema_p=50), 'ema150': run(rows, ema_p=150),
                'adxMin15': run(rows, adx_min=15), 'adxMin25': run(rows, adx_min=25),
                'atrMult1.5': run(rows, atr_mult=1.5), 'atrMult2.5': run(rows, atr_mult=2.5),
                'target2R': run(rows, target_r=2.0), 'target3R': run(rows, target_r=3.0),
                'timeStop30': run(rows, timestop=30), 'timeStop60': run(rows, timestop=60),
            },
        }
        b = out[path]['base']
        print(path, 'base:', json.dumps(b))
        for k, v in out[path]['neighbours'].items():
            print(' ', k, 'pnlPct', v['pnlPct'], 'trades', v['trades'], 'pf', v['profitFactor'], 'mdd', v['maxDrawdownUsdt'])
    json.dump(out, open('python_result.json', 'w'), indent=2)
    print('wrote python_result.json')
