"""Download OKX BTC/USDT 4-hour candles from the public REST API into a CSV.

No API key is used (market data is public). Rows are oldest-first and written as
timestamp,open,high,low,close,volume with the timestamp in unix milliseconds
(the bar's open time, UTC). The candle still forming at the time of the fetch is
dropped so only closed bars are written.

Usage:  python3 fetch_okx_4h.py > okx_btc_usdt_4h.csv
"""
import csv, json, sys, time, urllib.request

INST = "BTC-USDT"
BAR = "4H"
START_MS = 1609459200000  # 2021-01-01 00:00 UTC
END_MS = 1798243200000    # 2026-12-26 00:00 UTC


def get(url):
    for _ in range(6):
        try:
            request = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0"})
            with urllib.request.urlopen(request, timeout=30) as response:
                payload = json.load(response)
            if payload.get("code") != "0":
                print("retry:", payload.get("code"), payload.get("msg"), file=sys.stderr)
                time.sleep(1.5)
                continue
            return payload
        except Exception as error:  # noqa: BLE001 - retry on any transport error
            print("retry:", error, file=sys.stderr)
            time.sleep(1.5)
    raise SystemExit("OKX did not answer")


def main():
    rows = {}
    cursor = END_MS
    while cursor > START_MS:
        url = (f"https://www.okx.com/api/v5/market/history-candles?instId={INST}"
               f"&bar={BAR}&after={cursor}&limit=100")
        data = get(url)["data"]
        if not data:
            break
        for row in data:
            ts = int(row[0])
            if START_MS <= ts < END_MS:
                rows[ts] = (ts, row[1], row[2], row[3], row[4], row[5])
        cursor = min(int(row[0]) for row in data)
        time.sleep(0.12)

    now_ms = int(time.time() * 1000)
    closed = sorted(ts for ts in rows if ts + 4 * 3600 * 1000 <= now_ms)
    writer = csv.writer(sys.stdout, lineterminator="\n")
    writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    for ts in closed:
        writer.writerow(rows[ts])


if __name__ == "__main__":
    main()
