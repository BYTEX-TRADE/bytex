"""Independent decimal arithmetic oracle; consumes the generated trade CSV, not engine bars."""
import csv
import json
from decimal import Decimal as D
from pathlib import Path

ROOT = Path(__file__).resolve().parent
START = 1735689600000000000
END = 1735690460000000000
MINUTE = 60_000_000_000
THRESHOLD = D(5)

def read_csv(name):
    with (ROOT / name).open(newline="", encoding="utf-8-sig") as f:
        return list(csv.DictReader(f))

def summarize(ticks, event):
    prices = [D(t["price"]) for t in ticks]
    return (event, event, prices[0], max(prices), min(prices), prices[-1],
            sum(D(t["size"]) for t in ticks))

trades = read_csv("trades.csv")
roundtrip = read_csv("archive-roundtrip.csv")
def canonical_trade(t):
    return (t["id"], int(t["eventNs"]), int(t["createdNs"]), D(t["price"]), D(t["size"]), t["side"])
assert list(map(canonical_trade, trades)) == list(map(canonical_trade, roundtrip)), "Archive changed records/order"
assert [t["id"] for t in trades] == (ROOT / "observed-trade-order.txt").read_text().splitlines()
assert all(int(t["eventNs"]) == int(t["createdNs"]) for t in trades)
assert len({t["id"] for t in trades}) == len(trades)

expected = {"A": [], "B": []}
partials = {}
for boundary in range(START + MINUTE, END + 1, MINUTE):
    bucket = [t for t in trades if boundary - MINUTE <= int(t["eventNs"]) < boundary]
    if bucket:
        expected["A"].append(summarize(bucket, boundary))
tail_a = [t for t in trades if int(t["eventNs"]) >= START + ((END-START)//MINUTE)*MINUTE]
partials["A"] = {"count": len(tail_a), "volume": str(sum(D(t["size"]) for t in tail_a)), "ids": [t["id"] for t in tail_a]}
bucket = []
flow = D(0)
overshoots = []
for t in trades:
    bucket.append(t)
    flow += D(t["size"]) * (1 if t["side"] == "Buyer" else -1)
    if abs(flow) >= THRESHOLD:
        expected["B"].append(summarize(bucket, int(t["eventNs"])))
        if abs(flow) > THRESHOLD:
            overshoots.append({"id": t["id"], "flow": str(flow), "volume": str(sum(D(x["size"]) for x in bucket))})
        flow = D(0)
        bucket = []
partials["B"] = {"count": len(bucket), "volume": str(sum(D(t["size"]) for t in bucket)), "signedFlow": str(flow), "ids": [t["id"] for t in bucket]}

actual = {"A": [], "B": []}
for t in read_csv("actual-bars.csv"):
    actual[t["series"]].append((int(t["eventNs"]), int(t["createdNs"]), *(D(t[k]) for k in ("open", "high", "low", "close", "volume"))))
report = {"tradeCount": len(trades), "archiveAndReplayOrder": True, "partials": partials, "overshoots": overshoots, "variants": {}}
for variant in expected:
    exp, got = expected[variant], actual[variant]
    spans = [(exp[i][0] - exp[i-2][0])/1e9 for i in range(2, len(exp))]
    report["variants"][variant] = {
        "expectedBars": len(exp), "actualBars": len(got), "exactMatch": exp == got,
        "expectedVolume": str(sum(b[-1] for b in exp)), "actualVolume": str(sum(b[-1] for b in got)),
        "barsPerMinute": len(got)/((END-START)/MINUTE),
        "threeBarCloseSpanSeconds": {"min": min(spans), "max": max(spans), "mean": sum(spans)/len(spans)},
        "mismatches": [{"index": i, "expected": list(map(str,e)), "actual": list(map(str,a))} for i,(e,a) in enumerate(zip(exp,got)) if e!=a]
    }
with (ROOT / "expected-bars.csv").open("w", newline="") as f:
    writer = csv.writer(f)
    writer.writerow(["series","eventNs","createdNs","open","high","low","close","volume"])
    for variant, rows in expected.items():
        writer.writerows((variant, *row) for row in rows)
(ROOT / "aggregation-verification.json").write_text(json.dumps(report, indent=2))
print(json.dumps(report, indent=2))
assert all(report["variants"][v]["exactMatch"] for v in expected)
