# SPDX-License-Identifier: Apache-2.0
"""Check actual CLI bytes and reconcile both sides against the source CSVs."""
import csv
import hashlib
import json
import re
import sys
from collections import defaultdict
from decimal import Decimal as D
from pathlib import Path

ETH, BTC = ("bx-market:v2/BINANCE/" + s + "USDT-PERP" for s in ("ETH", "BTC"))
YEAR = 1735689600000000000
STEP = 14_400_000_000_000


def check(ok, message):
    if not ok:
        raise ValueError(message)


def stable(data):
    result, n = re.subn(rb'(?m)^  "(runStarted|runFinished|elapsedSeconds)": [^\n]*\n', b"", data)
    check(n == 3, "Unexpected report layout")
    return result


def inputs(market, interval, column):
    symbol = market.split("/")[-1].split("-")[0]
    with open(f"{symbol}-{interval}.csv", encoding="ascii", newline="") as source:
        return {int(r["timestamp"]) * 1_000_000: D(r[column]) for r in csv.DictReader(source)}


def audit(r):
    stats = r["currencies"][0]
    check(r["iterations"] == 13158 and not r["faultedStrategies"] and not r["liquidations"], "Run failed")
    check(all(o["status"] == "filled" for o in r["orders"]), "Incomplete order")
    check(len(r["orders"]) == len(r["fills"]) == 2 * len(r["positions"]), "Fill count")
    closes = {k: inputs(k, "4h", "close") for k in (ETH, BTC)}
    rates = {k: inputs(k, "8h", "rate") for k in (ETH, BTC)}
    fees = defaultdict(D)
    for f in r["fills"]:
        k, t = f["marketKey"], f["eventTime"]
        price, qty = D(f["lastPx"]), D(f["lastQty"])
        tick = D("0.01") if k == ETH else D("0.1")
        check(price == closes[k][t] + (tick if f["side"] == "buy" else -tick), "Unexpected fill price")
        commission = D(f["commission"].split()[0])
        check(f["liquiditySide"] == "taker" and commission == round(price * qty * D("0.0005"), 8), "Fee")
        fees[t] += commission

    groups = defaultdict(dict)
    for p in r["positions"]:
        check(p["side"] == "flat", "Open position")
        groups[p["tsOpened"], p["tsClosed"]][p["marketKey"]] = p
    check(len(groups) * 2 == len(r["positions"]), "Unexpected overlapping positions")
    payments = {(f["marketKey"], f["timestamp"]): f for f in r["funding"]}
    check(len(payments) == len(r["funding"]) > 0, "Duplicate or absent funding")
    pairs, last = [], 0
    for (start, stop), legs in sorted(groups.items()):
        a, b = legs[ETH], legs[BTC]
        check(last < start < stop <= start + 18 * STEP and a["entrySide"] != b["entrySide"], "Unpaired trade")
        check((start < YEAR) == (stop < YEAR), "Split a straddling trade before annual attribution")
        last = stop
        gross, funding, delta = D(0), D(0), D(0)
        for k, leg in legs.items():
            q = D(leg["peakQuantity"]) * (1 if leg["entrySide"] == "long" else -1)
            delta += q * leg["avgPxOpen"]
            gross += q * (leg["avgPxClose"] - leg["avgPxOpen"])
            for t, rate in rates[k].items():
                if start < t < stop and rate:
                    row = payments.pop((k, t))
                    mark = closes[k][t - t % STEP - 1_000_000]
                    check((row["rate"], row["quantity"], row["price"]) == (rate, q, mark), "Funding basis")
                    check(row["amount"] == round(-q * mark * rate, 8), "Funding payment")
                    funding += row["amount"]
        cost = fees[start] + fees[stop]
        check(gross - cost == sum(D(p["realizedPnl"].split()[0]) for p in legs.values()), "Position P&L")
        pairs.append((2024 if stop < YEAR else 2025, a["entrySide"], gross, cost, funding,
                      gross - cost + funding, abs(delta)))
    check(not payments and sum(fees.values()) == stats["totalCommissions"], "Unattributed costs")
    net = sum(p[5] for p in pairs)
    check(stats["startingBalance"] + net == stats["endingBalance"] == r["accounts"][-1]["total"], "Cash")
    print("year ETH pairs wins gross fees funding net")
    for year in (2024, 2025, None):
        for side in ("long", "short", None):
            rows = [p for p in pairs if year in (p[0], None) and side in (p[1], None)]
            print(year or "all", side or "both", len(rows), sum(p[5] > 0 for p in rows),
                  *(sum(p[i] for p in rows) for i in range(2, 6)))
    print("Worst and best pair, max entry imbalance", min(p[5] for p in pairs),
          max(p[5] for p in pairs), max(p[6] for p in pairs))

    cashflows = defaultdict(D)
    for row in r["funding"]:
        cashflows[row["timestamp"]] += row["amount"]
    peak, carry, dd, pct = stats["startingBalance"], D(0), D(0), D(0)
    for point in r["equityCurves"]["USDT"]:
        carry += cashflows.pop(point["timestamp"], 0)
        equity = point["equity"] + carry
        peak = max(peak, equity)
        dd = max(dd, peak - equity)
        pct = max(pct, (peak - equity) * 100 / peak)
    check(not cashflows and equity == stats["endingBalance"], "Funding-adjusted equity")
    print("Including funding, maximum drawdown in USDT and percent", dd, pct)


if __name__ == "__main__":
    if len(sys.argv) not in (3, 4):
        raise SystemExit("Use audit.py first/result.json second/result.json [published/result.json]")
    first, second = (Path(name).read_bytes() for name in sys.argv[1:3])
    print("Raw CLI reports byte-identical", first == second)
    for data in (first, second):
        print("Raw SHA-256", hashlib.sha256(data).hexdigest())
    check(stable(first) == stable(second), "Run difference outside the three wall-clock lines")
    canonical = stable(first).replace(b"\r\n", b"\n")
    print("SHA-256 without wall-clock lines, native EOL", hashlib.sha256(stable(first)).hexdigest())
    print("SHA-256 without wall-clock lines, LF", hashlib.sha256(canonical).hexdigest())
    if len(sys.argv) == 4:
        reference = Path(sys.argv[3]).read_bytes()
        check(canonical == stable(reference).replace(b"\r\n", b"\n"), "Published result differs")
    audit(json.loads(first, parse_float=D))
