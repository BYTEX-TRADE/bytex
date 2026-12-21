"""Two correlated series for a relative-value test. Deterministic, no download."""
import random

N = 6000
T0 = 1760000000000

rnd = random.Random(20261221)
btc_returns = [rnd.gauss(0.00002, 0.0012) for _ in range(N)]
eth_returns = [1.05 * r + rnd.gauss(0.0, 0.0008) for r in btc_returns]


def path(start, returns):
    price = start
    out = []
    for r in returns:
        price *= (1 + r)
        out.append(price)
    return out


def bars(prices, seed):
    rnd = random.Random(seed)
    rows = []
    for i, p in enumerate(prices):
        o = prices[i - 1] if i else p
        hi = max(o, p) * (1 + abs(rnd.gauss(0, 0.0004)))
        lo = min(o, p) * (1 - abs(rnd.gauss(0, 0.0004)))
        vol = round(10 + abs(rnd.gauss(0, 4)), 5)
        rows.append((T0 + i * 60000, round(o, 2), round(hi, 2), round(lo, 2), round(p, 2), vol))
    return rows


for name, prices, seed in (
    ("btc.csv", path(50000.0, btc_returns), 3),
    ("eth.csv", path(3000.0, eth_returns), 5),
):
    with open(name, "w") as f:
        f.write("timestamp,open,high,low,close,volume\n")
        for row in bars(prices, seed):
            f.write(",".join(str(x) for x in row) + "\n")
print("bars", N)
