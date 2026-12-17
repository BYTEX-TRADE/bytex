"""Download Binance spot klines from data.binance.vision, verify each monthly
archive against the published SHA-256, and write one CSV per symbol/interval
with millisecond timestamps (Binance switched spot archives to microseconds
from 2025-01-01; both are normalised here)."""
import argparse, hashlib, io, sys, urllib.request, zipfile, csv, pathlib, json

BASE = "https://data.binance.vision/data/spot/monthly/klines"

def months(start, end):
    y, m = map(int, start.split("-")); ey, em = map(int, end.split("-"))
    while (y, m) <= (ey, em):
        yield f"{y:04d}-{m:02d}"
        m += 1
        if m == 13: y, m = y + 1, 1

def get(url):
    with urllib.request.urlopen(url, timeout=60) as r:
        return r.read()

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--symbol", required=True); ap.add_argument("--interval", default="4h")
    ap.add_argument("--start", required=True); ap.add_argument("--end", required=True)
    ap.add_argument("--out", default="data")
    a = ap.parse_args()
    out = pathlib.Path(a.out); out.mkdir(parents=True, exist_ok=True)
    rows, manifest = {}, []
    for ym in months(a.start, a.end):
        name = f"{a.symbol}-{a.interval}-{ym}.zip"
        url = f"{BASE}/{a.symbol}/{a.interval}/{name}"
        blob = get(url)
        want = get(url + ".CHECKSUM").decode().split()[0]
        got = hashlib.sha256(blob).hexdigest()
        if got != want:
            sys.exit(f"checksum mismatch {name}: {got} != {want}")
        manifest.append({"file": name, "sha256": got})
        with zipfile.ZipFile(io.BytesIO(blob)) as z:
            for line in z.read(z.namelist()[0]).decode().splitlines():
                f = line.split(",")
                if not f[0].isdigit():
                    continue
                ts = int(f[0])
                if ts > 10**14:  # microseconds
                    ts //= 1000
                rows[ts] = (ts, f[1], f[2], f[3], f[4], f[5])
    path = out / f"{a.symbol}-{a.interval}.csv"
    with open(path, "w", newline="") as fh:
        w = csv.writer(fh); w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        for ts in sorted(rows): w.writerow(rows[ts])
    digest = hashlib.sha256(path.read_bytes()).hexdigest()
    (out / f"{a.symbol}-{a.interval}.manifest.json").write_text(json.dumps(
        {"source": BASE, "symbol": a.symbol, "interval": a.interval, "start": a.start, "end": a.end,
         "rows": len(rows), "csv_sha256": digest, "archives": manifest}, indent=1))
    print(path, len(rows), digest)

if __name__ == "__main__":
    main()
