"""Recomputes the submitted run without the engine: same candles, same rule, separate code. Python standard library.

    python3 <entry>/tool/crosscheck.py [COIN] [plain]
"""
import csv
import sys
from collections import deque
from datetime import datetime, timedelta, timezone
from decimal import ROUND_DOWN, ROUND_HALF_EVEN, Decimal as D

coin = sys.argv[1] if len(sys.argv) > 1 else "BTC"
plain = "plain" in sys.argv
step = {"BTC": 5, "ETH": 5, "BNB": 4, "XRP": 1, "LTC": 4, "ADA": 1, "TRX": 1}[coin]
UNIT, FEE_UNIT, UTC = D(1).scaleb(-step), D(1).scaleb(-8), timezone.utc


def expiry(y, m):
    day = datetime(y + m // 12, m % 12 + 1, 1, 8, tzinfo=UTC) - timedelta(days=1)
    while day.weekday() != 4:
        day -= timedelta(days=1)
    return day


EXPIRIES = [expiry(y, m) for y in range(2018, 2028) for m in range(1, 13)]
rows = [(datetime.fromtimestamp(int(r["timestamp"]) / 1000, UTC), D(r["open"]), D(r["close"]))
        for r in csv.DictReader(open(f"data/expiry-friday/{coin}.csv"))]
cash, held, want, fills = D(10000), D(0), None, 0
daily, up, previous = deque(maxlen=100), None, None
for end, opened, close in rows:
    if want is not None:  # decided at the previous close, filled at this open
        fee = (want * opened * D("0.001")).quantize(FEE_UNIT, ROUND_HALF_EVEN)
        cash, held, want, fills = cash - want * opened - abs(fee), held + want, None, fills + 1
    if previous and previous[0].date() != (end - timedelta(seconds=1)).date() and previous[0].hour:
        daily.append(previous[1])  # the day ended inside a gap
        up = len(daily) == 100 and previous[1] > sum(daily) / 100
    if end.hour == 0:
        daily.append(close)
        up = len(daily) == 100 and close > sum(daily) / 100
    previous = (end, close)
    if end.year < 2019 or up is None or len(daily) < 100:
        continue
    aside = not plain and any(e - timedelta(hours=48) <= end < e for e in EXPIRIES if abs((e - end).days) < 4)
    if up and not aside and not held:
        want = (cash * D("0.95") / close / UNIT).quantize(D(1), ROUND_DOWN) * UNIT
    elif (not up or aside) and held:
        want = -held
print(f"{coin} {'plain' if plain else 'expiry'}: {fills} fills, ending {cash + held * rows[-1][2]:.8f} USDT")
