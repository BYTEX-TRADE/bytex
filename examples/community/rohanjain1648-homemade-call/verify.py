"""Works out the whole run again from the rules in README.md, without the Engine, and compares every order.

    python verify.py <archives> <result.json> [payoff.svg]

Python 3.9 or later, standard library only. Exact decimals, like the strategy's. Exits with 1 on any difference.
"""
import json
import sys
import zipfile
from collections import deque
from datetime import datetime, timezone
from decimal import Decimal, ROUND_DOWN
from pathlib import Path

BUDGET, MOST_VALUE, DAYS, STEP, SMALLEST_ORDER = Decimal(250), Decimal(6250), 56, Decimal(2), Decimal(10)
FEE, START = Decimal("0.0015"), Decimal(100000)
LOTS = {"BTCUSDT": Decimal("0.00001"), "ETHUSDT": Decimal("0.0001")}
HOUR, WEEK = 3600, 7 * 86400
MONDAY = 4 * 86400  # 5 January 1970
CHOSEN_ON = datetime(2024, 1, 1, tzinfo=timezone.utc).timestamp()  # the rules were chosen on what came before this


def candles(archives, symbol, end):
    """(time it closes, low, close) of every hour, oldest first."""
    for path in sorted(Path(archives).glob(f"{symbol}-1h-*.zip")):
        with zipfile.ZipFile(path) as file:
            for line in file.read(file.namelist()[0]).decode().splitlines():
                fields = line.split(",")
                opened = int(fields[0])
                closes = opened // (1_000_000 if opened >= 10**14 else 1000) + HOUR
                if closes <= end:
                    yield closes, Decimal(fields[3]), Decimal(fields[4])


class Ticket:
    def __init__(self, symbol, now, price, moves):
        self.name = f"{symbol}-{datetime.fromtimestamp(now, timezone.utc):%y%m%d}"
        self.struck, self.strike, self.at = now, price, price
        self.slope = 2 * BUDGET / (price * price * moves)
        self.most = MOST_VALUE / price
        self.step_squared = STEP * STEP * price * price * moves / DAYS
        self.coins = self.cash = Decimal(0)
        self.orders, self.end = 0, "stop"

    def coins_at(self, price):
        return min(max(self.slope * (price - self.strike), Decimal(0)), self.most)

    def premium(self, price):
        coins = self.coins_at(price)
        climb = coins / self.slope
        payoff = coins * climb / 2 + coins * max(Decimal(0), price - self.strike - climb)
        return payoff - self.cash - self.coins * price


def replay(symbol, rows):
    """Every order as (time, name, side, coins, price), and every ticket."""
    lot, orders, tickets = LOTS[symbol], [], []

    def trade(ticket, now, change, price):
        ticket.coins += change
        ticket.cash -= change * price + abs(change) * price * FEE
        ticket.orders += 1
        orders.append((now, f"{ticket.name}-{ticket.orders}", "buy" if change > 0 else "sell", abs(change), price))

    moves, total, last, week, live = deque(), Decimal(0), None, None, []
    for now, low, price in rows:
        if last:
            moves.append((price / last - 1) ** 2)
            total += moves[-1]
            if len(moves) > DAYS * 24:
                total -= moves.popleft()
        last = price
        for t in list(live):
            if now >= t.struck + DAYS * 86400:
                t.end = "time"
            elif t.premium(price) + t.coins * price * FEE >= BUDGET:
                t.end = "budget"
            if t.end != "stop":
                if t.coins:
                    trade(t, now, -t.coins, price)
                live.remove(t)
            elif (price - t.at) ** 2 >= t.step_squared:
                coins = t.coins_at(price).quantize(lot, ROUND_DOWN)
                if coins == t.coins:
                    t.at = price
                    continue
                if coins * price < SMALLEST_ORDER:
                    coins = Decimal(0)
                if abs(coins - t.coins) * price >= SMALLEST_ORDER:
                    trade(t, now, coins - t.coins, price)
                    t.at = price
        this_week = (now - MONDAY) // WEEK
        if week is not None and this_week != week and len(moves) == DAYS * 24:
            live.append(Ticket(symbol, now, price, total))
            tickets.append(live[-1])
        week = this_week
    for t in live:  # the stop at the end sells at market, which the Engine fills halfway from the close to the low
        if t.coins:
            trade(t, now, -t.coins, ((price + low) / 2).quantize(Decimal("0.01")))
    return orders, tickets


