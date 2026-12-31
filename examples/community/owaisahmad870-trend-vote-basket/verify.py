"""Prints the README's figures from a full engine result.json. Python 3, standard library only."""
import bisect
import collections
import datetime as dt
import hashlib
import itertools
import json
import sys

DAY = 86_400 * 10**9
result = json.load(open(sys.argv[1], encoding="utf-8"))
# Trades of one instant are listed in no fixed order, so the trade number breaks the tie.
fills = sorted(result["fills"], key=lambda f: (f["eventTime"], int(f["tradeId"].split("-")[-1])))
fees = sum(float(f["commission"].split()[0]) for f in fills)
funding = sum(f["amount"] for f in result["funding"])
end = result["currencies"][0]["endingBalance"]
print(f"end {end:,.2f} = 100,000.00 + price {end - 100_000 - funding + fees:,.2f} + funding {funding:,.2f} - fees {fees:,.2f}")
print("orders", dict(collections.Counter(o["status"] for o in result["orders"])), "liquidations", len(result.get("liquidations") or []))

# Before engine 1.0.1 the equity curve left funding out (issue #64). It is added back only where it is missing.
paid_at = [f["timestamp"] for f in result["funding"]]
paid = [0.0, *itertools.accumulate(f["amount"] for f in result["funding"])]
last = result["equityCurves"]["USDT"][-1]["equity"]
if abs(last - end) < abs(last + paid[-1] - end):
    paid = [0.0] * len(paid)
curve = [(p["timestamp"], p["equity"] + paid[bisect.bisect_right(paid_at, p["timestamp"])]) for p in result["equityCurves"]["USDT"]]
times = [t for t, _ in curve]


def equity(day):
    """Account value two minutes into a UTC day: after its bar, funding and any trades."""
    return curve[max(0, bisect.bisect_right(times, day + 120 * 10**9) - 1)][1]


def date(nanos):
    return dt.datetime.fromtimestamp(nanos // 10**9, dt.timezone.utc).date()


first = fills[0]["eventTime"] // DAY * DAY
days = list(range(first, times[-1] // DAY * DAY, DAY))
values = [100_000.0, *(equity(d) for d in days[1:]), end]
days.append(times[-1] // DAY * DAY)
peak, worst = 0, (0.0, 0, 0)
for i, v in enumerate(values):
    peak = i if v > values[peak] else peak
    worst = max(worst, (1 - v / values[peak], peak, i))
print(f"largest daily drawdown {worst[0]:.1%}, {date(days[worst[1]])} to {date(days[worst[2]])}")
weeks = values[::7]
moves = [b / a - 1 for a, b in zip(weeks, weeks[1:])]
mean = sum(moves) / len(moves)
spread = (sum((m - mean) ** 2 for m in moves) / (len(moves) - 1)) ** 0.5
print(f"weeks {len(moves)}, average {mean:+.2%}, worst {min(moves):+.1%}, t = {mean / spread * len(moves) ** 0.5:.2f}")
year_start = {}
for d, v in zip(days, values):
    year_start.setdefault(date(d).year, v)
marks = [*year_start.items()]
for (year, a), b in zip(marks, [v for _, v in marks[1:]] + [end]):
    if b != a:
        print(f"{year}: {b / a - 1:+.1%}")

# Each position is opened by one order and closed by one, so its profit before funding follows from its fills.
held, trades, largest = {}, [], (0.0, "", 0)
for day, group in itertools.groupby(fills, key=lambda f: f["eventTime"] // DAY * DAY):
    for f in group:
        coin, price = f["marketKey"].split("/")[-1], float(f["lastPx"])
        size = float(f["lastQty"]) * (1 if f["side"].lower() == "buy" else -1)
        if coin in held and held[coin][0] * size < 0:
            quantity, entry = held.pop(coin)
            assert abs(quantity + size) < 1e-9, "a position was closed in part"
            trades.append((quantity * (price - entry), quantity > 0))
            largest = max(largest, (abs(quantity) * price / equity(day), coin, day))
        else:
            assert coin not in held, "a position was added to"
            held[coin] = (size, price)
won = [p for p, _ in trades if p > 0]
lost = [-p for p, _ in trades if p <= 0]
print(f"positions {len(trades)}, won {len(won) / len(trades):.0%}, average win {sum(won) / len(won):,.0f}, average loss {sum(lost) / len(lost):,.0f}, left open {len(held)}")
print(f"price profit of longs {sum(p for p, up in trades if up):,.0f}, of shorts {sum(p for p, up in trades if not up):,.0f}, of the five best positions {sum(sorted(won)[-5:]):,.0f}")
print(f"largest position when closed: {largest[1]} at {largest[0]:.1%} of the account, {date(largest[2])}")

for field in ("runStarted", "runFinished", "elapsedSeconds"):
    del result[field]
print("sha256", hashlib.sha256(json.dumps(result, sort_keys=True, separators=(",", ":")).encode()).hexdigest())
