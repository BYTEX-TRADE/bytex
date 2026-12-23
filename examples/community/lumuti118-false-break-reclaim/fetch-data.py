import json, urllib.request, csv, hashlib, datetime
# Gate spot candlesticks: [ts, quote_volume, close, high, low, open, base_volume, closed]
start=int(datetime.datetime(2025,1,1,tzinfo=datetime.timezone.utc).timestamp())
end=int(datetime.datetime(2026,12,16,tzinfo=datetime.timezone.utc).timestamp())
rows={}
t=start
while t<end:
    chunk_end=min(t+30*24*3600, end)
    url=f"https://api.gateio.ws/api/v4/spot/candlesticks?currency_pair=BTC_USDT&interval=4h&from={t}&to={chunk_end}"
    with urllib.request.urlopen(url,timeout=30) as r:
        data=json.load(r)
    print(t, chunk_end, len(data))
    for c in data:
        ts=int(c[0])
        if start<=ts<end and str(c[7]).lower()=="true":
            rows[ts]=c
    t=chunk_end
out="btcusdt-4h-gate.csv"
with open(out,"w",newline="") as f:
    w=csv.writer(f); w.writerow(["timestamp","open","high","low","close","volume"])
    for ts in sorted(rows):
        c=rows[ts]
        w.writerow([ts*1000,c[5],c[3],c[4],c[2],c[6]])
print("bars",len(rows),"first",min(rows),"last",max(rows))
print("sha256",hashlib.sha256(open(out,'rb').read()).hexdigest())
