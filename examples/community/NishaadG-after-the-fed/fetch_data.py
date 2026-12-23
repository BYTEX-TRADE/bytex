"""Reads the prices this strategy needs from Binance's public API and writes them for `bytex catalog import-csv`.

    python examples/community/NishaadG-after-the-fed/fetch_data.py

No key, standard library only. It takes the 27 hours around each Fed statement, and around the same New York time one
week before and one week after for the comparison. A candle is stamped with the time it closed, as the Engine expects.
The files go to data/after-the-fed, which the repository ignores.
"""
import datetime as dt
import hashlib
import json
import pathlib
import sys
import time
import urllib.request
from concurrent.futures import ThreadPoolExecutor
from zoneinfo import ZoneInfo

HERE = pathlib.Path(__file__).parent
DATA = pathlib.Path("data/after-the-fed")
STEP = 5 * 60_000
BARS = 27 * 12
NEW_YORK = ZoneInfo("America/New_York")

# The contract as Binance listed it on 23 December 2026, kept here so a later change of its rules cannot change the run.
INSTRUMENT = {
    "kind": "CryptoPerpetual",
    "id": "bx-market:v2/BINANCE/BTCUSDT-PERP",
    "rawSymbol": "BTCUSDT",
    "assetClass": "crypto",
    "instrumentClass": "swap",
    "quoteCurrency": "USDT",
    "baseCurrency": "BTC",
    "settlementCurrency": "USDT",
    "isInverse": False,
    "pricePrecision": 1,
    "sizePrecision": 3,
    "priceIncrement": "0.1",
    "sizeIncrement": "0.001",
    "multiplier": "1",
    "lotSize": "0.001",
    "maxQuantity": "1000.000",
    "minQuantity": "0.001",
    "minNotional": "50.00000000 USDT",
    "marginInit": 0.05,
    "marginMaint": 0.025,
    "makerFee": 0.0002,
    "takerFee": 0.0005,
    "eventTime": 0,
    "createdTime": 0,
}


def meetings() -> list:
    lines = (HERE / "meetings.txt").read_text(encoding="utf-8").splitlines()
    return [day for line in lines if not line.startswith("#") for day in line.split()]


def statement(day: str, weeks: int = 0) -> int:
    """14:00 in New York on that day, in milliseconds."""
    local = dt.datetime.fromisoformat(day) + dt.timedelta(weeks=weeks, hours=14)
    return round(local.replace(tzinfo=NEW_YORK).timestamp() * 1000)


def ask(path: str) -> list:
    for attempt in range(4):
        try:
            with urllib.request.urlopen("https://fapi.binance.com" + path, timeout=20) as reply:
                return json.load(reply)
        except OSError:
            if attempt == 3:
                raise
            time.sleep(2 * (attempt + 1))
    return []


def candles(start: int) -> list:
    rows = ask(f"/fapi/v1/klines?symbol=BTCUSDT&interval=5m&startTime={start}&endTime={start + BARS * STEP - 1}&limit={BARS}")
    missing = {start + i * STEP for i in range(BARS)} - {r[0] for r in rows}
    if missing:
        raise SystemExit(f"{len(missing)} candles are missing after {start}")
    return rows


def save(name: str, lines: list) -> None:
    data = ("\n".join(lines) + "\n").encode()
    (DATA / name).write_bytes(data)
    print(f"{name:16} {len(lines) - 1:6} rows  sha256 {hashlib.sha256(data).hexdigest()}")


def main() -> None:
    DATA.mkdir(parents=True, exist_ok=True)
    (DATA / "instrument.json").write_text(json.dumps(INSTRUMENT, indent=2) + "\n", encoding="utf-8")
    days = meetings()
    hour = 3_600_000
    with ThreadPoolExecutor(4) as pool:
        for name, weeks in (("meetings", 0), ("week-before", -1), ("week-after", 1)):
            starts = [statement(day, weeks) - hour for day in days]
            starts = [t for t in starts if t + BARS * STEP < time.time() * 1000]
            rows = [r for day in pool.map(candles, starts) for r in day]
            save(name + ".csv", ["timestamp,open,high,low,close,volume", *(",".join([str(r[0] + STEP), *r[1:6]]) for r in rows)])

    # The Engine's CSV import has no funding rates, so the run charges none. check.py uses these to say what they cost.
    rates = []
    for day in days:
        at = statement(day)
        rates += ask(f"/fapi/v1/fundingRate?symbol=BTCUSDT&startTime={at}&endTime={at + 24 * hour}")
    save("funding.csv", ["timestamp,rate", *(f"{round(r['fundingTime'] / 60_000) * 60_000},{r['fundingRate']}" for r in rates)])


if __name__ == "__main__":
    main()
