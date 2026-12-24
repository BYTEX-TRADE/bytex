#!/usr/bin/env python3
import csv, datetime, json, sys, time, urllib.request
INST="BTC-USDT"; BAR="4H"
START=datetime.datetime(2018,1,1,tzinfo=datetime.timezone.utc)
END=datetime.datetime(2026,1,1,tzinfo=datetime.timezone.utc)
start_ms=int(START.timestamp()*1000); end_ms=int(END.timestamp()*1000)
url="https://www.okx.com/api/v5/market/history-candles?instId=%s&bar=%s&limit=100&after="%(INST,BAR)
rows={}; after=end_ms
for n in range(400):
    req=urllib.request.Request(url+str(after),headers={"User-Agent":"Mozilla/5.0 bytex-research"})
    for attempt in range(5):
        try:
            with urllib.request.urlopen(req,timeout=25) as r: d=json.load(r)
            break
        except Exception:
            if attempt==4: raise
            time.sleep(1.5*(attempt+1))
    if d.get("code")!="0": raise SystemExit(d)
    data=d.get("data") or []
    if not data: break
    for c in data:
        ts=int(c[0])
        if start_ms <= ts < end_ms: rows[ts]=c
    oldest=int(data[-1][0])
    print(n,len(data),len(rows),datetime.datetime.fromtimestamp(oldest/1000,datetime.timezone.utc).date(),file=sys.stderr)
    if oldest <= start_ms: break
    after=oldest; time.sleep(0.12)
out=sys.argv[1]
with open(out,"w",newline="") as f:
    w=csv.writer(f); w.writerow(["timestamp","open","high","low","close","volume"])
    for ts in sorted(rows):
        c=rows[ts]; w.writerow([ts,c[1],c[2],c[3],c[4],c[5]])
print("wrote",out,len(rows),file=sys.stderr)
