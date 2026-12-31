"""Independent checks on one BYTEX result.json of DepthWedge (standard library only, used by verify_backtest.py).

Money, prices and sizes are Decimal. The engine rounds USDT to 8 decimals, half to even:
  commission      = round8(round8(qty * price) * rate)
  funding payment = round8(-signed quantity * price * rate)
USDT amounts are compared with zero tolerance. A check that fails is reported as it is; nothing is adjusted.
"""
import datetime as dt
from decimal import ROUND_HALF_EVEN, Decimal, getcontext

getcontext().prec = 50

SEC = 1_000_000_000
MINUTE = 60 * SEC
DAY = 86_400 * SEC
FIRST_ENTRY = 15 * MINUTE
LAST_ENTRY = (23 * 60 + 30) * MINUTE
FLATTEN = (23 * 60 + 50) * MINUTE
ZERO = Decimal(0)
QUANTUM = Decimal("0.00000001")
YEARS = {"is": (2023,), "oos": (2024, 2025, 2026)}


class Checks:
    def __init__(self):
        self.results = []

    def add(self, scope, name, ok, detail=""):
        self.results.append((scope, name, bool(ok), str(detail)))
        return bool(ok)

    def none(self, scope, name, problems):
        """Passes when the list of problems is empty; shows the count and the first three."""
        detail = f"{len(problems)} problem(s): " + "; ".join(map(str, problems[:3])) if problems else ""
        return self.add(scope, name, not problems, detail)

    @property
    def failed(self):
        return [r for r in self.results if not r[2]]


def round8(value):
    return value.quantize(QUANTUM, rounding=ROUND_HALF_EVEN)


def money(value):
    """"12.5 USDT", 12.5 or Decimal to Decimal; refuses another currency."""
    if isinstance(value, str) and " " in value:
        value, currency = value.split(" ", 1)
        if currency != "USDT":
            raise ValueError(f"unexpected currency {currency}")
    return Decimal(str(value))


