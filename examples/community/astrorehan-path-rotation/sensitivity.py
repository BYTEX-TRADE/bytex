"""Independent friction and selection diagnostics using fractional sizes and closing marks."""
from datetime import date
from verify import ASSETS, D, DAY, EX, expected, load
from pathlib import Path
import sys


def simulate(prices, fee=15, passive=False, first=date(2024, 1, 1), last=date(2026, 11, 30), **kwargs):
    events = expected(prices, first, last, **kwargs)
    if passive:
        events = [(first + DAY, a, "buy") for a in prices] + [(last, a, "sell") for a in prices]
    ticket = D(3000) / len(prices) if passive else D(1500)
    rate = D(fee) / 10000
    peak = cash = D(10000)
    positions, curve, gains = {}, {}, []
    dd = D(0)
    t = first
    while t <= last:
        while events and events[0][0] == t:
            _, name, side = events.pop(0)
            price = prices[name][t]
            if side == "buy":
                positions[name] = ticket / (1 + rate) / price
                cash -= ticket
            else:
                proceeds = positions.pop(name) * price * (1 - rate)
                cash += proceeds
                gains.append(proceeds - ticket)
        curve[t] = cash + sum(q * prices[a][t] for a, q in positions.items())
        peak = max(peak, curve[t])
        dd = max(dd, 1 - curve[t] / peak)
        t += DAY
    assert not positions and not events
    return [round(v, 2) for v in [cash / 100 - 100, dd * 100, (cash - max(gains, default=0)) / 100 - 100]], curve


if __name__ == "__main__":
    markets = load(EX / "obj", ASSETS)
    if len(sys.argv) > 1:
        markets = load(Path(sys.argv[1]), "ATOM DOGE ETC TRX XLM ZEC".split())
    print("Return %, max DD %, return minus best trade contribution %")
    for key, args in [("base", {}), ("passive", {"passive": True}), ("50 bp", {"fee": 50}), ("2 days", {"delay": 2})]:
        print(key, *simulate(markets, **args)[0])
    for offset in range(7):
        print("weekday", offset, *simulate(markets, weekday=offset)[0])
    for name in markets:
        print("omit", name, *simulate({k: v for k, v in markets.items() if k != name})[0])
    for n in [45, 75]:
        print("days", n, *simulate(markets, length=n)[0])
