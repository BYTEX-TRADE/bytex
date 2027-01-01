"""Rebuilds a run's money from its fills, funding and transfer requests and compares it with what the engine says.

Nothing here reads the equity file to build a figure. No tolerance: every comparison is exact to 8 places.
"""
from decimal import Decimal

from audit_io import DAY, HOUR, coin_of, iso, money8, window_of

ZERO = Decimal(0)


class Checks:
    def __init__(self):
        self.rows = []

    def add(self, scope, name, ok, detail=""):
        self.rows.append({"scope": scope, "check": name, "ok": bool(ok), "detail": str(detail)[:300]})
        return ok

    @property
    def failed(self):
        return [r for r in self.rows if not r["ok"]]


def venue_of(market):
    return market.split("/")[-2]


def transfer_legs(run):
    """[(due earliest, due latest, venue, amount)] implied by the strategy's transfer_request events."""
    from audit_io import secs
    legs = []
    delay = int(run.payload.get("transferDelayHours", 24)) * HOUR
    for e in run.events:
        if e["type"] != "transfer_request":
            continue
        fields = dict(part.split("=") for part in e["detail"].split())
        t, amount = secs(e["time"]), Decimal(fields["amount"])
        now = (t + 1, t + delay - 1)        # debit: next clock instant after the request
        later = (t + delay, t + delay)      # landing
        legs += [(*now, fields["from"], -amount), (*now, "BRIDGE", amount),
                 (*later, "BRIDGE", -amount), (*later, fields["to"], amount)]
    return legs


def match_charges(run, checks):
    """Every module charge is one leg of a logged request; a leg may only be missing if due after the data."""
    end = window_of(run.config)[1]
    pending = list(run.charges)
    applied, late = [], []
    for low, high, venue, amount in transfer_legs(run):
        hit = next((c for c in pending if low <= c[0] <= high and c[1] == amount), None)
        if hit is None:
            late.append((low, venue, amount))
        else:
            pending.remove(hit)
            applied.append((venue, amount))
    checks.add(run.run_id, "module charges = the legs of the logged transfer requests",
               not pending and all(low > end for low, _, _ in late),
               f"{len(applied)} legs, unmatched charges {len(pending)}, missing legs {len(late)}")
    checks.add(run.run_id, "module charges net to 0", sum(a for _, a in run.charges) == 0,
               sum(a for _, a in run.charges))
    return applied


