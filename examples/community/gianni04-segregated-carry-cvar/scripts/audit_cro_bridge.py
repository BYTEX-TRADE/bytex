"""Money movements for audit_cro_stress: liquidation fees, the hourly perp wallet rebuild and the bridge delay.

Ex-post, read-only diagnostic of audit_cro_stress, designed after the out-of-sample window had been seen. It is not a
parameter search: nothing is selected or changed on disk. The delay is set in a deep copy of the run's config
(resim_strategy merges the payload over its CONSTANTS), and resimulate.Strategy is swapped for a recording subclass
for the duration of one call. The 24 h run is reproduced against the engine's fills first; if that fails, stop.

Two perp wallets per hour: wallet = cash + unrealised PnL (risk_log perp_wallet); net = wallet less a transfer
already requested out and debited before the next bar's prices (the wallet of risk_log buffer).
"""
import contextlib, copy, io, sys
from decimal import Decimal

sys.dont_write_bytecode = True

import resimulate
from audit_io import DAY, HOUR, coin_of, iso, rows, secs
from resim_strategy import Strategy
from resim_venue import Position

DELAYS = (24, 48, 72)
MMR = 0.004  # same first-tier rate as audit_analysis
PERP_VENUE = "BINANCEPERP"
FEES = (0.0075, 0.01, 0.015)  # assumed scenarios, not a verified Binance tariff


# ----- liquidation fee -----
def net_pnl(run):
    usdt = next(c for c in run.result["currencies"] if c["currency"] == "USDT")
    return float(Decimal(usdt["endingBalance"]) - Decimal(usdt["startingBalance"]))


# ----- 1. liquidation fee -----
def liquidations(run):
    """One row per liquidated position: quantity and forced fill price from fills.csv."""
    out = []
    for r in rows(run.dir / "liquidations.csv"):
        t, market = secs(r["Timestamp"]), r["MarketKey"]
        fill = next(f for f in run.fills if f["t"] == t and f["market"] == market and f["side"] == "Buy")
        out.append({"t": t, "coin": coin_of(market)[0], "qty": float(fill["qty"]), "fill_px": float(fill["px"]),
                    "mark_px": float(r["Price"]), "commission": float(fill["commission"]),
                    "equity_logged": float(r["Equity"]), "notional": float(fill["qty"] * fill["px"])})
    return out


def fee_scenarios(events, net01, net02, rates=FEES):
    total = sum(e["notional"] for e in events)
    out = {"net_01": net01, "net_02": net02, "liquidated_notional": total, "positions": len(events),
           "events": len({e["t"] for e in events}), "breakeven_rate": (net02 - net01) / total if total else None,
           "scenarios": []}
    for rate in rates:
        fees = [rate * e["notional"] for e in events]
        out["scenarios"].append({"rate": rate, "fees": fees, "fee_total": sum(fees), "net_02": net02 - sum(fees),
                                 "gap_02_minus_01": net02 - sum(fees) - net01})
    return out


# ----- wallet reconstruction -----
def transfer_flows(run):
    """[(time, amount, requested)] on the perp wallet: debit at the first charge after the request, credit +24 h."""
    delay, out = 24 * HOUR, []
    charges = sorted(run.charges)
    for e in run.events:
        if e["type"] != "transfer_request":
            continue
        words = dict(w.split("=") for w in e["detail"].split())
        t, amount = secs(e["time"]), Decimal(words["amount"])
        if words["from"] == PERP_VENUE:
            due = next((c for c, a in charges if c >= t and a == -amount), None)
            if due is not None:
                out.append((due, -amount, t))
        elif words["to"] == PERP_VENUE:
            if any(c == t + delay and a == amount for c, a in charges):
                out.append((t + delay, amount, t))
    return out


def flows(run):
    """Time-ordered (time, order, kind, ...) records that change the perp wallet or any position."""
    out = [(f["t"], 0, "fill", coin_of(f["market"]), f) for f in run.fills]
    out += [(f["t"], 1, "cash", None, f["amount"]) for f in run.funding]
    out += [(t, 2, "cash", None, a) for t, a, _ in transfer_flows(run)]
    return sorted(out, key=lambda x: (x[0], x[1]))


def hourly_book(run, data):
    """{hour: book} from the first risk row: fills up to T and transfers up to T+1s, valued at the closes of T."""
    keys = [(c, leg) for c in run.assets for leg in ("spot", "perp")]
    positions = {k: Position() for k in keys}
    cash = run.venues[PERP_VENUE][1]
    closes, out, i = {}, {}, 0
    pending, moves = flows(run), transfer_flows(run)
    stamps = sorted(set().union(*(data.bars[k] for k in keys)))
    start = secs(run.risk[0]["time"])
    for t in stamps:
        for k in keys:
            bar = data.bars[k].get(t)
            if bar:
                closes[k] = bar[3]
        while i < len(pending) and pending[i][0] <= t + 1:
            _, _, kind, key, item = pending[i]
            i += 1
            if kind == "cash":
                cash += item
                continue
            signed = item["qty"] if item["side"] == "Buy" else -item["qty"]
            gain = positions[key].apply(signed, item["px"])
            if key[1] == "perp":
                cash += gain - item["commission"]
        if t < start:
            continue
        upnl = notional = spot = avg = Decimal(0)
        perps = {}
        for c in run.assets:
            p = positions[c, "perp"]
            if p.qty:
                upnl += p.qty * (closes[c, "perp"] - p.avg)
                notional += -p.qty * closes[c, "perp"]
                avg += -p.qty * p.avg
                perps[c] = float(-p.qty * closes[c, "perp"])
            if positions[c, "spot"].qty:
                spot += positions[c, "spot"].qty * closes[c, "spot"]
        leaving = sum((-a for due, a, asked in moves if a < 0 and asked <= t + 1 < due), Decimal(0))
        out[t] = {"wallet": float(cash + upnl), "net": float(cash + upnl - leaving), "notional": float(notional),
                  "spot": float(spot), "entry": float(avg), "perps": perps}
    return out


