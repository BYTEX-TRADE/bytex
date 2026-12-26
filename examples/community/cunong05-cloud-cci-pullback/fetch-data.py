import json, urllib.request, csv, sys
# OKX public history candles, BTC-USDT 1H, 2024-01-01 to 2026-01-01 UTC. No API key.
start=1704067200000; end=1767225600000
rows={}
after=end
while after>start:
    url=f"https://www.okx.com/api/v5/market/history-candles?instId=BTC-USDT&bar=1H&after={after}&limit=300"
    req=urllib.request.Request(url,headers={"User-Agent":"bytex-hackathon-research"})
    data=json.load(urllib.request.urlopen(req,timeout=30))["data"]
    if not data: break
    for r in data:
        ts=int(r[0])
        if start<=ts<end: rows[ts]=[ts,r[1],r[2],r[3],r[4],r[5]]
    after=int(data[-1][0])
    print(len(rows), file=sys.stderr)
with open(sys.argv[1],"w",newline="") as f:
    w=csv.writer(f); w.writerow(["timestamp","open","high","low","close","volume"])
    for k in sorted(rows): w.writerow(rows[k])
print(len(rows))
