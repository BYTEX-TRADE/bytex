import json, urllib.request, csv, sys
# OKX public history-candles, BTC-USDT 4H, confirmed candles only
rows={}; after=None
START=1704067200000  # 2024-01-01T00:00Z
while True:
    url="https://www.okx.com/api/v5/market/history-candles?instId=BTC-USDT&bar=4H&limit=100"+(f"&after={after}" if after else "")
    req=urllib.request.Request(url,headers={"User-Agent":"bytex-community-backtest"})
    d=json.load(urllib.request.urlopen(req,timeout=30))
    data=d.get("data",[])
    if not data: break
    for r in data:
        ts=int(r[0])
        if r[8]=="1" and ts>=START: rows[ts]=r
    after=data[-1][0]
    if int(after)<START: break
out=sorted(rows.values(),key=lambda r:int(r[0]))
with open(sys.argv[1],"w",newline="") as f:
    w=csv.writer(f); w.writerow(["timestamp","open","high","low","close","volume"])
    for r in out: w.writerow([r[0],r[1],r[2],r[3],r[4],r[5]])
print(len(out), out[0][0], out[-1][0])
