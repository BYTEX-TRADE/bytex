"""Fetch OKX BTC-USDT 1H history candles (public, no key) and write the CSV in this folder.
Pages history-candles backwards from the fixed end timestamp so the window is reproducible.
Usage: python3 fetch_data.py [output.csv]
"""
import csv, hashlib, json, sys, time, urllib.request

END_MS = 1797948000000  # last confirmed bar in the shipped dataset
BARS = 2999

def main():
    out = sys.argv[1] if len(sys.argv) > 1 else "okx_btcusdt_1h.csv"
    rows = {}
    after = END_MS + 3600000
    while len(rows) < BARS:
        url = f"https://www.okx.com/api/v5/market/history-candles?instId=BTC-USDT&bar=1H&limit=100&after={after}"
        req = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0"})
        data = json.load(urllib.request.urlopen(req, timeout=30))["data"]
        if not data:
            break
        for r in data:
            if int(r[0]) <= END_MS and r[8] == "1":
                rows[int(r[0])] = r
        after = data[-1][0]
        time.sleep(0.2)
    keys = sorted(rows)[-BARS:]
    with open(out, "w", newline="") as f:
        w = csv.writer(f)
        w.writerow(["ts_ms", "open", "high", "low", "close", "volume_btc", "volume_usdt", "confirm"])
        for k in keys:
            r = rows[k]
            w.writerow([r[0], r[1], r[2], r[3], r[4], r[5], r[7], r[8]])
    print(len(keys), keys[0], keys[-1])
    print(hashlib.sha256(open(out, "rb").read()).hexdigest())

if __name__ == "__main__":
    main()
