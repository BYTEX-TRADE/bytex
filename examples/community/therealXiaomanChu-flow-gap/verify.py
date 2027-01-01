"""Check one fresh Flow Gap backtest against this entry's unedited BYTEX report."""
import json
import sys
from decimal import Decimal
from pathlib import Path


def report(path):
    data = json.loads(path.read_text(encoding="utf-8"), parse_float=Decimal)
    for key in ("runStarted", "runFinished", "elapsedSeconds"):
        del data[key]
    return data


def check(condition, message):
    if not condition:
        raise ValueError(message)


def verify(actual):
    expected = report(Path(__file__).with_name("result.json"))
    changed = [key for key in expected.keys() | actual.keys() if expected.get(key) != actual.get(key)]
    check(actual == expected, f"Report changed in {sorted(changed)}")
    check(not actual["faultedStrategies"], "Strategy fault")
    fills = actual["fills"]
    check(len(fills) > 0 and len(fills) % 2 == 0, "Expected completed round trips")

    # Reconstruct cash flows from executed quantity and price, independently of the account summary.
    gross = fees = Decimal(0)
    previous_exit = None
    minute = 60 * 10**9
    for buy, sell in zip(fills[::2], fills[1::2]):
        check((buy["side"], sell["side"]) == ("buy", "sell"), "Expected long then flat")
        size = Decimal(buy["lastQty"])
        check(size == Decimal(sell["lastQty"]) == Decimal("0.01"), "Unexpected position size")
        if previous_exit is not None:
            check(buy["eventTime"] - previous_exit >= 15 * minute, "Cooldown or confirmation missing")
        previous_exit = sell["eventTime"]
        check(0 <= previous_exit - buy["eventTime"] <= 30 * minute, "Holding period outside limit")
        gross += size * (Decimal(sell["lastPx"]) - Decimal(buy["lastPx"]))
        for fill in (buy, sell):
            amount, currency = fill["commission"].split()
            check(currency == "USDT", "Expected fees in quote currency")
            fees += Decimal(amount)
    account = next(c for c in actual["currencies"] if c["currency"] == "USDT")
    check(fees == account["totalCommissions"], "Fees do not reconcile")
    check(gross - fees == account["totalPnl"] == account["endingBalance"] - Decimal(10000),
          "Net result does not reconcile")
    print(f"OK: {len(fills)} fills, gross {gross}, fees {fees}, net {gross - fees} USDT")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("Usage: python3 verify.py <fresh result.json>")
    verify(report(Path(sys.argv[1])))
