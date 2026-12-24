"""Works out the README's figures from a full engine result.json, without using the engine's own summary. Python 3, standard library only."""
import bisect
import collections
import datetime as dt
import hashlib
import json
import sys

DAY = 86_400 * 10**9
result = json.load(open(sys.argv[1], encoding="utf-8"))
curve = [(p["timestamp"], float(p["equity"])) for p in result["equityCurves"]["USDT"]]
times = [t for t, _ in curve]
fills, funding = result["fills"], result["funding"]
if not fills:
    sys.exit("This is the shortened copy that comes with the entry. Run the backtest and give the result.json it writes.")


def money(value):
    return float(value.split()[0]) if isinstance(value, str) else float(value)


# Where the money came from. The price result is rebuilt from every fill and the last marks, so the line can fail to add up.
held, cash, fees = collections.defaultdict(float), 0.0, 0.0
for f in fills:
    signed = float(f["lastQty"]) * (1 if f["side"].lower() == "buy" else -1)
    held[f["marketKey"]] += signed
    cash -= signed * float(f["lastPx"])
    fees += money(f["commission"])
marks = {p["marketKey"]: float(p["avgPxOpen"]) + money(p["unrealizedPnl"]) / (float(p["quantity"]) * (1 if p["side"] == "long" else -1))
         for p in result["positions"] if p["side"] != "flat"}
price = cash + sum(q * marks.get(k, 0.0) for k, q in held.items())
paid, moved = sum(f["amount"] for f in funding), [money(c["amount"]) for c in result["moduleCharges"]]
start, end = curve[0][1], curve[-1][1]
print(f"end {end:,.0f} = start {start:,.0f} + price {price:,.0f} + funding {paid:,.0f} - fees {fees:,.0f} - transfer fees {-sum(moved):,.0f}, off by {end - start - price - paid + fees - sum(moved):,.2f}")
print(f"transfers between exchanges {sum(m > 0 for m in moved)}; liquidations {len(result['liquidations'])}; orders {len(result['orders'])}")

# One equity value a day, at 00:00 UTC, from the first trade on.
first = min(f["eventTime"] for f in fills) // DAY * DAY
days = list(range(first, times[-1] + 1, DAY))
equity = [curve[bisect.bisect_right(times, d) - 1][1] for d in days]


def describe(values, per_year):
    moves = [b / a - 1 for a, b in zip(values, values[1:])]
    mean = sum(moves) / len(moves)
    return mean / (sum((m - mean) ** 2 for m in moves) / (len(moves) - 1)) ** 0.5 * per_year ** 0.5


peak = worst = 0.0
for e in equity:
    peak = max(peak, e)
    worst = max(worst, 1 - e / peak)
growth = (equity[-1] / equity[0]) ** (365.25 / (len(equity) - 1)) - 1
print(f"a year {growth:+.2%}, drawdown {worst:.2%}, sharpe {describe(equity, 365.25):.2f} from days, {describe(equity[::30], 365.25 / 30):.2f} from months")
year_of = [dt.datetime.fromtimestamp(d // 10**9, dt.timezone.utc).year for d in days]
turns = [i for i in range(len(days)) if i in (0, len(days) - 1) or year_of[i] != year_of[i - 1]]
for a, b in zip(turns, turns[1:]):
    print(f"{year_of[a]}: {equity[b] / equity[a] - 1:+.1%}")
by_venue = collections.Counter()
for f in funding:
    by_venue[f["marketKey"].removeprefix("bx-market:v2/").split("/")[0]] += f["amount"]
print("funding by exchange:", ", ".join(f"{k} {v:,.0f}" for k, v in by_venue.most_common()))


def coin_of(market):
    """Each exchange has its own name for a coin: BTCUSDT-PERP, XBTUSDT-PERP and BTC-PERP are all Bitcoin."""
    return market.split("/")[-1].removesuffix("-PERP").removesuffix("USDT").replace("XBT", "BTC")


# With the crowd book off, coins bought and coins shorted must cancel after every round of orders.
if {coin_of(k) for k in held} <= {"BTC", "ETH", "SOL", "XRP", "DOGE", "BNB", "AVAX", "LINK"} and any(not k.endswith("-PERP") for k in held):
    rounds, net, last, gaps = collections.defaultdict(list), collections.defaultdict(float), {}, []
    for f in fills:
        rounds[f["eventTime"] // (DAY // 3)].append(f)
    for key in sorted(rounds):
        for f in rounds[key]:
            coin = coin_of(f["marketKey"])
            net[coin] += float(f["lastQty"]) * (1 if f["side"].lower() == "buy" else -1)
            last[coin] = float(f["lastPx"])
        gaps.append(sum(abs(q) * last[c] for c, q in net.items()))
    print(f"hedge: {len(gaps)} rounds of orders, {sum(g > 1000 for g in gaps)} left more than 1,000 USDT unmatched, worst {max(gaps):,.0f}")

for field in ("runStarted", "runFinished", "elapsedSeconds"):
    result.pop(field, None)
print("sha256", hashlib.sha256(json.dumps(result, sort_keys=True, separators=(",", ":")).encode()).hexdigest())
