"""A minimal exchange for the re-simulation: fills at the next hourly open, fees, funding, margin, transfers.

Behaviour the spec does not fix, taken from the engine's documented semantics: at an instant T the order is
transfers due, bars of T (fills at the open, then the margin check along the bar), funding of T on the position
after the fills, then the strategy at T+1s. Commissions and funding are rounded to 8 places (ties to even),
balances are not. Initial margin uses the average entry price.
"""
from decimal import Context, Decimal, ROUND_HALF_EVEN

from audit_io import HOUR, money8

ZERO = Decimal(0)
# Instrument facts of the study (data manifest): price tick, lot, min notional spot / perp, maintenance rate.
FACTS = {
    "BTC": (Decimal("0.01"), Decimal("0.001"), Decimal(5), Decimal(50), Decimal("0.004")),
    "ETH": (Decimal("0.01"), Decimal("0.001"), Decimal(5), Decimal(20), Decimal("0.004")),
    "SOL": (Decimal("0.0001"), Decimal(1), Decimal(5), Decimal(5), Decimal("0.005")),
}


_WIDE = Context(prec=80, rounding=ROUND_HALF_EVEN)
_LIMIT = 1 << 96


def net(value):
    """Rounds an exact (80-digit) result the way .NET System.Decimal stores it: the largest scale up to 28 whose
    mantissa fits 96 bits, ties to even. The strategy's equity and its Grossman-Zhou ratio depend on these digits."""
    if not value:
        return value
    scale = max(0, min(28, 28 - value.adjusted()))
    while True:
        out = value.quantize(Decimal(1).scaleb(-scale), context=_WIDE)
        if abs(int(out.scaleb(scale, context=_WIDE))) < _LIMIT or scale == 0:
            return out
        scale -= 1


def wide(a, b, op):
    return net(getattr(_WIDE, op)(a, b))


def to_tick(value, tick):
    return (value / tick).quantize(Decimal(1), rounding=ROUND_HALF_EVEN) * tick


class Position:
    def __init__(self):
        self.qty = self.avg = ZERO

    def apply(self, signed, px):
        """Average-cost netting; returns the realised price PnL."""
        if self.qty == 0 or (self.qty > 0) == (signed > 0):
            total = abs(self.qty) + abs(signed)
            if self.qty == 0 or self.avg == px:
                self.avg = px
            else:
                cost = wide(wide(self.avg, abs(self.qty), "multiply"), wide(px, abs(signed), "multiply"), "add")
                self.avg = wide(cost, total, "divide")
            self.qty += signed
            return ZERO
        closed = min(abs(signed), abs(self.qty))
        gain = (px - self.avg) * closed * (1 if self.qty > 0 else -1)
        flipped = abs(signed) > closed
        self.qty += signed
        if flipped:
            self.avg = px
        elif self.qty == 0:
            self.avg = ZERO
        return gain


