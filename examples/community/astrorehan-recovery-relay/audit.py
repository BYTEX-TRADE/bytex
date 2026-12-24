"""Reconstruct each run independently and write a compact review table."""
import csv
from datetime import datetime, timezone
from decimal import Decimal as D
import json
import sys
from reference import ATOM, Period, stamp
from scenarios import EX, CASES, configuration


def read(path):
    report = json.loads(path.read_text(), parse_float=D)
    for key in ("runStarted", "runFinished", "elapsedSeconds"):
        del report[key]
    return report


def check(case):
    config = configuration(case)
    settings = config["strategies"][0]["payload"]
    symbols = [s.split("/")[2][:-4] for s in settings["series"]]
    initial = D(config["venues"][0]["startingBalances"][0].split()[0])
    period = Period(symbols, stamp(config["start"]), stamp(config["end"]))
    cash, dd, fees, bounded, trades, marks = period.ledger(
        settings["window"], D(str(settings["budget"])), settings["lagHours"], settings["rule"],
        D(str(settings["fraction"])), D(".003" if case == "fees" else ".001"), initial, True)
    folder = EX / "obj" / case / "recovery-relay"
    report = read(folder / "result.json")
    if case in ("sample", "repeat", "reverse"):
        assert report == read(EX / "result.json"), case
    assert not report["faultedStrategies"] and not report["participation"]["boundedFills"] and not bounded
    assert len(trades) == report["totalOrders"] == len(report["fills"]), (case, len(trades), len(report["fills"]))
    for item, expected in zip(report["fills"], trades):
        actual = (item["eventTime"] // 10**6, item["marketKey"].split("/")[-1][:-4], item["side"],
                  D(item["lastQty"]), D(item["lastPx"]), D(item["commission"].split()[0]))
        assert actual == expected and item["eventTime"] == expected[0] * 10**6, (case, actual, expected)
    curve = report["equityCurves"]["USDT"]
    assert len(curve) == len(period.times) == len(marks)
    for t, expected, point in zip(period.times, marks, curve):
        assert point["timestamp"] == t * 10**6 and abs(point["equity"] - expected) <= ATOM, (case, t, expected, point)
    quote = next(c for c in report["currencies"] if c["currency"] == "USDT")
    assert quote["endingBalance"] == cash and quote["totalCommissions"] == fees
    assert abs(dd - quote["maxDrawdownPercent"]) < D(".000001")
    assert all(c["endingBalance"] == 0 for c in report["currencies"] if c is not quote)
    if case in ("full", "depth", "transfer", "later"):
        ledger = []
        for opening, closing in zip(trades[::2], trades[1::2]):
            entry, symbol, side, size, px, fee = opening
            exit_time, sold, action, qty, end_px, end_fee = closing
            assert symbol == sold and size == qty and side == "buy" and action == "sell"
            pnl = size * (end_px - px) - fee - end_fee
            ledger.append([symbol, utc(entry), utc(exit_time), size, px, end_px, fee + end_fee, pnl])
        assert sum(r[-1] for r in ledger) == cash - initial
        with (EX / "obj" / (case + "-trades.csv")).open("w", newline="") as out:
            writer = csv.writer(out, lineterminator="\n")
            writer.writerow(["asset", "entry_utc", "exit_utc", "size", "entry_px", "exit_px", "fees_usdt", "net_usdt"])
            writer.writerows(ledger)
    return [case, len(marks), len(trades), f"{cash:.8f}", f"{(cash / initial - 1)*100:.6f}",
            f"{dd:.6f}", f"{fees:.8f}"]


def utc(t):
    return datetime.fromtimestamp(t // 1000, timezone.utc).isoformat()


if __name__ == "__main__":
    if not __debug__:
        raise RuntimeError("Run with assertions enabled")
    with (EX / "obj/engine.csv").open("w", newline="") as out:
        writer = csv.writer(out, lineterminator="\n")
        writer.writerow(["case", "marks", "fills", "end_usdt", "return_pct", "max_dd_pct", "fees_usdt"])
        for name in sys.argv[1:] or CASES:
            result = check(name)
            print(*result, flush=True)
            writer.writerow(result)
