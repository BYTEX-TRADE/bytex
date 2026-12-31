"""Prints the README's figures from a full engine result.json. Python 3, standard library only."""
import bisect
import datetime as dt
import hashlib
import itertools
import json
import sys
from decimal import Decimal

DAY = 86_400 * 10**9
result = json.load(open(sys.argv[1], encoding="utf-8"))
fees = sum(float(f["commission"].split()[0]) for f in result["fills"])
funding = sum(f["amount"] for f in result["funding"])
end = result["currencies"][0]["endingBalance"]
print(f"end {end:,.2f} = 100,000.00 + price {end - 100_000 - funding + fees:,.2f} + funding {funding:,.2f} - fees {fees:,.2f}")

# Before engine 1.0.1 the equity curve left funding out (issue #64). It is added back only where it is missing.
paid_at = [f["timestamp"] for f in result["funding"]]
paid = [0.0, *itertools.accumulate(f["amount"] for f in result["funding"])]
last = result["equityCurves"]["USDT"][-1]["equity"]
if abs(last - end) < abs(last + paid[-1] - end):
    paid = [0.0] * len(paid)
curve = [(p["timestamp"], p["equity"] + paid[bisect.bisect_right(paid_at, p["timestamp"])]) for p in result["equityCurves"]["USDT"]]
times = [t for t, _ in curve]


def equity(day):
    """Account value two minutes into a UTC day: after its bar, funding and any rebalance."""
    return curve[max(0, bisect.bisect_right(times, day + 120 * 10**9) - 1)][1]


def stamp(year):
    return int(dt.datetime(year, 1, 1, tzinfo=dt.timezone.utc).timestamp()) * 10**9


def drawdown(values):
    peak = worst = 0.0
    for v in values:
        peak = max(peak, v)
        worst = max(worst, 1 - v / peak)
    return worst


# Weeks run from the first Monday that has a rebalance behind it.
first = min(f["eventTime"] for f in result["fills"]) // DAY * DAY
weeks = [equity(first + 7 * DAY * i) for i in range((times[-1] - first) // (7 * DAY))] + [end]
moves = [b / a - 1 for a, b in zip(weeks, weeks[1:])]
print(f"weeks {len(moves)}, worst {min(moves):+.1%}, weekly drawdown {drawdown(weeks):.1%}")
mean = sum(moves) / len(moves)
spread = (sum((m - mean) ** 2 for m in moves) / (len(moves) - 1)) ** 0.5
print(f"average week {mean:+.2%}, t = {mean / spread * len(moves) ** 0.5:.2f}")
years = range(dt.datetime.fromtimestamp(first // 10**9, dt.timezone.utc).year, dt.datetime.fromtimestamp(times[-1] // 10**9, dt.timezone.utc).year + 1)
for a, b in [(y, y + 1) for y in years]:
    print(f"{a}-01-01 to {b}-01-01: {(end if b > years[-1] else equity(stamp(b))) / equity(stamp(a)) - 1:+.1%}")

# Coins held in both legs must be equal and opposite after every daily check; 1000SHIB stands for 1,000 coins.
net, opened, broken = {}, 0, 0
for day, fills in itertools.groupby(sorted(result["fills"], key=lambda f: f["eventTime"]), key=lambda f: f["eventTime"] // DAY):
    for f in fills:
        market = f["marketKey"].split("/")[-1]
        coin = market.replace("-PERP", "").removeprefix("1000")
        coins = Decimal(f["lastQty"]) * (1000 if market.startswith("1000") else 1)
        net[coin] = net.get(coin, 0) + (coins if f["side"].lower() == "buy" else -coins)
        opened += market.endswith("-PERP") and f["side"].lower() == "sell"
    broken += any(net.values())
print(f"pairs opened {opened}, days that ended unhedged {broken}")

for field in ("runStarted", "runFinished", "elapsedSeconds"):
    del result[field]
print("sha256", hashlib.sha256(json.dumps(result, sort_keys=True, separators=(",", ":")).encode()).hexdigest())
