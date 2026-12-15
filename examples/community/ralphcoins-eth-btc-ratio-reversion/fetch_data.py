#!/usr/bin/env python3
"""Download the daily ETH-USDT and BTC-USDT candles used by this strategy.

Source: KuCoin public spot candles endpoint (no API key, no account):
  GET https://api.kucoin.com/api/v1/market/candles?type=1day&symbol=<symbol>&startAt=<unix>&endAt=<unix>
Window: 2022-12-01T00:00:00Z through 2026-11-30 (the last close is 2026-11-30T00:00:00Z,
        stamped 2026-11-30T00:00:00Z by the engine). 1,461 daily candles per symbol.
The two resulting CSV files are checked against the SHA-256 digests recorded below.
The script also writes the two KuCoin spot instrument definitions used for the catalog.
"""
import csv
import hashlib
import json
import os
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from datetime import datetime, timezone

START = int(datetime(2022, 12, 1, tzinfo=timezone.utc).timestamp())
END = int(datetime(2026, 12, 1, tzinfo=timezone.utc).timestamp())
EXPECTED_ROWS = 1461
SYMBOLS = {
    "eth-usdt": {
        "kucoin": "ETH-USDT",
        "expected_sha256": "e8541efacceacfd44d4c7d6357afb9295a235bf236850f5779cf203df71c313a",
    },
    "btc-usdt": {
        "kucoin": "BTC-USDT",
        "expected_sha256": "9ae75f89c4d8375c0260e51543fe10ea91c353c2feb75dd07d970aac50d22bfa",
    },
}
INSTRUMENTS = {
    "eth-usdt.instrument.json": r'''{"kind":"CurrencyPair","id":"bx-market:v2/KUCOIN/ETH-USDT","rawSymbol":"ETH-USDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"ETH","settlementCurrency":"USDT","isInverse":false,"pricePrecision":2,"sizePrecision":7,"priceIncrement":"0.01","sizeIncrement":"0.0000001","multiplier":"1","lotSize":"0.0000001","minQuantity":"0.0001000","minNotional":"0.10000000 USDT","marginInit":0,"marginMaint":0,"marginSource":"notMargined","makerFee":0.001,"takerFee":0.001,"eventTime":1797296927056891500,"createdTime":1797296927056891500}''',
    "btc-usdt.instrument.json": r'''{"kind":"CurrencyPair","id":"bx-market:v2/KUCOIN/BTC-USDT","rawSymbol":"BTC-USDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"BTC","settlementCurrency":"USDT","isInverse":false,"pricePrecision":1,"sizePrecision":8,"priceIncrement":"0.1","sizeIncrement":"0.00000001","multiplier":"1","lotSize":"0.00000001","minQuantity":"0.00001000","minNotional":"0.10000000 USDT","marginInit":0,"marginMaint":0,"marginSource":"notMargined","makerFee":0.001,"takerFee":0.001,"eventTime":1797296927057109000,"createdTime":1797296927057109000}''',
}
BASE = "https://api.kucoin.com/api/v1/market/candles"


def fetch_page(symbol, start, end):
    query = urllib.parse.urlencode(
        {"type": "1day", "symbol": symbol, "startAt": start, "endAt": end}
    )
    request = urllib.request.Request(
        BASE + "?" + query,
        headers={"User-Agent": "bytex-community-strategy/1.0"},
    )
    last_error = None
    for attempt in range(5):
        try:
            with urllib.request.urlopen(request, timeout=20) as response:
                payload = json.load(response)
            if payload.get("code") != "200000":
                raise RuntimeError(payload)
            return payload["data"]
        except (urllib.error.URLError, TimeoutError, json.JSONDecodeError, RuntimeError) as exc:
            last_error = exc
            time.sleep(1 + attempt)
    raise RuntimeError(f"KuCoin request failed after 5 attempts: {last_error}")


def fetch_symbol(symbol):
    rows = {}
    cursor = END
    while cursor > START:
        data = fetch_page(symbol, START, cursor)
        if not data:
            break
        oldest = None
        for item in data:
            timestamp = int(item[0])
            if START <= timestamp < END:
                # KuCoin returns [time, open, close, high, low, volume, turnover].
                rows[timestamp] = (
                    timestamp * 1000,
                    item[1],
                    item[3],
                    item[4],
                    item[2],
                    item[5],
                )
            oldest = timestamp if oldest is None else min(oldest, timestamp)
        if oldest is None or oldest <= START:
            break
        cursor = oldest - 1
        time.sleep(0.25)
    ordered = [rows[key] for key in sorted(rows)]
    if len(ordered) != EXPECTED_ROWS:
        raise RuntimeError(f"{symbol}: expected {EXPECTED_ROWS} rows, got {len(ordered)}")
    for previous, current in zip(ordered, ordered[1:]):
        if current[0] - previous[0] != 24 * 60 * 60 * 1000:
            raise RuntimeError(f"{symbol}: gap between {previous[0]} and {current[0]}")
    return ordered


def main():
    out_dir = sys.argv[1] if len(sys.argv) > 1 else "./data/eth-btc-ratio-reversion"
    os.makedirs(out_dir, exist_ok=True)
    for filename, text in INSTRUMENTS.items():
        with open(os.path.join(out_dir, filename), "w") as handle:
            handle.write(json.dumps(json.loads(text), indent=2) + "\n")
    for name, spec in SYMBOLS.items():
        ordered = fetch_symbol(spec["kucoin"])
        path = os.path.join(out_dir, f"{name}-1d.csv")
        with open(path, "w", newline="") as handle:
            writer = csv.writer(handle, lineterminator="\n")
            writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
            writer.writerows(ordered)
        with open(path, "rb") as handle:
            digest = hashlib.sha256(handle.read()).hexdigest()
        first = datetime.fromtimestamp(ordered[0][0] / 1000, tz=timezone.utc).isoformat()
        last = datetime.fromtimestamp(ordered[-1][0] / 1000, tz=timezone.utc).isoformat()
        print(f"{name}: {len(ordered)} bars {first} .. {last}")
        print(f"{name}: sha256 {digest}")
        if digest != spec["expected_sha256"]:
            raise SystemExit(
                f"{path}: SHA-256 does not match the recorded dataset. KuCoin may have "
                "revised its history; the strategy's result.json was produced from the "
                f"recorded digest {spec['expected_sha256']}."
            )


if __name__ == "__main__":
    main()
