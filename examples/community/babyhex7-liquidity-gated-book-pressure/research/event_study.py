#!/usr/bin/env python3
"""Event study on the raw spot files, run before any strategy code was written (in-sample days only).

    python3 examples/community/babyhex7-liquidity-gated-book-pressure/research/event_study.py \
        ./data-lgbp/raw/binance_book_snapshot_25_2024-*_BTCUSDT.csv.gz

For every first second of a break above the 15-minute high (checked every 5 s, after the first hour, with an hour
left), it splits the breakout by whether the visible ask notional was thin (< 0.5 x its trailing one-hour median)
and whether the 30-second EMA of 25-level imbalance was bid-heavy (> 0.2), and prints the mid return after
5, 15, 30 and 60 minutes. Plain floats: this is a measurement, not money.
"""
import gzip, sys, statistics as st
def load(f):
    rows=[]; last=None; lb=None
    with gzip.open(f,'rt') as fh:
        next(fh)
        for line in fh:
            p=line.split(',',104)
            b=int(p[2])//1_000_000
            if lb is not None and b!=lb: rows.append(last)
            last=p; lb=b
    rows.append(last)
    out=[]
    for p in rows:
        a1=float(p[4]); b1=float(p[6]); mid=(a1+b1)/2
        an=sum(float(p[4+4*i])*float(p[5+4*i]) for i in range(25) if p[4+4*i])
        bn=sum(float(p[6+4*i])*float(p[7+4*i]) for i in range(25) if p[6+4*i])
        out.append((mid,an,bn,(bn-an)/(bn+an)))
    return out
res={}
for f in sys.argv[1:]:
    d=load(f); n=len(d); mid=[x[0] for x in d]
    # smoothed imbalance EMA 30s, rolling ask notional percentile proxy: ratio to trailing 1h median (sampled every 60s)
    ema=0; a=2/31; E=[]
    for x in d: ema+=a*(x[3]-ema); E.append(ema)
    for i in range(3600, n-3600, 1):
        if i%5: continue
        hi=max(mid[i-900:i]); 
        if mid[i] <= hi: continue
        if mid[i-1] > hi: continue  # first second of breakout only
        med=st.median(x[1] for x in d[i-3600:i:60])
        thin = d[i][1] < 0.5*med
        bidheavy = E[i] > 0.2
        key=(thin,bidheavy)
        for H in (300,900,1800,3600):
            r=(mid[i+H]/mid[i]-1)*1e4
            res.setdefault((key,H),[]).append(r)
    print(f, n, file=sys.stderr)
for (key,H),v in sorted(res.items()):
    print(f"thin={key[0]!s:5} bidheavy={key[1]!s:5} H={H:5} n={len(v):4} mean={st.fmean(v):7.2f}bps median={st.median(v):7.2f} hit={sum(x>0 for x in v)/len(v):.2f}")