class Exchange:
    def __init__(self, assets, venues, fees, leverage, funding_settled):
        """venues: {name: (kind, start)}; assets: [(coin, spot venue, perp venue)]; fees: {'spot':, 'perp':}."""
        self.venues, self.fees, self.leverage = venues, fees, leverage
        self.funding_settled = funding_settled
        self.balance = {name: start for name, (_, start) in venues.items()}
        self.positions = {(c, leg): Position() for c, _, _ in assets for leg in ("spot", "perp")}
        self.venue = {(c, leg): (s if leg == "spot" else p) for c, s, p in assets for leg in ("spot", "perp")}
        self.price = {}
        self.closing = {}   # key -> the bar, from the last point of its walk until its next bar (engine _closingBar)
        self.now = 0
        self.orders = []   # {key, side(+1/-1), qty, limit, reduce, sent}
        self.legs = []     # cash legs: {due, venue, amount, done}
        self.fills, self.liquidations, self.expired = [], [], 0
        self.on_liquidation = lambda key, t: None

    # ----- money -----
    def fill(self, t, key, signed, px):
        position, venue = self.positions[key], self.venue[key]
        commission = money8(abs(signed) * px * self.fees[key[1]])
        if signed < 0 and key[1] == "spot" and -signed > position.qty:
            raise SystemExit(f"resimulation: spot short at {t}")
        gain = position.apply(signed, px)
        flow = -signed * px if self.venues[venue][0] == "cash" else gain
        self.balance[venue] += flow - commission
        self.fills.append((t, key[0], key[1], "Buy" if signed > 0 else "Sell", abs(signed), px, commission))

    def cash(self, venue):
        return money8(self.balance.get(venue, ZERO))

    def free(self, venue):
        """Total less order holds (cash) or less the initial margin of open positions (margin)."""
        total, claimed = self.cash(venue), ZERO
        if self.venues[venue][0] == "margin":
            for key, position in self.positions.items():
                if self.venue[key] != venue or not position.qty:
                    continue
                notional = money8(abs(position.qty) * to_tick(position.avg, FACTS[key[0]][0]))
                # A unified venue's spot carries MarginInit 1 (fully funded); perps are bound by the leverage.
                claimed += notional if key[1] == "spot" else money8(notional / self.leverage)
        else:
            claimed = sum((o["qty"] * o["limit"] * (1 + self.fees["spot"]) for o in self.orders
                           if self.venue[o["key"]] == venue and o["side"] > 0 and o["sent"] < self.now), ZERO)  # arrived only
        return total - money8(min(max(claimed, ZERO), max(total, ZERO)))

    def unrealized(self, key, mark=None):
        position = self.positions[key]
        if not position.qty:
            return ZERO
        move = wide(self.price[key] if mark is None else mark, position.avg, "subtract")
        return wide(position.qty, move, "multiply")

    def transfers(self, now):
        for leg in self.legs:
            if not leg["done"] and leg["due"] <= now:
                leg["done"] = True
                self.balance[leg["venue"]] += leg["amount"]
                if leg["amount"] < 0:
                    self.check_margin(leg["venue"], now)

    def pending_debit(self, venue):
        return sum((-l["amount"] for l in self.legs if not l["done"] and l["amount"] < 0 and l["venue"] == venue), ZERO)

    def check_margin(self, venue, t):
        if self.venues[venue][0] != "margin":
            return
        upnl = owed = ZERO
        for key, position in self.positions.items():
            if self.venue[key] == venue and position.qty:
                upnl += self.unrealized(key)
                if key[1] == "perp":
                    owed += money8(abs(position.qty) * to_tick(self.price[key], FACTS[key[0]][0]) * FACTS[key[0]][4])
        if self.balance[venue] + upnl >= owed:
            return
        self.orders = [o for o in self.orders if self.venue[o["key"]] != venue]
        for key, position in self.positions.items():
            if self.venue[key] == venue and position.qty:
                self.liquidations.append((t, key[0], key[1], position.qty, self.price[key]))
                self.fill(t, key, -position.qty, self.forced_price(key, position.qty))
                self.on_liquidation(key, t)

    def forced_price(self, key, held):
        """A forced close is a market order. On an instrument left at its closed bar's close, the engine
        (OrderMatchingEngine.Take) moves it halfway to the high (buy) or to the low (sell), rounded to the tick."""
        price, bar = self.price[key], self.closing.get(key)
        if bar is None or price != bar[3]:
            return price
        _, high, low, close, _ = bar
        offset = max(ZERO, high - close) if held < 0 else min(ZERO, low - close)
        return to_tick(close + offset / 2, FACTS[key[0]][0])

    # ----- market -----
    def bar(self, t, key, bar):
        o, h, l, c, _ = bar
        venue = self.venue[key]
        self.closing.pop(key, None)
        for order in [x for x in self.orders if x["key"] == key]:
            self.orders.remove(order)
            qty = order["qty"]
            if order["reduce"]:
                held = self.positions[key].qty
                qty = min(qty, max(ZERO, -held if order["side"] > 0 else held))
            if not qty:
                continue
            if (order["side"] > 0 and o <= order["limit"]) or (order["side"] < 0 and o >= order["limit"]):
                self.price[key] = o
                self.fill(t, key, order["side"] * qty, o)
            else:
                self.expired += 1
        high_first = h - o < o - l or (h - o == o - l and c < o)
        path = (o, h, l, c) if high_first else (o, l, h, c)
        for i, point in enumerate(path):
            if i + 1 < len(path) and path[i + 1] == point:
                continue  # the engine walks equal consecutive anchors once
            if i == len(path) - 1:
                self.closing[key] = bar
            self.price[key] = point
            self.check_margin(venue, t)

    def funding(self, t, coin, rate):
        key = (coin, "perp")
        position = self.positions[key]
        if not self.funding_settled or not position.qty or not rate or key not in self.price:
            return
        amount = money8(-position.qty * self.price[key] * rate)
        self.balance[self.venue[key]] += amount
        if amount < 0:
            self.check_margin(self.venue[key], t)

    def send(self, key, side, qty, reference, band, reduce):
        tick, lot = FACTS[key[0]][0], FACTS[key[0]][1]
        limit = to_tick(reference * (1 + band if side > 0 else 1 - band), tick)
        self.orders.append({"key": key, "side": side, "qty": qty - qty % lot, "limit": limit, "reduce": reduce, "sent": self.now})
