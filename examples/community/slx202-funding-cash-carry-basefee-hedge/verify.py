"""Audit the published run and, optionally, compare fresh CLI result files byte for byte."""
import csv
import hashlib
import json
import re
import sys
from decimal import Decimal as D
from pathlib import Path

if not __debug__:
    raise RuntimeError("Run without -O so checks are enabled.")

HERE = Path(__file__).resolve().parent
DATA = Path(sys.argv[1])
SAVED = HERE / "result.json"
CLOCKS = re.compile(rb'(?m)^  "(?:runStarted|runFinished|elapsedSeconds)": [^\r\n]+\r?\n')


def replay_bytes(path):
    # Keep every other byte, including ordering, whitespace and decimal scale.
    stripped, count = CLOCKS.subn(b"", path.read_bytes())
    assert count == 3
    return stripped


reference = replay_bytes(SAVED)
print("Replay SHA-256", hashlib.sha256(reference).hexdigest())
previous = None
for path in map(Path, sys.argv[2:]):
    actual = replay_bytes(path)
    if previous is not None:
        assert actual == previous, f"Local replay bytes changed in {path}"
    previous = actual
    if actual != reference:
        # System.Text.Json indents with the host newline. Keep the local repeat check strict.
        assert actual.replace(b"\r\n", b"\n") == reference.replace(b"\r\n", b"\n"), path
        print(path, "host newline differs from published report")
    else:
        print(path, "all replay bytes match", "raw file identical:", path.read_bytes() == SAVED.read_bytes())

r = json.loads(SAVED.read_bytes(), parse_float=D)
assert not r["faultedStrategies"] and not r.get("faultedModules") and not r["liquidations"]
assert r["trades"]["openPositions"] == 0 and len(r["fills"]) >= 25
assert all(p["side"] == "flat" and D(p["quantity"]) == 0 for p in r["positions"])
usdt = next(c for c in r["currencies"] if c["currency"] == "USDT")
pnl = usdt["endingBalance"] - usdt["startingBalance"]
print("Fills", len(r["fills"]), "closed", r["trades"]["closedPositions"], "net USDT", pnl)


def rows(name):
    with (DATA / name).open(newline="", encoding="ascii") as f:
        yield from csv.DictReader(f)


def series(file, column="close"):
    return {int(x["timestamp"]) * 1_000_000: D(x[column]) for x in rows(file)}


spot_marks = series("binance-spot-ETHUSDT-1h-2025.csv")
perp_marks = series("binance-usdm-ETHUSDT-1h-2025.csv")
rates = series("binance-usdm-ETHUSDT-funding-2025.csv", "rate")
assert len(spot_marks) == len(perp_marks) == 8760 and len(rates) == 1095
assert r["iterations"] == 2 * 8760 + 1095
assert all(o["status"] == "filled" and o["timeInForce"] == "fok" for o in r["orders"])
assert len(r["orders"]) == len(r["fills"])

# Replay a self-financing book. Base fees change units, quote fees change cash.
# Swap synthetic cash offsets the signed marked swap position, with zero net cost at entry.
fills = {}
for f in r["fills"]:
    fills.setdefault(f["eventTime"], []).append(f)
payments = {x["timestamp"]: x for x in r["funding"]}
assert len(payments) == len(r["funding"])
cash = peak = D(100000)
base = swap = max_delta = drawdown = dd_pct = D(0)
fees = base_paid = base_value = turnover = net_funding = slip = D(0)
trailing = []
trades = []
settled = 0
for t in sorted(spot_marks.keys() | rates.keys()):
    if t in spot_marks:
        s, p = spot_marks[t], perp_marks[t]
    if t in rates:
        trailing.append(rates[t])
        if swap and rates[t]:
            event = payments[t]
            amount = (-swap * rates[t] * p).quantize(D("0.00000001"))
            assert (swap, rates[t], p, amount) == tuple(event[k] for k in ("quantity", "rate", "price", "amount"))
            cash += amount
            net_funding += amount
            settled += 1
    if t in fills:
        pair = fills[t]
        assert len(pair) == 2 and pair[0]["marketKey"].endswith("/BINANCE/ETHUSDT")
        assert pair[1]["marketKey"].endswith("/BINANCEUSDM/ETHUSDT-PERP")
        if not base:
            assert len(trailing) >= 9 and min(trailing[-3:]) > 0
            assert sum(trailing[-9:]) * 3 * 18 > 9 * D("0.0034")
            start_cash = cash
        for leg, mark in zip(pair, (s, p)):
            sign = 1 if leg["side"] == "buy" else -1
            q, px = D(leg["lastQty"]), D(leg["lastPx"])
            assert leg["liquiditySide"] == "taker" and sign * (px - mark) == D("0.01")
            fee, unit = leg["commission"].split()
            fee = D(fee)
            cash -= sign * q * px
            turnover += q * px
            slip += q * D("0.01")
            if unit == "ETH":
                assert fee == q * D("0.001")
                base += sign * q - fee
                base_paid += fee
                base_value += fee * px
            else:
                assert unit == "USDT" and fee == (q * px * D("0.0005")).quantize(D("0.00000001"))
                swap += sign * q
                cash -= fee
                fees += fee
        assert base >= 0 and swap <= 0 and abs(base + swap) <= D("0.0005")
        max_delta = max(max_delta, abs(base + swap))
        if not base:
            trades.append(cash - start_cash)
    equity = cash + (base * s + swap * p if base or swap else 0)
    peak = max(peak, equity)
    drawdown = max(drawdown, peak - equity)
    dd_pct = max(dd_pct, 100 * (peak - equity) / peak)

assert settled == len(payments) and not base and not swap
assert sum(trades) == pnl == cash - 100000
assert abs(usdt["totalPnl"] - base_value - pnl) < D("0.0000001")
assert fees == usdt["totalCommissions"]
assert base_paid == next(c["totalCommissions"] for c in r["currencies"] if c["currency"] == "ETH")
print("Gross funding", sum(e["amount"] for e in payments.values() if e["amount"] > 0),
      "paid", sum(e["amount"] for e in payments.values() if e["amount"] < 0), "net", net_funding)
print("Swap fees", fees, "base paid", base_paid, "base fee at fills", base_value)
print("Trading excluding fees", pnl + fees + base_value - net_funding, "one-tick cost", slip)
print("Gross turnover", turnover, "max absolute hedged delta", max_delta)
print("Marked wallet drawdown", drawdown, "USDT", dd_pct, "%")
print("One additional bp on every fill, fixed trades", pnl - turnover / 10000)
print("Round trips (USDT)", [str(x) for x in trades])