def reconcile(run, book):
    """Largest gaps against risk_log (wallet, buffer, equity split) and accounts.csv (perp cash)."""
    wallet_gap = buffer_gap = split_gap = 0.0
    n_rows = n_buffer = 0
    for r in run.risk:
        h = book.get(secs(r["time"]))
        if h is None:
            continue
        n_rows += 1
        wallet_gap = max(wallet_gap, abs(h["wallet"] - float(r["perp_wallet"])))
        parts = sum(float(r[k]) for k in ("spot_wallet", "perp_wallet", "bridge"))
        split_gap = max(split_gap, abs(float(r["equity"]) - parts))
        if r["buffer"] and h["notional"] > 0:
            n_buffer += 1
            buffer_gap = max(buffer_gap, abs(h["net"] / h["notional"] - MMR - float(r["buffer"])))
    totals = {secs(r["Timestamp"]): float(r["Total"]) for r in rows(run.dir / "accounts.csv")
              if r["AccountId"].startswith(PERP_VENUE) and r["Currency"] == "USDT"}
    cash, i, account_gap, pending = float(run.venues[PERP_VENUE][1]), 0, 0.0, flows(run)
    positions = {}
    for t in sorted(totals):
        while i < len(pending) and pending[i][0] <= t:
            _, _, kind, key, item = pending[i]
            i += 1
            if kind == "cash":
                cash += float(item)
            elif key[1] == "perp":
                p = positions.setdefault(key, Position())
                signed = item["qty"] if item["side"] == "Buy" else -item["qty"]
                cash += float(p.apply(signed, item["px"]) - item["commission"])
        account_gap = max(account_gap, abs(cash - totals[t]))
    return {"risk_rows": n_rows, "perp_wallet_max_gap": wallet_gap, "buffer_rows": n_buffer,
            "buffer_max_gap": buffer_gap, "equity_split_max_gap": split_gap,
            "accounts_rows": len(totals), "accounts_cash_max_gap": account_gap}


# ----- bridge delay -----


class Recorder(Strategy):
    """Same rules; only records the perp wallet after each hourly dispatch and the reductions sent by the trim."""

    def __init__(self, *args):
        super().__init__(*args)
        self.hours, self.trims, self.requests = {}, 0, 0

    def dispatch(self, t):
        super().dispatch(t)
        wallet = self.x.cash(self.perp_venue) - self.x.pending_debit(self.perp_venue) + self.upnl("perp")
        notional = sum((self.qty(i, "perp") * a.perp for i, a in enumerate(self.assets)), Decimal(0))
        self.hours[t] = (float(wallet), float(notional))

    def trim(self, *args):
        before = len(self.x.orders)
        super().trim(*args)
        self.trims += (len(self.x.orders) - before) // 2  # one spot and one perp order per trimmed asset

    def transfer(self, *args):
        before = len(self.x.legs)
        super().transfer(*args)
        self.requests += len(self.x.legs) > before


def simulate(config, folders, delay):
    changed = copy.deepcopy(config)
    changed["strategies"][0]["payload"]["transferDelayHours"] = delay
    original = resimulate.Strategy
    resimulate.Strategy = Recorder
    try:
        return resimulate.simulate(changed, folders)
    finally:
        resimulate.Strategy = original


def final_equity(exchange):
    cash = sum(exchange.balance.values(), Decimal(0))
    return cash + sum((exchange.unrealized(k) for k, p in exchange.positions.items() if p.qty), Decimal(0))


def analyse(run, folders, jumps):
    """jumps: {hour: J} of the same run rebuilt from its files, to cross-check the 24 h re-simulation."""
    out = {"delays": {}}
    for delay in DELAYS:
        exchange, strategy = simulate(run.config, folders, delay)
        series = {t: (w / n - MMR) / (1 + MMR) for t, (w, n) in strategy.hours.items() if n > 0}
        if delay == 24:
            log = io.StringIO()
            with contextlib.redirect_stdout(log):
                matched = resimulate.compare(run, exchange, strategy)
            common = series.keys() & jumps.keys()
            out["reproduction"] = {
                "matched": matched,
                "log": log.getvalue().strip(),
                "trims_resim": strategy.trims,
                "trims_event_log": sum(e["type"] == "lar_trim" for e in run.events),
                "j_hours_common": len(common),
                "j_hours_only_one_side": len(series.keys() ^ jumps.keys()),
                "j_max_gap": max((abs(series[t] - jumps[t]) for t in common), default=None),
            }
            if not matched:
                return out
        worst = min(series, key=series.get) if series else None
        out["delays"][str(delay)] = {
            "liquidated_positions": len(exchange.liquidations),
            "net_pnl": float(final_equity(exchange) - run.start_total),
            "lar_trims": strategy.trims,
            "transfer_requests": strategy.requests,
            "min_j": series[worst] if worst else None,
            "min_j_at": iso(worst) if worst else None,
        }
    return out
