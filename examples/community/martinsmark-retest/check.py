"""Compare a Bytex replay to the committed run with exact decimal parsing."""
import json
import sys
from decimal import Decimal
from pathlib import Path


def load(path):
    result = json.loads(Path(path).read_text(), parse_float=Decimal)
    for key in ("runStarted", "runFinished", "elapsedSeconds"):
        del result[key]
    return result


reference = load(Path(__file__).with_name("result.json"))
actual = load(sys.argv[1])
assert actual == reference, [k for k in actual if actual[k] != reference.get(k)]
assert not actual["faultedStrategies"]
assert len(actual["fills"]) == 77
assert len(actual["positions"]) == 29
assert all(p["entrySide"] == "long" and p["side"] == "flat" for p in actual["positions"])
assert all(o["status"] == "filled" for o in actual["orders"])
assert all(b["createdTime"] > a["tsClosed"] + 12 * 60 * 10**9
           for a, b in zip(actual["positions"], actual["orders"][2::2]))
print("All deterministic fields match. 29 flat positions, 77 fills, cooldown respected.")