def compare(result, orders, tickets):
    """Whether the result holds exactly these orders and this profit."""
    fills = {f["clientOrderId"]: (f["eventTime"] // 10**9, f["side"], Decimal(f["lastQty"]), Decimal(f["lastPx"])) for f in result["fills"]}
    wrong = [o for o in orders if fills.get(o[1]) != (o[0], *o[2:])]
    print(f"orders   {len(orders)} worked out here, {len(fills)} in the result, {len(wrong)} different")
    for order in wrong[:5]:
        print("  here ", *order, "\n  there", order[1], *fills.get(order[1], ["missing"]))
    here = sum(t.cash for t in tickets)
    there = Decimal(str(next(c for c in result["currencies"] if c["currency"] == "USDT")["totalPnl"]))
    print(f"profit   {here:.2f} USDT worked out here, {there:.2f} in the result")
    return not wrong and len(orders) == len(fills) and abs(here - there) < Decimal("0.01")


def describe(tickets):
    print("\ntickets                      number   made money   average   worst     best      sum")
    for label, group in (
        ("never traded", [t for t in tickets if not t.orders]),
        ("ran out of budget", [t for t in tickets if t.orders and t.end == "budget"]),
        ("sold after eight weeks", [t for t in tickets if t.orders and t.end == "time"]),
        ("sold when the run ended", [t for t in tickets if t.orders and t.end == "stop"]),
        ("all", tickets),
    ):
        cash = [t.cash for t in group] or [Decimal(0)]
        print(f"{label:28} {len(group):6} {sum(c > 0 for c in cash):12} {sum(cash) / len(cash):9.0f} {min(cash):9.2f} {max(cash):8.0f} {sum(cash):8.0f}")
    won, lost = sorted(t.cash for t in tickets if t.cash > 0), [t.cash for t in tickets if t.cash < 0]
    print(f"\n{len(won)} tickets made {sum(won) / len(won):.0f} on average, {len(lost)} lost {-sum(lost) / len(lost):.0f}, {len(tickets) - len(won) - len(lost)} did neither")
    print(f"the 20 best made {sum(won[-20:]):.0f} together, and {sum(-c > BUDGET for c in lost)} lost more than the budget")


def by_year(result):
    last = {}
    for point in result["equityCurves"]["USDT"]:
        last[datetime.fromtimestamp(point["timestamp"] // 10**9 - 1, timezone.utc).year] = Decimal(str(point["equity"]))
    print("\nprofit by year   " + "   ".join(f"{year} {last[year] - last.get(year - 1, START):.0f}" for year in sorted(last)))


def draw(tickets, prices, path):
    """What every full-length ticket made against what its coin did in the same eight weeks."""
    points = []
    for t in tickets:
        later = prices[t.name[:7]].get(t.struck + DAYS * 86400)
        if later:
            points.append((float(later / t.strike - 1) * 100, float(t.cash), t.struck >= CHOSEN_ON))
    left, top, width, height, x0, x1, y0, y1 = 70, 84, 780, 330, -70, 190, -400, 3200
    x = lambda v: left + (v - x0) / (x1 - x0) * width
    y = lambda v: top + (y1 - v) / (y1 - y0) * height
    assert all(x0 <= p[0] <= x1 and y0 <= p[1] <= y1 for p in points), "a ticket is off the chart"
    out = [
        f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 880 470" font-family="system-ui, sans-serif" font-size="13" fill="#666666">',
        '<rect width="880" height="470" fill="#ffffff"/>',
        '<text x="20" y="28" font-size="16" font-weight="600" fill="#191919">What a ticket made against what its coin did in the same eight weeks</text>',
        f'<text x="20" y="48">{len(points)} tickets on BTC and ETH, result in USDT after costs</text>',
        '<circle cx="26" cy="66" r="4" fill="#257de0"/><text x="36" y="70">struck 2020-2023, when the rules were chosen</text>',
        '<circle cx="336" cy="66" r="4" fill="#f47230"/><text x="346" y="70">struck 2024-2026</text>',
    ]
    for v in range(0, 3001, 1000):
        out.append(f'<path d="M{left} {y(v):.1f}H{left + width}" stroke="{"#9c9c9c" if v == 0 else "#e6e6e6"}"/><text x="{left - 8}" y="{y(v) + 4:.1f}" text-anchor="end">{v:,}</text>')
    for v in range(-50, 151, 50):
        out.append(f'<text x="{x(v):.1f}" y="{top + height + 20}" text-anchor="middle">{v:+}%</text>'.replace("+0%", "0%"))
    out.append(f'<text x="{left + width / 2}" y="{top + height + 42}" text-anchor="middle">change in the price of the coin</text>')
    for later in (False, True):
        for px, py, chosen_after in sorted(points):
            if chosen_after == later:
                out.append(f'<circle cx="{x(px):.1f}" cy="{y(py):.1f}" r="4" fill="{"#f47230" if later else "#257de0"}" stroke="#ffffff"/>')
    out.append(f'<path d="M{left} {y(-250):.1f}H{left + width}" stroke="#666666" stroke-width="1.5" stroke-dasharray="6 4"/>')
    out.append(f'<text x="{left + width}" y="{y(-250) + 17:.1f}" text-anchor="end">the budget: 250 USDT lost</text></svg>')
    Path(path).write_text("\n".join(out) + "\n", encoding="utf-8", newline="\n")
    print(f"\n{path} drawn from {len(points)} tickets that had their eight weeks")


def main(archives, result_path, chart=None):
    result = json.loads(Path(result_path).read_text(encoding="utf-8"))
    orders, tickets, prices = [], [], {}
    for symbol in LOTS:
        rows = list(candles(archives, symbol, result["backtestEnd"] // 10**9))
        prices[symbol] = {closes: price for closes, _, price in rows}
        for total, some in zip((orders, tickets), replay(symbol, rows)):
            total += some
    same = compare(result, orders, tickets)
    describe(tickets)
    by_year(result)
    if chart:
        draw(tickets, prices, chart)
    print("\nthe result is what the rules give" if same else "\nTHE RESULT IS NOT WHAT THE RULES GIVE")
    return 0 if same else 1


if __name__ == "__main__":
    sys.exit(main(*sys.argv[1:]))
