import random, csv, math
from datetime import datetime, timedelta, timezone
rng = random.Random(20261222)
start = datetime(2025,1,1,tzinfo=timezone.utc)
price = 50000.0
rows=[]
for i in range(20000):
    regime = (i//2000) % 4
    drift = [0.00012, -0.00008, 0.00004, 0.0][regime]
    vol = 0.0018
    o = price
    steps = [rng.gauss(drift/4, vol/2) for _ in range(4)]
    path=[o]
    for s in steps: path.append(path[-1]*math.exp(s))
    c=path[-1]; h=max(path)* (1+abs(rng.gauss(0,0.0004))); l=min(path)*(1-abs(rng.gauss(0,0.0004)))
    v=round(rng.uniform(10,200),3)
    ts=start+timedelta(minutes=15*i)
    rows.append([ts.strftime('%Y-%m-%dT%H:%M:%SZ'), f"{o:.2f}", f"{h:.2f}", f"{l:.2f}", f"{c:.2f}", v])
    price=c
with open('btcusdt-15m.csv','w',newline='') as f:
    w=csv.writer(f); w.writerow(['timestamp','open','high','low','close','volume']); w.writerows(rows)
print(rows[0], rows[-1])
