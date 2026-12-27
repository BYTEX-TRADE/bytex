"""Reconcile every flat USDT ledger and check the CLI recovery report."""
import csv
import json
import sys
from decimal import Decimal as D
from pathlib import Path


if not __debug__:
    raise RuntimeError("Enable assertions")


def read(path):
    return json.loads(Path(path).read_text(), parse_float=D)


runs = read("runs.json")
assert len(runs) == 28
with open("comparison.csv", "w", newline="") as output:
    table = csv.writer(output, lineterminator="\n")
    table.writerow("scenario guard candidates blocks exits orders fills fees_USDT net_pct max_drawdown_USDT".split())
    for baseline, guarded in zip(runs[::2], runs[1::2]):
        assert not baseline["guard"] and guarded["guard"]
        assert baseline["input"] == guarded["input"]
        assert baseline["scenario"] == guarded["scenario"]
        assert all(a | {"Action": b["Action"]} == b for a, b in zip(
            baseline["Decisions"], guarded["Decisions"], strict=True))
        for row in (baseline, guarded):
            cash, btc, fees = D(10000), D(0), D(0)
            for fill in row["fills"]:
                qty = fill["quantity"] * (1 if fill["side"] == "Buy" else -1)
                fee = abs(qty) * fill["price"] / 1000
                assert fee == fill["fee"]
                btc += qty
                cash -= qty * fill["price"] + fee
                fees += fee
                assert btc in (0, D("0.01"))
            assert btc == 0 and cash == row["EndingBalance"] and fees == row["TotalCommissions"]
            actions = [d["Action"] for d in row["Decisions"]]
            table.writerow([row["scenario"], row["guard"], sum(d["Candidate"] for d in row["Decisions"]),
                            actions.count("block"), actions.count("exit"), row["TotalOrders"], len(row["fills"]),
                            fees, row["ReturnPercent"], row["MaxDrawdown"]])

recovery = next(r for r in runs if r["scenario"] == "recovery" and r["guard"])
report = read(sys.argv[1] if len(sys.argv) > 1 else "result.json")
assert not report["faultedStrategies"] and report["totalOrders"] == recovery["TotalOrders"]
stats = next(c for c in report["currencies"] if c["currency"] == "USDT")
for key in ("EndingBalance", "TotalCommissions", "ReturnPercent", "MaxDrawdown"):
    assert stats[key[0].lower() + key[1:]] == recovery[key]
for f, g in zip(report["fills"], recovery["fills"], strict=True):
    assert f["side"] == g["side"].lower() and D(f["lastPx"]) == g["price"]
    assert D(f["lastQty"]) == g["quantity"] and f["eventTime"] == g["second"] * 10**9
print("28 ledgers reconciled, CLI recovery matched")
