"""The strategy rules of SPEC_CARRY, re-implemented. Spot long and perp short are positive quantities.

Points the spec leaves open, or words differently, are marked "SPEC?".
"""
from decimal import Decimal, ROUND_CEILING, ROUND_FLOOR, ROUND_HALF_EVEN

from audit_io import DAY, HOUR
from resim_venue import FACTS, ZERO, to_tick, wide

ONE = Decimal(1)
# Fixed rules of the spec that are not members of the run's payload.
CONSTANTS = {"openBand": Decimal("0.01"), "reduceBand": Decimal("0.10"), "larRestore": Decimal("1.25"),
             "excursionDays": 3, "riskWindowDays": 365, "minHistoryDays": 60, "basisLimit": Decimal("0.01"),
             "drawdownLimit": Decimal("0.05"), "unifiedCap": Decimal("0.90"), "leverage": Decimal(20),
             "cooldownHours": 24, "transferDelayHours": 24, "transferThreshold": Decimal("0.05")}
DECIMALS = ("alpha", "kappa", "entryMultiple", "deadband", "spotTakerFee", "perpTakerFee")


def lattice(value, step, up=False):
    return (value / step).to_integral_value(rounding=ROUND_CEILING if up else ROUND_FLOOR) * step


def tail(values, confidence=Decimal("0.99")):
    """(VaR, expected shortfall) of losses: k = ceil(n a); ES = ((k - n a) x_k + sum of the worse) / (n (1 - a))."""
    x = sorted(values)
    n = len(x)
    if not n:
        return ZERO, ZERO
    k = min(max(int((n * confidence).to_integral_value(rounding=ROUND_CEILING)), 1), n)
    total = (k - n * confidence) * x[k - 1] + sum(x[k:], ZERO)
    return x[k - 1], total / (n * (ONE - confidence))


class Asset:
    def __init__(self, coin):
        self.coin = coin
        self.spot_t = self.perp_t = None
        self.spot = self.perp = ZERO
        self.spot_traded = self.perp_traded = False
        self.funding, self.marks, self.pending = [], {}, []
        self.returns, self.excursions = {}, {}
        self.cooldown = 0


