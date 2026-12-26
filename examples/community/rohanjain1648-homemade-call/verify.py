"""Works out the whole run again from the rules in README.md, without the Engine, and compares every order.

    python verify.py <archives> <result.json> [payoff.svg]

Python 3.9 or later, standard library only. Exact decimals, like the strategy's. Exits with 1 on any difference.
"""
import json
import statistics
import sys
import zipfile
from collections import deque
from datetime import datetime, timedelta, timezone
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
        self.orders, self.over, self.left, self.ended = 0, False, None, None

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
            leaving = t.coins * price * FEE if t.orders else 0
            if now >= t.struck + DAYS * 86400 or t.premium(price) + leaving >= BUDGET:
                if t.coins:
                    trade(t, now, -t.coins, price)
                t.left, t.ended = price, now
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
        t.left, t.ended = price, now
    return orders, tickets


def main(archives, result_path):
    result = json.loads(Path(result_path).read_text(encoding="utf-8"))
    end = result["backtestEnd"] // 10**9
    mine, tickets = [], []
    for symbol in LOTS:
        orders, struck = replay(symbol, candles(archives, symbol, end))
        mine += orders
        tickets += struck
    theirs = {f["clientOrderId"]: (f["eventTime"] // 10**9, f["side"], Decimal(f["lastQty"]), Decimal(f["lastPx"])) for f in result["fills"]}
    wrong = [o for o in mine if theirs.get(o[1]) != (o[0], *o[2:])]
    print(f"orders: {len(mine)} worked out here, {result['totalOrders']} in the result, {len(result['fills'])} fills, {len(wrong)} different")
    for order in wrong[:5]:
        print("  here", order, "there", theirs.get(order[1]))
    profit = sum(t.cash for t in tickets)
    account = next(c for c in result["currencies"] if c["currency"] == "USDT")
    gap = abs(profit - Decimal(str(account["totalPnl"])))
    print(f"profit: {profit:.2f} USDT here, {account['totalPnl']:.2f} in the result")

    losses = sorted((-t.cash, t) for t in tickets if t.cash < 0) if False else sorted((t.cash for t in tickets))
    print(f"tickets: {len(tickets)}, {sum(t.cash > 0 for t in tickets)} made money, best {losses[-1]:.0f}, worst {losses[0]:.2f}, median {statistics.median(losses):.0f}")
    return 1 if wrong or len(mine) != len(theirs) or gap > Decimal("0.01") else 0


if __name__ == "__main__":
    sys.exit(main(*sys.argv[1:3]))
