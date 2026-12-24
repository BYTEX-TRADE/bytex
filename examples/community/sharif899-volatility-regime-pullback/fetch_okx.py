import urllib.request, json, time, csv, hashlib, os
# OKX public history candles, BTC-USDT 1H, 2024-01-01 to 2026-12-24 UTC
start=1704067200000; end=1798070400000  # 2026-12-24 00:00 UTC, exclusive end
rows={}
after=end
for i in range(400):
    url=f"https://www.okx.com/api/v5/market/history-candles?instId=BTC-USDT&bar=1H&after={after}&limit=100"
    req=urllib.request.Request(url, headers={"User-Agent":"Mozilla/5.0"})
    with urllib.request.urlopen(req, timeout=30) as r:
        d=json.load(r)
    if d.get("code")!="0": print("ERR",d); break
    data=d["data"]
    if not data: break
    for c in data:
        ts=int(c[0])
        if start<=ts<end: rows[ts]=c
    oldest=min(int(c[0]) for c in data)
    print(i, len(rows), oldest)
    if oldest<=start: break
    after=oldest
    time.sleep(0.12)
out=os.path.join(os.path.dirname(os.path.abspath(__file__)), "okx_btcusdt_1h.csv")
with open(out,"w",newline="") as f:
    w=csv.writer(f); w.writerow(["timestamp","open","high","low","close","volume"])
    for ts in sorted(rows):
        c=rows[ts]; w.writerow([ts,c[1],c[2],c[3],c[4],c[5]])
h=hashlib.sha256(open(out,"rb").read()).hexdigest()
print("rows",len(rows),"sha256",h,"first",min(rows),"last",max(rows))
