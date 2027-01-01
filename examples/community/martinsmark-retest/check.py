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


def audit(run):
    # Rebuild spot inventory and USDT from executions without consulting result.json.
    cash, btc, fees = Decimal(100000), Decimal(0), Decimal(0)
    orders = {order["clientOrderId"]: order for order in run["orders"]}
    assert len(orders) == len(run["orders"]) == 58
    filled = dict.fromkeys(orders, Decimal(0))
    for fill in run["fills"]:
        key = fill["clientOrderId"]
        assert orders[key]["side"] == fill["side"]
        signed = {"buy": 1, "sell": -1}[fill["side"]]
        qty, price = Decimal(fill["lastQty"]), Decimal(fill["lastPx"])
        fee, unit = fill["commission"].split()
        assert unit == "USDT" and qty > 0 and price > 0
        filled[key] += qty
        btc += signed * qty
        fees += Decimal(fee)
        cash -= signed * qty * price + Decimal(fee)
        assert btc >= 0 and cash >= 0, fill["tradeId"]
    for key, order in orders.items():
        assert filled[key] == Decimal(order["quantity"]) == Decimal(order["filledQuantity"]), key
    summary = next(c for c in run["currencies"] if c["currency"] == "USDT")
    assert btc == 0 and fees == summary["totalCommissions"]
    assert cash == summary["endingBalance"] and cash - 100000 == summary["totalPnl"]

    # Scan all equity samples, including unrealized changes between trades.
    peak, drawdown = Decimal(100000), Decimal(0)
    curve = run["equityCurves"]["USDT"]
    assert len(curve) == 12000 and curve[-1]["equity"] == cash
    for point in curve:
        peak = max(peak, point["equity"])
        drawdown = max(drawdown, peak - point["equity"])
    assert drawdown == summary["maxDrawdown"]
    print(f"Rebuilt cash {cash}, fees {fees}, drawdown {drawdown} USDT.")


if not __debug__:
    raise SystemExit("Run without -O so verification assertions are active.")
reference = load(Path(__file__).with_name("result.json"))
actual = load(sys.argv[1])
audit(actual)
assert actual == reference, [k for k in actual if actual[k] != reference.get(k)]
assert not actual["faultedStrategies"]
assert len(actual["fills"]) == 77
assert len(actual["positions"]) == 29
assert all(p["entrySide"] == "long" and p["side"] == "flat" for p in actual["positions"])
assert all(o["status"] == "filled" for o in actual["orders"])
assert all(b["createdTime"] > a["tsClosed"] + 12 * 60 * 10**9
           for a, b in zip(actual["positions"], actual["orders"][2::2]))
print("All deterministic fields match. 29 flat positions, 77 fills, cooldown respected.")