def day_of(ns):
    """Day of a 30 s grid stamp: D 24:00 still belongs to D."""
    return dt.date(1970, 1, 1) + dt.timedelta(days=(ns - 1) // DAY)


def time_of_day(ns):
    return (ns - 1) % DAY + 1


def stamp(ns):
    return dt.datetime.fromtimestamp(ns // SEC, dt.timezone.utc).strftime("%Y-%m-%d %H:%M:%S")


def load_fills(result):
    fills = []
    for row in result["fills"]:
        qty = Decimal(str(row["lastQty"]))
        buy = str(row["side"]).lower() == "buy"
        fills.append({"order": row["clientOrderId"], "ns": int(row["eventTime"]), "qty": qty,
                      "signed": qty if buy else -qty, "price": Decimal(str(row["lastPx"])),
                      "fee": money(row["commission"]), "maker": str(row["liquiditySide"]).lower() == "maker"})
    return fills


class RoundTrip:
    def __init__(self, fill):
        self.opened, self.closed = fill["ns"], None
        self.side = 1 if fill["signed"] > 0 else -1
        self.signed = self.peak = self.cash = self.fees = self.funding = ZERO
        self.entry_orders, self.exit_orders = [], []

    @property
    def pnl(self):
        """Net of fees and funding; only meaningful once closed (cash flow is then the price PnL, exactly)."""
        return self.cash - self.fees + self.funding

    def apply(self, fill):
        opening = self.signed == 0 or (self.signed > 0) == (fill["signed"] > 0)
        if not opening and fill["qty"] > abs(self.signed):
            raise ValueError(f"fill of {fill['order']} at {stamp(fill['ns'])} flips the position")
        fill["opening"] = opening
        (self.entry_orders if opening else self.exit_orders).append(fill["order"])
        self.signed += fill["signed"]
        self.peak = max(self.peak, abs(self.signed))
        self.cash -= fill["signed"] * fill["price"]
        self.fees += fill["fee"]
        if self.signed == 0:
            self.closed = fill["ns"]


def replay(fills, funding_rows):
    """Round trips rebuilt from the fills. A funding payment at t is settled before the fills stamped t."""
    trips, current, quantity_at, k = [], None, {}, 0
    rows = sorted(funding_rows, key=lambda r: r["ns"])

    def settle(upto):
        nonlocal k
        while k < len(rows) and (upto is None or rows[k]["ns"] <= upto):
            quantity_at[rows[k]["ns"]] = current.signed if current else ZERO
            if current:
                current.funding += rows[k]["amount"]
            k += 1

    for fill in sorted(fills, key=lambda f: f["ns"]):  # stable: engine order within one stamp
        settle(fill["ns"])
        if current is None:
            current = RoundTrip(fill)
            trips.append(current)
        current.apply(fill)
        if current.closed is not None:
            current = None
    settle(None)
    return trips, quantity_at


def held_at(trips, ns):
    """Signed position at ns from fills strictly before ns."""
    for trip in trips:
        if trip.opened < ns and (trip.closed is None or ns <= trip.closed):
            return trip.side
    return 0


def drawdown(curve, start):
    peak, worst = start, ZERO
    for equity in curve:
        peak = max(peak, equity)
        worst = max(worst, peak - equity)
    return worst


def cancelled_entries(orders, entry_ids, ttl_minutes):
    """What result.json alone says about cancelled maker entries. It does not carry the reason of a cancel, so
    'other' is only an upper bound on the QueueShield cancels (it also holds reversed, clock and gap cancels)."""
    entries = sorted((o for o in orders if o["clientOrderId"] in entry_ids), key=lambda o: int(o["createdTime"]))
    counts = {"submitted": len(entries), "cancelled": 0, "repegged": 0, "ttlAge": 0, "other": 0, "partlyFilled": 0}
    chain_start = None
    for i, order in enumerate(entries):
        created, ended = int(order["createdTime"]), int(order["tsLast"])
        chain_start = created if chain_start is None else chain_start
        following = entries[i + 1] if i + 1 < len(entries) else None
        repegged = following is not None and 0 <= int(following["createdTime"]) - ended <= SEC // 1000
        if str(order["status"]).lower() == "canceled":
            counts["cancelled"] += 1
            if Decimal(str(order["filledQuantity"])) > 0:
                counts["partlyFilled"] += 1
            elif repegged:
                counts["repegged"] += 1
            elif ended - chain_start >= ttl_minutes * MINUTE:
                counts["ttlAge"] += 1
            else:
                counts["other"] += 1
        if not repegged:
            chain_start = None
    return counts


def audit(checks, scope, result, ctx):
    """ctx: entry_mode, ttl_minutes, latency_ns, maker, taker, price_increment, size_increment, start, max_entries,
    vault, days (set of sampled dates), funding {ns: rate}. Returns (round trips, facts) or None."""
    try:
        return _audit(checks, scope, result, ctx)
    except Exception as error:  # noqa: BLE001 - a broken input is a failed check, never a silent pass
        checks.add(scope, "audit completed", False, f"{type(error).__name__}: {error}")
        return None


def _audit(checks, scope, result, ctx):
    start, latency = ctx["start"], ctx["latency_ns"]
    faults = result.get("faultedStrategies")
    checks.add(scope, "no faulted strategy", faults == [], faults)
    checks.add(scope, "no liquidation", result.get("liquidations") == [], str(result.get("liquidations"))[:200])
    missing = [k for k in ("simulation", "applied") if "bookDepth" not in (result.get(k) or [])]
    checks.add(scope, "bookDepth in simulation and applied", not missing, f"missing from {missing}" if missing else "")

    fills = load_fills(result)
    orders = {o["clientOrderId"]: o for o in result["orders"]}
    checks.none(scope, "fills on price and size increments",
                [f"{stamp(f['ns'])}: {f['qty']} @ {f['price']}" for f in fills
                 if f["qty"] <= 0 or f["price"] % ctx["price_increment"] or f["qty"] % ctx["size_increment"]])
    problems = []
    for f in fills:
        expected = round8(round8(f["qty"] * f["price"]) * (ctx["maker"] if f["maker"] else ctx["taker"]))
        if f["fee"] != expected:
            problems.append(f"{stamp(f['ns'])}: charged {f['fee']}, expected {expected}")
    checks.none(scope, "commissions = fills x fee rate", problems)

    filled = {}
    for f in fills:
        filled[f["order"]] = filled.get(f["order"], ZERO) + f["qty"]
    problems = [f"fill of unknown order {key}" for key in filled if key not in orders]
    problems += [f"{key}: order says {o['filledQuantity']}, fills {filled.get(key, ZERO)}"
                 for key, o in orders.items() if Decimal(str(o["filledQuantity"])) != filled.get(key, ZERO)]
    if result["totalOrders"] != len(orders):
        problems.append(f"totalOrders {result['totalOrders']}, {len(orders)} distinct orders")
    checks.none(scope, "orders agree with their fills", problems)

    rows = [{"ns": int(r["timestamp"]), "rate": Decimal(str(r["rate"])), "qty": Decimal(str(r["quantity"])),
             "price": Decimal(str(r["price"])), "amount": money(r["amount"])} for r in result["funding"]]
    try:
        trips, quantity_at = replay(fills, rows)
    except ValueError as error:
        checks.add(scope, "one position at a time, never a flip", False, error)
        return None
    entry_ids = {key for t in trips for key in t.entry_orders}
    entry_ids |= {key for key, o in orders.items() if str(o["type"]).lower() == "limit"}

    problems = [f"{stamp(t.opened)}: entered by {len(set(t.entry_orders))} orders"
                for t in trips if len(set(t.entry_orders)) != 1]
    exit_ids = {key for t in trips for key in t.exit_orders}
    problems += [f"{key} both opens and closes" for key in entry_ids & exit_ids]
    checks.none(scope, "one position at a time, never a flip", problems)

    working = sorted((int(orders[k]["createdTime"]), int(orders[k]["tsLast"]), k) for k in entry_ids if k in orders)
    problems = [f"{b[2]} sent while {a[2]} still works" for a, b in zip(working, working[1:]) if b[0] < a[1]]
    for created, _, key in working:
        problems += [f"{key} sent inside the position opened {stamp(t.opened)}" for t in trips
                     if key not in t.entry_orders and t.opened < created and (t.closed is None or created < t.closed)]
    checks.none(scope, "one working entry at most, none while in a position", problems)

    reported = sorted((int(p["tsOpened"]), int(p["tsClosed"] or 0), str(p["entrySide"]).lower(),
                       Decimal(str(p["peakQuantity"])), money(p["realizedPnl"])) for p in result["positions"])
    rebuilt = sorted((t.opened, t.closed or 0, "long" if t.side > 0 else "short", t.peak,
                      round8(t.cash - t.fees)) for t in trips)
    problems = [f"reported {a} rebuilt {b}" for a, b in zip(reported, rebuilt) if a != b]
    if len(reported) != len(rebuilt):
        problems.append(f"{len(reported)} positions reported, {len(rebuilt)} rebuilt")
    checks.none(scope, "positions = positions rebuilt from raw fills", problems)

    checks.none(scope, "flat at the end of every day",
                [f"opened {stamp(t.opened)}, closed {stamp(t.closed) if t.closed else 'never'}" for t in trips
                 if t.closed is None or day_of(t.opened) != day_of(t.closed)])

    entry_orders = [orders[k] for k in entry_ids if k in orders]
    checks.none(scope, "entry orders created within 00:15-23:30 plus latency",
                [f"{o['clientOrderId']} at {stamp(int(o['createdTime']))}" for o in entry_orders
                 if not FIRST_ENTRY <= time_of_day(int(o["createdTime"])) <= LAST_ENTRY + latency + SEC // 1000])
    checks.none(scope, "after 23:50 only the reducing market flatten fills",
                [f"{stamp(f['ns'])} {f['order']}" for f in fills if time_of_day(f["ns"]) > FLATTEN
                 and (f["opening"] or str(orders.get(f["order"], {}).get("type")).lower() != "market")])

    per_day = {}
    for t in trips:
        per_day[day_of(t.opened)] = per_day.get(day_of(t.opened), 0) + 1
    checks.none(scope, "at most 6 entries per day",
                [f"{d}: {n}" for d, n in per_day.items() if n > ctx["max_entries"]])

    want_maker = ctx["entry_mode"] == "postOnly"
    want_type = "limit" if want_maker else "market"
    problems = [f"{o['clientOrderId']}: {o['type']} entry" for o in entry_orders
                if str(o["type"]).lower() != want_type]
    problems += [f"{stamp(f['ns'])}: {'taker' if not f['maker'] else 'maker'} entry fill" for f in fills
                 if f["opening"] and f["maker"] != want_maker]
    checks.none(scope, "entries match the entry mode (maker unless taker run)", problems)

    active = {day_of(f["ns"]) for f in fills} | {day_of(int(o["createdTime"])) for o in orders.values()}
    bad = [str(d) for d in sorted(active) if d.day != 1 or d.year not in YEARS[ctx["vault"]] or d not in ctx["days"]]
    limit = 12 * len(YEARS[ctx["vault"]])
    if len(active) > limit or len(ctx["days"]) > limit:
        bad.append(f"{len(active)} trading days, {len(ctx['days'])} sampled days, limit {limit}")
    checks.none(scope, "trading days are sampled first-of-month days of the vault", bad)

    problems, seen = [], set()
    for row in rows:
        held = quantity_at.get(row["ns"], ZERO)
        expected = round8(-held * row["price"] * row["rate"])
        if row["ns"] in seen:
            problems.append(f"{stamp(row['ns'])}: paid twice")
        seen.add(row["ns"])
        if ctx["funding"].get(row["ns"]) != row["rate"]:
            problems.append(f"{stamp(row['ns'])}: rate {row['rate']}, data {ctx['funding'].get(row['ns'])}")
        if held == 0 or row["qty"] != held or row["amount"] != expected:
            problems.append(f"{stamp(row['ns'])}: qty {row['qty']}/{held}, amount {row['amount']}/{expected}")
    checks.none(scope, "funding = -position x price x rate, rates from the data", problems)
    checks.none(scope, "no funding time missed while holding a position",
                [stamp(ns) for ns, rate in ctx["funding"].items() if rate and held_at(trips, ns) and ns not in seen])

    totals = check_totals(checks, scope, result, ctx, trips, fills, rows, start)
    facts = {"orders": len(orders), "fills": len(fills), "roundTrips": len(trips), **totals,
             "cancelledEntries": cancelled_entries(list(orders.values()), entry_ids, ctx["ttl_minutes"]),
             "exitReasons": {}}
    for p in result["positions"]:
        reason = str(p.get("exitReason"))
        facts["exitReasons"][reason] = facts["exitReasons"].get(reason, 0) + 1
    return trips, facts


def check_totals(checks, scope, result, ctx, trips, fills, rows, start):
    stats = result["currencies"][0]
    fees = sum((f["fee"] for f in fills), ZERO)
    funding = sum((r["amount"] for r in rows), ZERO)
    position_pnl = -sum((f["signed"] * f["price"] for f in fills), ZERO)
    end = money(stats["endingBalance"])
    balance = start + position_pnl - fees + funding
    checks.add(scope, "starting balance", money(stats["startingBalance"]) == start, stats["startingBalance"])
    checks.add(scope, "accounting: start + price PnL - fees + funding = final balance", round8(balance) == end
               and balance == end, f"{start} + {position_pnl} - {fees} + {funding} = {balance}, engine {end}")
    wanted = {"realizedPnl": end - start, "unrealizedPnl": ZERO, "totalPnl": end - start, "totalCommissions": fees}
    checks.none(scope, "reported PnL and commissions match the fills",
                [f"{k}: {stats[k]} vs {v}" for k, v in wanted.items() if money(stats[k]) != v])
    accounts = result["accounts"]
    checks.add(scope, "last account row = final balance", bool(accounts) and money(accounts[-1]["total"]) == end,
               accounts[-1]["total"] if accounts else "no account row")
    curve = [money(p["equity"]) for p in result["equityCurves"]["USDT"]]
    checks.add(scope, "equity curve ends at the final balance", bool(curve) and curve[-1] == end,
               curve[-1] if curve else "empty")
    worst = drawdown(curve, start)
    checks.add(scope, "max drawdown = recomputed from the equity curve", money(stats["maxDrawdown"]) == worst,
               f"reported {stats['maxDrawdown']}, recomputed {worst}")
    return {"endingBalance": end, "netPnl": end - start, "fees": fees, "funding": funding, "maxDrawdown": worst,
            "grossPricePnl": position_pnl}
