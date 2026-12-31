"""Independent boundary tests for the entry graph. No Bytex packages required."""

import csv
from decimal import Decimal as D, ROUND_HALF_EVEN
import json
from pathlib import Path
import unittest

DOC = json.loads(Path(__file__).with_name("strategy.json").read_text())
WIRES = {edge["to"]: edge["from"] for edge in DOC["edges"]}
BARS = [(108, 110, 90, 94), (94, 101, 89, 98), (98, 105, 92, 102)]


def oracle(rows):
    a, b, c = rows[-3:]
    mid = (a[1] + a[2]) / D(2)
    return (
        (a[1] - a[2]) * 100 >= a[2]
        and a[0] > a[3]
        and b[2] < a[2]
        and a[3] < b[3] < mid
        and c[2] > b[2]
        and mid < c[3] < a[1]
    )


def graph(rows):
    values = {}
    for node in DOC["nodes"]:
        ident, kind = node["id"], node["type"]
        params = node.get("params", {})
        ins = {
            k.split(":")[1]: values[v]
            for k, v in WIRES.items()
            if k.startswith(ident + ":")
        }

        def put(port, value):
            values[ident + ":" + port] = value

        if kind in ("data.bars", "level.prevBar"):
            if kind == "data.bars":
                put("bars", rows)
            else:
                assert ins["bars"] is rows
            put("ready", True)
            for key, val in zip(
                ("open", "high", "low", "close"), rows[-1 - params.get("back", 0)]
            ):
                put(key, D(val))
        elif kind == "ind.math":
            if params["op"] == "add":
                put("value", ins["a"] + ins["b"])
            else:
                assert params["op"] == "divide"
                put("value", ins["a"] / D(params["value"]))
        elif kind == "ind.distance":
            put("value", (ins["value"] - ins["reference"]) * 100 / ins["reference"])
        elif kind == "cond.compare" and params["op"] == "gte":
            assert params["value"] == {"$param": "minRange"}
            put("out", ins["a"] >= D(DOC["parameters"][0]["value"]))
        elif kind == "cond.compare":
            put(
                "out",
                {"gt": ins["a"] > ins["b"], "lt": ins["a"] < ins["b"]}[params["op"]],
            )
        elif kind == "cond.all":
            put("out", all(ins.values()))
        elif kind == "act.order":
            return ins["trigger"]
        else:
            raise ValueError(kind)
    raise ValueError("No action")


class SignalTests(unittest.TestCase):
    def test_repair(self):
        self.assertTrue(graph(BARS))

    def test_range_threshold(self):
        for high, accepted in [(10100, True), (10099, False)]:
            rows = [
                (10090, high, 10000, 10010),
                (10010, 10045, 9990, 10030),
                (10030, 10090, 10020, 10070),
            ]
            self.assertEqual(graph(rows), accepted)

    def test_boundary_cases(self):
        for i, j, x in [
            (0, 0, 94),
            (1, 2, 90),
            (1, 3, 94),
            (1, 3, 100),
            (2, 2, 89),
            (2, 3, 100),
            (2, 3, 110),
        ]:
            with self.subTest(bar=i, field=j, value=x):
                rows = list(map(list, BARS))
                rows[i][j] = x
                rows[i][1] = max(rows[i][1], rows[i][3])
                self.assertFalse(graph(rows))

    def test_history(self):
        with open("midpoint.csv", encoding="ascii") as stream:
            bars = [
                tuple(D(row[key]) for key in ("open", "high", "low", "close"))
                for row in csv.DictReader(stream)
            ]
        self.assertEqual(len(bars), 16776)
        count = 0
        for i in range(2, len(bars)):
            triple = bars[i - 2 : i + 1]
            actual = graph(triple)
            self.assertEqual(oracle(triple), actual, i)
            count += int(actual)
        print(count, "raw signals before position checks")
        self.assertEqual(count, 29)

    def test_executed_entries(self):
        report = json.loads(
            Path(__file__).with_name("result.json").read_text(), parse_float=D
        )
        self.assertFalse(report["faultedStrategies"])
        self.assertEqual(report["trades"]["openPositions"], 0)
        with open("midpoint.csv", encoding="ascii") as stream:
            rows = list(csv.DictReader(stream))
        by_time = {int(r["timestamp"]) * 1000000: i for i, r in enumerate(rows)}
        buys = [fill for fill in report["fills"] if fill["side"] == "buy"]
        self.assertEqual(len(buys), 29)
        self.assertEqual(len({b["eventTime"] for b in buys}), 29)
        for buy in buys:
            i = by_time[buy["eventTime"]]
            self.assertGreaterEqual(i, 2)
            triple = [
                tuple(D(r[k]) for k in ("open", "high", "low", "close"))
                for r in rows[i - 2 : i + 1]
            ]
            self.assertTrue(oracle(triple))
            # The bar execution model prices a market buy halfway toward the high.
            expected = ((triple[-1][1] + triple[-1][3]) / 2).quantize(
                D("0.01"), rounding=ROUND_HALF_EVEN
            )
            self.assertEqual(D(buy["lastPx"]), expected)
        self.assertEqual(len(report["fills"]), 2 * len(buys))

    def test_cash_and_risk(self):
        report = json.loads(
            Path(__file__).with_name("result.json").read_text(), parse_float=D
        )
        cash = D("100000")
        fees = D("0")
        fills = report["fills"]
        orders = {o["clientOrderId"]: o for o in report["orders"]}
        with open("midpoint.csv", encoding="ascii") as stream:
            closes = {
                int(r["timestamp"]) * 1_000_000: D(r["close"])
                for r in csv.DictReader(stream)
            }
        previous_exit = 0
        for buy, sell in zip(fills[::2], fills[1::2]):
            self.assertEqual([buy["side"], sell["side"]], ["buy", "sell"])
            self.assertGreater(buy["eventTime"], previous_exit)
            # Sizing uses the decision price, before execution costs.
            lots = (cash / 10 / closes[buy["eventTime"]]) // D("0.00001")
            self.assertEqual(D(buy["lastQty"]), lots * D("0.00001"))
            self.assertEqual(buy["lastQty"], sell["lastQty"])
            self.assertGreater(sell["eventTime"], buy["eventTime"])
            previous_exit = sell["eventTime"]
            held = sell["eventTime"] - buy["eventTime"]
            self.assertLessEqual(held, 24 * 3600 * 10**9)
            if orders[sell["clientOrderId"]]["type"] == "market":
                self.assertEqual(held, 24 * 3600 * 10**9)
            for fill, sign in [(buy, -1), (sell, 1)]:
                amount = D(fill["lastQty"]) * D(fill["lastPx"])
                fee, unit = fill["commission"].split()
                self.assertEqual(unit, "USDT")
                self.assertLessEqual(abs(D(fee) - amount * D("0.001")), D("0.00000001"))
                fees += D(fee)
                cash += sign * amount - D(fee)
                self.assertGreaterEqual(cash, 0)
        usdt = next(c for c in report["currencies"] if c["currency"] == "USDT")
        self.assertEqual(cash, usdt["endingBalance"])
        self.assertEqual(fees, usdt["totalCommissions"])
        self.assertEqual(cash - D("100000"), usdt["totalPnl"])


if __name__ == "__main__":
    unittest.main()