def reconcile(run, data, checks):
    """Average-cost replay of fills and funding. Returns the figures of the run."""
    fee = {"spot": Decimal(str(run.payload["spotTakerFee"])), "perp": Decimal(str(run.payload["perpTakerFee"]))}
    cash = {name: start for name, (_, start) in run.venues.items()}
    positions, realised, liquidation = {}, {}, set()
    for x in run.result.get("liquidations") or []:
        liquidation.add((x["timestamp"] // 1_000_000_000, x["marketKey"]))
    events = sorted([(f["t"], 0, i, f) for i, f in enumerate(run.fills)]
                    + [(f["t"], 1, i, f) for i, f in enumerate(run.funding)], key=lambda e: e[:3])
    bad_fee, bad_price, bad_fund, price_pnl, funding, commissions = [], [], [], ZERO, ZERO, {}
    for t, kind, _, x in events:
        coin, leg = coin_of(x["market"])
        venue = venue_of(x["market"])
        qty, avg = positions.get(x["market"], (ZERO, ZERO))
        if kind == 1:
            amount = money8(-qty * x["px"] * x["rate"])
            if qty != x["qty"] or amount != x["amount"] or (data and data.funding[coin].get(t) != x["rate"]):
                bad_fund.append((iso(t), coin, str(amount), str(x["amount"])))
            cash[venue] += amount
            funding += amount
            continue
        signed = x["qty"] if x["side"] == "Buy" else -x["qty"]
        if x["commission"] != money8(x["qty"] * x["px"] * fee[leg]):
            bad_fee.append((iso(t), coin, leg))
        if data and (t, x["market"]) not in liquidation:
            bar = data.bars[coin, leg].get(t)
            if bar is None or bar[0] != x["px"]:
                bad_price.append((iso(t), coin, leg, str(x["px"])))
        gain = ZERO
        if qty == 0 or (qty > 0) == (signed > 0):
            avg = x["px"] if qty == 0 else (avg * abs(qty) + x["px"] * x["qty"]) / (abs(qty) + x["qty"])
        else:
            closed = min(x["qty"], abs(qty))
            gain = (x["px"] - avg) * closed * (1 if qty > 0 else -1)
            if x["qty"] > closed:
                avg = x["px"]
        qty += signed
        positions[x["market"]] = (qty, avg if qty else ZERO)
        price_pnl += gain
        commissions[leg] = commissions.get(leg, ZERO) + x["commission"]
        if run.venues[venue][0] == "cash":
            cash[venue] += -signed * x["px"] - x["commission"]
        else:
            cash[venue] += gain - x["commission"]
    for venue, amount in (match_charges(run, checks) if run.charges or not run.unified else []):
        cash[venue] += amount

    checks.add(run.run_id, "every commission = notional x taker rate (8 places)", not bad_fee, bad_fee[:3])
    checks.add(run.run_id, "every funding row = -qty x price x rate on the replayed position", not bad_fund, bad_fund[:3])
    if data:
        checks.add(run.run_id, "every non-forced fill is at that hour's open in the CSVs", not bad_price, bad_price[:3])
    open_positions = {k: str(v[0]) for k, v in positions.items() if v[0]}
    checks.add(run.run_id, "flat at the end (0 residual)", not open_positions, open_positions)

    total_commissions = sum(commissions.values(), ZERO)
    ending = run.start_total + price_pnl + funding - total_commissions
    currency = next(c for c in run.result["currencies"] if c["currency"] == "USDT")
    engine_end = Decimal(currency["endingBalance"])
    residual = money8(ending) - money8(engine_end)
    checks.add(run.run_id, "start + price PnL + funding - commissions + transfers(0) = engine ending balance",
               residual == 0, f"rebuilt {money8(ending)} engine {engine_end} residual {residual:f}")
    checks.add(run.run_id, "sum of rebuilt wallets = rebuilt ending equity", money8(sum(cash.values())) == money8(ending),
               f"{money8(sum(cash.values()))} vs {money8(ending)}")
    checks.add(run.run_id, "equity file ends at the same value", money8(run.equity[-1][1]) == money8(ending),
               f"{run.equity[-1][1]} vs {money8(ending)}")

    finals = {}
    for r in __import__("audit_io").rows(run.dir / "accounts.csv"):
        if r["Currency"] == "USDT":
            finals[r["AccountId"].split("-")[0]] = Decimal(r["Total"])
    for venue in run.venues:
        checks.add(run.run_id, f"wallet {venue}: rebuilt cash = last account state",
                   money8(cash[venue]) == money8(finals.get(venue, ZERO)),
                   f"rebuilt {money8(cash[venue])} account {finals.get(venue)}")

    # Attribution: a commission is split pro rata into exchange fee and the fixed 2 bps of slippage.
    split = {}
    for leg in ("spot", "perp"):
        total = commissions.get(leg, ZERO)
        slip = money8(total * Decimal("0.0002") / fee[leg])
        split[leg + "_fee"], split[leg + "_slippage"] = total - slip, slip
    attribution = {
        "gross_funding": funding, "basis_price_pnl": money8(price_pnl),
        "spot_exchange_fees": split["spot_fee"], "perp_exchange_fees": split["perp_fee"],
        "slippage": split["spot_slippage"] + split["perp_slippage"],
    }
    attribution["net_pnl"] = money8(ending - run.start_total)
    parts = (attribution["gross_funding"] + attribution["basis_price_pnl"] - attribution["spot_exchange_fees"]
             - attribution["perp_exchange_fees"] - attribution["slippage"])
    checks.add(run.run_id, "attribution sums exactly to net PnL", parts == attribution["net_pnl"],
               f"{parts} vs {attribution['net_pnl']}")
    return {"attribution": attribution, "ending_equity": money8(ending), "residual": residual,
            "wallets": {k: money8(v) for k, v in cash.items()}}


def exposure(run):
    """Unmatched quantity between the two legs after all fills of an instant, its size and longest duration."""
    held = {(c, leg): ZERO for c in run.assets for leg in ("spot", "perp")}
    since, out = {}, {c: {"max_unmatched_coins": ZERO, "max_hours": 0} for c in run.assets}
    end = run.equity[-1][0]
    times = sorted({f["t"] for f in run.fills})
    by_time = {}
    for f in run.fills:
        by_time.setdefault(f["t"], []).append(f)
    for t in times:
        for f in by_time[t]:
            held[coin_of(f["market"])] += f["qty"] if f["side"] == "Buy" else -f["qty"]
        for c in run.assets:
            gap = abs(held[c, "spot"] + held[c, "perp"])
            if gap:
                since.setdefault(c, t)
                out[c]["max_unmatched_coins"] = max(out[c]["max_unmatched_coins"], gap)
            elif c in since:
                out[c]["max_hours"] = max(out[c]["max_hours"], (t - since.pop(c)) // HOUR)
    for c, t in since.items():
        out[c]["max_hours"] = max(out[c]["max_hours"], (end - t) // HOUR)
    status = [o["Status"] for o in run.orders]
    return {"per_asset": out, "liquidations": len(run.result.get("liquidations") or []),
            "denied": status.count("Denied"), "rejected": status.count("Rejected"),
            "expired": status.count("Expired"), "fills": len(run.fills)}