class Strategy:
    def __init__(self, payload, coins, exchange, spot_venue, perp_venue, start, end):
        self.c = {**CONSTANTS, **{k: v for k, v in payload.items() if k != "assets"}}
        for key in DECIMALS:
            self.c[key] = Decimal(str(self.c[key]))
        self.x, self.spot_venue, self.perp_venue = exchange, spot_venue, perp_venue
        self.assets = [Asset(c) for c in coins]
        self.start, self.end = start, end
        self.first = None
        self.peak = ZERO
        self.daily_equity, self.cvar_up = [], None
        exchange.on_liquidation = self.liquidated

    def liquidated(self, key, t):
        for a in self.assets:
            if a.coin == key[0]:
                a.cooldown = t + self.c["cooldownHours"] * HOUR

    def index(self, coin):
        return next(i for i, a in enumerate(self.assets) if a.coin == coin)

    # ----- observations -----
    def on_bar(self, t, coin, leg, bar):
        a = self.assets[self.index(coin)]
        if leg == "spot":
            a.spot_t, a.spot, a.spot_traded = t, bar[3], bar[4] > 0
        else:
            a.perp_t, a.perp, a.perp_traded = t, bar[3], bar[4] > 0
            for e in a.pending:
                if e[0] < t <= e[0] + self.c["excursionDays"] * DAY:
                    e[2] = max(e[2], bar[1])
        if self.first is None:
            self.first = t

    def on_funding(self, t, coin, rate):
        self.assets[self.index(coin)].funding.append((t, rate))

    @staticmethod
    def funding_sum(a, low, high):
        total = ZERO
        for t, rate in reversed(a.funding):
            if t <= low:
                break
            if t <= high:
                total += rate
        return total

    def sample(self, t):
        """Every 8 h: 1-day hedged return (basis + funding) and completed h-day upside excursions of the perp."""
        oldest = t - self.c["riskWindowDays"] * DAY
        horizon = self.c["excursionDays"] * DAY
        for a in self.assets:
            for e in [e for e in a.pending if t >= e[0] + horizon]:
                if e[2] > 0:
                    a.excursions[e[0]] = e[2] / e[1] - 1
                a.pending.remove(e)
            if a.perp_t == t:
                a.pending.append([t, a.perp, ZERO])
            if a.spot_t == t and a.perp_t == t:
                prior = a.marks.get(t - DAY)
                if prior:
                    a.returns[t] = ((a.spot - prior[0] - (a.perp - prior[1])) / prior[0]
                                    + self.funding_sum(a, t + 1 - DAY, t + 1))
                a.marks[t] = (a.spot, a.perp)
            a.marks = {k: v for k, v in a.marks.items() if k >= t - DAY}
            a.returns = {k: v for k, v in a.returns.items() if k > oldest}
            a.excursions = {k: v for k, v in a.excursions.items() if k > oldest}
        self.cvar_up = None

    def excursion(self, i):
        if self.cvar_up is None:
            self.cvar_up = [max(ZERO, tail(a.excursions.values())[1]) if a.excursions else None for a in self.assets]
        return self.cvar_up[i]

    def losses(self, book):
        """book: [(asset index, notional)]; only instants where every asset of the book has a sample."""
        series = [(n, self.assets[i].returns) for i, n in book]
        if not series:
            return []
        shared = [t for t in series[0][1] if all(t in r for _, r in series[1:])]
        return [sum((-n * r[t] for n, r in series), ZERO) for t in shared]

    # ----- wallets, valued at the last closes -----
    def qty(self, i, leg):
        q = self.x.positions[self.assets[i].coin, leg].qty
        return q if leg == "spot" else -q

    def upnl(self, leg):
        total = ZERO
        for a in self.assets:
            total = wide(total, self.x.unrealized((a.coin, leg), a.spot if leg == "spot" else a.perp), "add")
        return total

    def spot_wallet(self):
        return self.x.cash(self.spot_venue) + sum((self.qty(i, "spot") * a.spot for i, a in enumerate(self.assets)), ZERO)

    def equity(self):
        if self.c["unified"]:
            return wide(wide(self.x.cash(self.perp_venue), self.upnl("perp"), "add"), self.upnl("spot"), "add")
        total = wide(self.spot_wallet(), self.x.cash(self.perp_venue), "add")
        return wide(wide(total, self.upnl("perp"), "add"), self.x.cash("BRIDGE"), "add")

    def perp_book(self, equity, quantity):
        """(wallet equity, maintenance, notional, notional-weighted CVaR99 of the upside excursion)."""
        wallet = equity if self.c["unified"] else (
            self.x.cash(self.perp_venue) - self.x.pending_debit(self.perp_venue) + self.upnl("perp"))
        maintenance = notional = weighted = ZERO
        for i, a in enumerate(self.assets):
            n = quantity[i] * a.perp
            notional += n
            maintenance += n * FACTS[a.coin][4]
            weighted += n * (self.excursion(i) or ZERO)
        return wallet, maintenance, notional, weighted / notional if notional > 0 else ZERO

    # ----- orders -----
    def held(self, i):
        return min(self.qty(i, "spot"), self.qty(i, "perp"))

    def reduce(self, i, quantity, locked, target):
        a = self.assets[i]
        if quantity <= 0:
            return
        locked[i] = True
        target[i] = self.held(i) - quantity
        self.x.send((a.coin, "spot"), -1, quantity, a.spot, self.c["reduceBand"], True)
        self.x.send((a.coin, "perp"), 1, quantity, a.perp, self.c["reduceBand"], True)

    def open(self, i, raw, locked, target):
        a = self.assets[i]
        tick, lot, min_spot, min_perp, _ = FACTS[a.coin]
        q = lattice(raw, lot)
        band = self.c["openBand"]
        if q <= 0 or q * a.spot * (1 + band) < min_spot or q * a.perp * (1 - band) < min_perp:
            return ZERO
        reserved = q * to_tick(a.spot * (1 + band), tick) * (1 + self.c["spotTakerFee"]) + Decimal("0.01")
        locked[i] = True
        target[i] = self.held(i) + q
        self.x.send((a.coin, "spot"), 1, q, a.spot, band, False)
        self.x.send((a.coin, "perp"), -1, q, a.perp, band, False)
        return reserved

    # ----- the hourly dispatch at T+1s -----
    def dispatch(self, t):
        c, n = self.c, len(self.assets)
        now = self.x.now = t + 1
        if t // HOUR % 8 == 0:
            self.sample(t)
        fresh = [a.spot_t == t and a.perp_t == t for a in self.assets]
        # A missing bar cancels the pair's working orders; what is still working locks the asset.
        self.x.orders = [o for o in self.x.orders if fresh[self.index(o["key"][0])]]
        locked = [any(o["key"][0] == a.coin for o in self.x.orders) for a in self.assets]
        target = [self.held(i) for i in range(n)]
        equity = self.equity()
        # The peak ratchets only when every held leg has a bar at this stamp with volume (zero-volume and missing bars).
        if all((not self.qty(i, "spot") or (a.spot_t == t and a.spot_traded))
               and (not self.qty(i, "perp") or (a.perp_t == t and a.perp_traded)) for i, a in enumerate(self.assets)):
            self.peak = max(self.peak, equity)
        if self.x.legs and all(leg["done"] for leg in self.x.legs):
            self.x.legs.clear()
        for i, a in enumerate(self.assets):  # reconcile unequal legs
            gap = self.qty(i, "spot") - self.qty(i, "perp")
            if not gap or locked[i]:
                continue
            locked[i] = True
            if gap > 0 and a.spot_t == t:
                self.x.send((a.coin, "spot"), -1, gap, a.spot, c["reduceBand"], True)
            elif gap < 0 and a.perp_t == t:
                self.x.send((a.coin, "perp"), 1, -gap, a.perp, c["reduceBand"], True)
        trading = t >= self.first - HOUR + c["minHistoryDays"] * DAY and (self.start is None or t >= self.start)
        flattening = self.end is not None and t >= self.end
        reserved = ZERO
        if flattening:
            for i in range(n):
                if self.held(i) > 0 and not locked[i] and fresh[i]:
                    self.reduce(i, self.held(i), locked, target)
        else:
            if c["lar"]:
                self.trim(equity, fresh, locked, target)
            if trading and t // HOUR % 8 == 0:
                reserved = self.decide(now, equity, fresh, locked, target)
        if trading and t // HOUR % 24 == 0:
            if not c["unified"] and not flattening:
                self.transfer(now, equity, reserved, target)
            self.daily_equity.append((t, equity))

    def trim(self, equity, fresh, locked, target):
        c = self.c
        perp = [self.qty(i, "perp") for i in range(len(self.assets))]
        wallet, maintenance, notional, up = self.perp_book(equity, perp)
        if notional <= 0 or (wallet - maintenance) / notional >= c["kappa"] * up:
            return
        need = c["larRestore"] * c["kappa"] * up * notional + maintenance
        denominator = need - notional * c["perpTakerFee"]
        fraction = ZERO if need <= wallet else ONE if denominator <= 0 else min(max((need - wallet) / denominator, ZERO), ONE)
        for i, a in enumerate(self.assets):
            held = self.held(i)
            if held > 0 and not locked[i] and fresh[i]:
                self.reduce(i, min(held, lattice(held * fraction, FACTS[a.coin][1], up=True)), locked, target)

    def decide(self, now, equity, fresh, locked, target):
        c, n = self.c, len(self.assets)
        days = c["lookbackDays"]
        phi = [self.funding_sum(a, now - days * DAY, now) / days for a in self.assets]
        cost = 2 * (c["spotTakerFee"] + c["perpTakerFee"])
        keep, passes = [], [False] * n
        for i, a in enumerate(self.assets):
            held = self.held(i)
            if held > 0 and phi[i] < 0:
                if not locked[i] and fresh[i]:
                    self.reduce(i, held, locked, target)
                continue
            if fresh[i] and a.returns:
                if c["entryMultiple"] == 0:
                    signal = phi[i] > 0
                else:  # SPEC? phi > 0 also required (implementation clarification)
                    signal = phi[i] > 0 and (phi[i] * c["horizonDays"] + (a.perp - a.spot) / a.spot
                                             > c["entryMultiple"] * cost)
                passes[i] = signal and (held > 0 or now >= a.cooldown)
            if held > 0 or passes[i]:
                keep.append(i)
        if not keep:
            return ZERO
        cvar = [tail(self.losses([(i, ONE)]))[1] for i in keep]
        scores = [ONE if c["weights"] == "equal" else max(phi[i], ZERO) / max(v, Decimal("0.0001"))
                  for i, v in zip(keep, cvar)]
        total = sum(scores, ZERO)
        weight = [s / total if total > 0 else ONE / len(keep) for s in scores]
        gz = ONE
        if c["gz"]:
            limit = c["drawdownLimit"]
            # SPEC item 18: the ratio is rounded to 12 places, so equity at the peak gives exactly 1.
            floor = wide(ONE - limit, self.peak, "multiply")
            ratio = ZERO if self.peak <= 0 else wide(wide(equity, floor, "subtract"),
                                                    wide(limit, self.peak, "multiply"), "divide")
            gz = min(max(ratio.quantize(Decimal("1e-12"), rounding=ROUND_HALF_EVEN), ZERO), ONE)
        alpha_cap = (c["unifiedCap"] if c["unified"] else c["alpha"]) * equity
        bar_cap = None
        if c["basisRisk"]:
            losses = self.losses(list(zip(keep, weight)))
            unit = tail(losses)[1]
            bar_cap = ZERO if not losses else None if unit <= 0 else c["basisLimit"] * equity / unit
        cap = gz * alpha_cap if bar_cap is None else min(gz * alpha_cap, bar_cap)
        current = [self.held(i) * self.assets[i].spot for i in range(n)]
        deadband = c["deadband"] * equity
        kept = sum((current[i] for i in keep), ZERO)
        caps = [] if bar_cap is None else [bar_cap]
        if gz < 1 and (gz == 0 or (1 - gz) * alpha_cap > deadband):
            caps.append(gz * alpha_cap)
        # SPEC? the deadband of a reduction is tested on the total notional, then applied pro rata.
        if caps and kept > min(caps) and (min(caps) == 0 or kept - min(caps) > deadband):
            limit = min(caps)
            for i in keep:
                held = self.held(i)
                if held > 0 and not locked[i] and fresh[i]:
                    excess = current[i] - current[i] * limit / kept
                    q = held if limit == 0 else min(held, lattice(excess / self.assets[i].spot,
                                                                  FACTS[self.assets[i].coin][1], up=True))
                    self.reduce(i, q, locked, target)
            return ZERO
        delta = [ZERO] * n
        for k, i in enumerate(keep):
            want = weight[k] * cap - current[i]
            if passes[i] and not locked[i] and want > deadband and (not c["lar"] or self.excursion(i) is not None):
                delta[i] = want
        self.size(equity, delta, cap - sum(current, ZERO))
        reserved = ZERO
        for i in range(n):
            if delta[i] > deadband:
                reserved += self.open(i, delta[i] / self.assets[i].spot, locked, target)
        return reserved

    def size(self, equity, delta, room):
        """Scale the upsizes to the alpha room, free cash at the limit price, initial margin and LaR restore level."""
        c, x = self.c, self.x
        total = sum(delta, ZERO)
        if total <= 0:
            return
        scale = min(ONE, max(ZERO, room) / total)
        limit, initial = 1 + c["openBand"], ONE / c["leverage"]
        at_limit = sum((delta[i] / a.spot * to_tick(a.spot * limit, FACTS[a.coin][0])
                        for i, a in enumerate(self.assets) if delta[i] > 0), ZERO)
        if c["unified"]:
            scale = min(scale, max(ZERO, x.free(self.perp_venue))
                        / (at_limit * (1 + c["spotTakerFee"]) + total * limit * (initial + c["perpTakerFee"])))
        else:  # SPEC? 1 USDT kept back for the venue's rounding of fees
            cash = max(ZERO, x.free(self.spot_venue) - x.pending_debit(self.spot_venue) - 1)
            scale = min(scale, cash / (at_limit * (1 + c["spotTakerFee"])))
            margin = max(ZERO, x.free(self.perp_venue) - x.pending_debit(self.perp_venue))
            scale = min(scale, margin / (total * limit * (initial + c["perpTakerFee"])))
        if c["lar"]:
            perp = [self.qty(i, "perp") for i in range(len(self.assets))]
            wallet, maintenance, _, _ = self.perp_book(equity, perp)
            headroom, needed = wallet - maintenance, ZERO
            for i, a in enumerate(self.assets):
                per = c["larRestore"] * c["kappa"] * (self.excursion(i) or ZERO)
                headroom -= perp[i] * a.perp * per
                needed += delta[i] * a.perp / a.spot * (per + FACTS[a.coin][4] + c["perpTakerFee"])
            scale = min(scale, max(ZERO, headroom) / needed if needed > 0 else ZERO)
        for i in range(len(delta)):
            delta[i] *= scale

    def transfer(self, now, equity, reserved, target):
        c, x = self.c, self.x
        if x.legs:
            return
        deviation = self.spot_wallet() - c["alpha"] * equity
        if abs(deviation) <= c["transferThreshold"] * equity:
            return
        from_spot = deviation > 0
        if from_spot:
            amount = min(deviation, x.free(self.spot_venue) - reserved)
            if x.cash(self.perp_venue) + self.upnl("perp") + amount <= 0:
                return  # spec v2 item 16: spot never refills a perp wallet that would still be bankrupt
        else:
            wallet, maintenance, notional, up = self.perp_book(equity, target)
            loss = max(ZERO, -self.upnl("perp"))
            amount = min(-deviation, x.cash(self.perp_venue) - notional / c["leverage"] - loss)
            amount = min(amount, x.free(self.perp_venue) - loss)
            if c["lar"] and notional > 0:  # SPEC? restore level 1.25 kappa, the spec says "LaR still holds"
                amount = min(amount, wallet - maintenance - notional * c["larRestore"] * c["kappa"] * up)
        amount = lattice(amount, Decimal("0.01"))
        if amount <= 0:
            return
        source, destination = (self.spot_venue, self.perp_venue) if from_spot else (self.perp_venue, self.spot_venue)
        landing = now + c["transferDelayHours"] * HOUR
        for due, venue, value in ((now, source, -amount), (now, "BRIDGE", amount),
                                  (landing, "BRIDGE", -amount), (landing, destination, amount)):
            x.legs.append({"due": due, "venue": venue, "amount": value, "done": False})
