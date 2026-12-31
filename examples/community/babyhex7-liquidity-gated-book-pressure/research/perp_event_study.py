#!/usr/bin/env python3
"""Event study on the raw perpetual files of 2024 and 2025, run to decide whether a revised version was worth building.

    python3 examples/community/babyhex7-liquidity-gated-book-pressure/research/perp_event_study.py \
        ./data-lgbp/raw-perp/*_2024-*.csv.gz ./data-lgbp/raw-perp/*_2025-*.csv.gz

For breakouts of the 30, 60 and 240-minute range (checked every 5 s, at most one per side every 15 minutes), prints
the signed mid return (+ = the breakout followed through) after 30 min to 4 h, split by year, by pressure (60-update
EMA of 25-level imbalance, signed by the breakout's direction) and by whether the side run into was at least half its
trailing one-hour median. Plain floats: a measurement, not money.
"""
import gzip, sys, statistics as st, collections

def load(f):
    rows = []; last = None; lb = None
    with gzip.open(f, 'rt') as fh:
        next(fh)
        for line in fh:
            p = line.split(',', 104)
            b = int(p[2]) // 1_000_000
            if lb is not None and b != lb:
                rows.append(last)
            last = p; lb = b
    rows.append(last)
    out = []
    for p in rows:
        a1 = float(p[4]); b1 = float(p[6])
        an = sum(float(p[4 + 4 * i]) * float(p[5 + 4 * i]) for i in range(25) if p[4 + 4 * i])
        bn = sum(float(p[6 + 4 * i]) * float(p[7 + 4 * i]) for i in range(25) if p[6 + 4 * i])
        out.append(((a1 + b1) / 2, an, bn, (bn - an) / (bn + an)))
    return out

H = (1800, 3600, 7200, 14400)
res = collections.defaultdict(list)
for f in sys.argv[1:]:
    year = f.split('_')[-2][:4]
    d = load(f); n = len(d); mid = [x[0] for x in d]
    ema = 0; a = 2 / 61; E = []
    for x in d:
        ema += a * (x[3] - ema); E.append(ema)
    for N in (1800, 3600, 14400):
        last_up = last_dn = -10**9
        for i in range(max(N, 3600), n - 14400, 5):
            hi = max(mid[i - N:i:5]); lo = min(mid[i - N:i:5])
            for dirn in (1, -1):
                broke = mid[i] > hi if dirn > 0 else mid[i] < lo
                if not broke:
                    continue
                if dirn > 0:
                    if i - last_up < 900: continue
                    last_up = i
                else:
                    if i - last_dn < 900: continue
                    last_dn = i
                pr = dirn * E[i]
                pb = 'p>0.3' if pr > 0.3 else 'p0.1-0.3' if pr > 0.1 else 'p<0.1'
                side = d[i][1] if dirn > 0 else d[i][2]
                med = st.median((d[j][1] if dirn > 0 else d[j][2]) for j in range(i - 3600, i, 60))
                dep = 'deep' if side >= 0.5 * med else 'thin'
                for h in H:
                    res[(year, N, pb, dep, h)].append(dirn * (mid[i + h] / mid[i] - 1) * 1e4)
    print(f, file=sys.stderr, flush=True)

for k in sorted(res):
    v = res[k]
    if len(v) < 20:
        continue
    print(f"{k[0]} range={k[1]//60:4}m {k[2]:9} {k[3]:4} H={k[4]//60:4}m n={len(v):4} mean={st.fmean(v):7.2f} median={st.median(v):7.2f} hit={sum(x>0 for x in v)/len(v):.2f}")
