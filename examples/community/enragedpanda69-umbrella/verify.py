"""Works out the README's figures from an engine result.json, without using the engine's own summary. Python 3, standard library only."""
import bisect
import collections
import datetime as dt
import hashlib
import json
import sys

DAY = 86_400 * 10**9
result = json.load(open(sys.argv[1], encoding="utf-8"))
if not result["fills"] or not result["funding"] and any(f["marketKey"].endswith("-SWAP") for f in result["fills"]):
    sys.exit("This result has been shortened. Run the backtest and give the result.json it writes.")
curve = [(p["timestamp"], float(p["equity"])) for p in result["equityCurves"]["USDT"]]
times = [t for t, _ in curve]


def money(value):
    return float(value.split()[0]) if isinstance(value, str) else float(value)


def kind(market):
    """What a market is: the coin itself, its perpetual, or a put on it."""
    name = market.split("/")[-1]
    return "shorts" if name.endswith("-SWAP") else "puts" if name.endswith("-P") else "coins"


def value_at(moment):
    return curve[bisect.bisect_right(times, moment) - 1][1]


def date(moment):
    return dt.datetime.fromtimestamp(moment // 10**9, dt.timezone.utc)


# Where the money came from. It is rebuilt from every fill and the last prices, so the line can fail to add up.
held, last, price, fees = collections.defaultdict(float), {}, collections.Counter(), collections.Counter()
for f in result["fills"]:
    signed = float(f["lastQty"]) * (1 if f["side"].lower() == "buy" else -1)
    held[f["marketKey"]] += signed
    price[kind(f["marketKey"])] -= signed * float(f["lastPx"])
    fees[kind(f["marketKey"])] += money(f["commission"])
for p in result["positions"]:
    if p["side"] != "flat":
        last[p["marketKey"]] = float(p["avgPxOpen"]) + money(p["unrealizedPnl"]) / (float(p["quantity"]) * (1 if p["side"] == "long" else -1))
for market, size in held.items():
    price[kind(market)] += size * last.get(market, 0.0)
fees["puts"] -= sum(money(c["amount"]) for c in result["moduleCharges"])
funding = sum(money(f["amount"]) for f in result["funding"])
start, end = curve[0][1], curve[-1][1]
gap = end - start - sum(price.values()) - funding + sum(fees.values())
if abs(gap) > 1:
    sys.exit(f"The parts of this result miss its end value by {gap:,.2f} USDT, so it has been shortened or changed. Run the backtest and give the result.json it writes.")
print(f"end {end:,.0f} = start {start:,.0f} + coins {price['coins']:,.0f} + shorts {price['shorts']:,.0f} + funding {funding:,.0f} + puts {price['puts']:,.0f} - fees {sum(fees.values()):,.0f}, off by {gap:,.2f}")
print(f"fees: coins {fees['coins']:,.0f}, shorts {fees['shorts']:,.0f}, puts {fees['puts']:,.0f}; orders {len(result['orders'])}, not filled {sum(o['status'].lower() != 'filled' for o in result['orders'])}; liquidations {len(result['liquidations'])}")

# One value a day, at 00:00 UTC, and one a month, on the 1st before anything is traded.
days = range(times[0], times[-1] + 1, DAY)
rolls = [d for d in days if date(d).day == 1]
top, fall = days[0], (0.0, 0, 0)
for d in days:
    top = d if value_at(d) > value_at(top) else top
    fall = max(fall, (1 - value_at(d) / value_at(top), top, d))
growth = (end / start) ** (365 / ((times[-1] - times[0]) / DAY)) - 1
months = sorted((value_at(b) / value_at(a) - 1, f"{date(a):%Y-%m}") for a, b in zip(rolls, rolls[1:]))
print(f"1 became {end / start:.3f}, {growth:+.1%} a year; largest drawdown {fall[0]:.1%} ({date(fall[1]):%Y-%m-%d} to {date(fall[2]):%Y-%m-%d}); worst month {months[0][0]:.2%} ({months[0][1]}), then {months[1][0]:.2%} ({months[1][1]}); best {months[-1][0]:+.1%} ({months[-1][1]})")
by_month = sorted((m, move) for move, m in months)
for year in sorted({m[:4] for m, _ in by_month}):
    print(f"{year} by month:", " ".join(f"{move:+.1%}" for m, move in by_month if m.startswith(year)))
turns = [d for d in days if (date(d).month, date(d).day) == (1, 1) or d in (days[0], days[-1])]
print("by year:", ", ".join(f"{date(a).year} {value_at(b) / value_at(a) - 1:+.1%}" for a, b in zip(turns, turns[1:])))

# What was held after every roll, for the rules that can be checked from outside, and what a jump right after it would have done.
# A put counts for what it pays at once and nothing more. Between rolls, coins worth more than the account mean a debt in USDT.
sizes, trades, near = collections.defaultdict(float), collections.defaultdict(list), {}
payments = collections.defaultdict(list)
CLOSE = DAY // 3
for f in result["fills"]:
    trades[f["eventTime"] // CLOSE].append(f)
for f in result["funding"]:
    payments[f["timestamp"] // CLOSE].append(f)
over = uninsured = 0
premium = back = 0.0
share, cost, debt, jumps = [], [], (0.0, 0.0, 0), collections.defaultdict(list)
for close in range(min(trades), times[-1] // CLOSE + 1):
    # Both coins first and then the debt, because one coin's payment can be stamped seconds after the other's. The trades come a minute later.
    near.update({f["marketKey"].removesuffix("-SWAP"): float(f["price"]) for f in payments[close]})
    if payments[close]:
        worth = value_at(max(f["timestamp"] for f in payments[close]))
        owed = sum(sizes[m] * p for m, p in near.items()) - worth
        debt = max(debt, (owed / worth, owed, close * CLOSE))
    if close not in trades:
        continue
    worth = value_at(close * CLOSE)
    bought = []
    for f in trades[close]:
        market, size = f["marketKey"], float(f["lastQty"])
        sizes[market] += size if f["side"].lower() == "buy" else -size
        if kind(market) == "coins":
            near[market] = float(f["lastPx"])
        elif kind(market) == "puts" and f["side"].lower() == "buy":
            bought.append((market, size, float(f["lastPx"])))
            premium += size * float(f["lastPx"])
        elif kind(market) == "puts":
            back += size * float(f["lastPx"])
    cost.append(sum(size * paid for _, size, paid in bought) / worth)
    for coin, coins in [(m, q) for m, q in sizes.items() if kind(m) == "coins"]:
        short, insured = -sizes[coin + "-SWAP"], sum(q for m, q, _ in bought if m.startswith(coin.removesuffix("T") + "-"))
        over += short > coins + 1e-9
        uninsured += insured < 1e-9
        share.append((abs(short) / coins, insured / coins))
    for jump in (-0.2, -0.4, -0.6, 0.3):
        moved = sum(q * near[m.removesuffix("-SWAP")] * jump for m, q in sizes.items() if kind(m) != "puts")
        paid = sum(q * (max(0.0, float(m.split("-")[-2]) - near[m.rsplit("-", 3)[0] + "T"] * (1 + jump)) - p) for m, q, p in bought)
        jumps[jump].append((moved + paid) / worth)
print(f"{len(cost)} rolls: short {min(s for s, _ in share):.3f} to {max(s for s, _ in share):.3f} of the coins, insured {min(i for _, i in share):.3f} to {max(i for _, i in share):.3f}; more short than owned {over} times, a coin without a put {uninsured} times")
if premium:
    print(f"puts: bought for {premium:,.0f}, sold for {back:,.0f}, the last ones worth {price['puts'] + premium - back:,.0f}; a month's puts cost {sum(cost) / len(cost):.1%} of the account on average, {max(cost):.1%} at most")
print("a jump right after a roll:", ", ".join(f"{j:+.0%} gives {sum(v) / len(v):+.1%} ({min(v):+.1%} at worst)" for j, v in jumps.items()))
if funding:
    print(f"most USDT owed between two rolls: {debt[1]:,.0f}, {debt[0]:.0%} of the account, on {date(debt[2]):%Y-%m-%d}")
print("sha256", hashlib.sha256(json.dumps({k: v for k, v in result.items() if k not in ("runStarted", "runFinished", "elapsedSeconds")}, sort_keys=True, separators=(",", ":")).encode()).hexdigest())
