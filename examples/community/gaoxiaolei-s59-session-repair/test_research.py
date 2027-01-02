import unittest
from decimal import Decimal as D
import research as r


class Checks(unittest.TestCase):
    def test_grid(self):
        self.assertEqual(len(set(r.GRID)), 60)
        for key in r.GRID:
            d, n, s = key
            doc = r.strategy("BTC", key)
            self.assertEqual([D(p["value"]) for p in doc["parameters"]], [-D(d)/10, n])
            exit_rule = next(p["params"] for p in doc["nodes"] if p["id"] == "protect")
            self.assertEqual(D(exit_rule["stop"]["offset"]["value"]), D(s)/10)
            self.assertEqual(D(exit_rule["target"]["value"]), D(s)/5)

    def test_years(self):
        self.assertEqual(r.count("BTC", 2023), 364*1440)
        self.assertEqual(r.count("SOL", 2023), 363*1440)
        self.assertEqual(r.count("ETH", 2024), 366*1440)
        self.assertEqual(r.count("BTC", 2026), 334*1440)

    def test_selection(self):
        rows = {(y, k): (0, 1) for y in r.YEARS for k in r.GRID}
        rows[2026, r.BASE] = (999, 0)
        self.assertEqual(r.pick(rows, 2026), r.GRID[0])
        rows[2024, r.FIRST] = (1, 0)
        self.assertEqual(r.pick(rows, 2026), r.FIRST)


    def test_ledger(self):
        acct = dict(totalPnl=D("-1112.24342039"), endingBalance=D("98887.75657962"))
        r.reconcile(acct, D("-1112.24342039"), D("-1112.2434203821"))
        with self.assertRaises(ValueError):
            r.reconcile(acct, D("-1112.24342039"), D("-1112.24342039"))

    def test_daily(self):
        p = dict(TsOpened="2025-01-02T04", TsClosed="2025-01-02T05", Side="Flat", RealizedPnl="1.3 USDT")
        self.assertEqual(r.daily([p]), {"2025-01-02": D("1.3")})
        with self.assertRaises(ValueError):
            r.daily([p, p])

    def test_pair(self):
        self.assertEqual(r.paired({1: -7, 2: 1}, {2: -3}), (1, 1, 7, -4))
        with self.assertRaises(ValueError):
            r.paired({}, {2: 3})

    def test_streak(self):
        bars = [(997, 1001), (999, 1000), (999, 1002)]
        self.assertEqual(r.longest(1000, bars), 1)
        self.assertEqual(r.longest(1000, [(999, 1001)]*3), 0)


    def test_reset_at_equality_and_midnight(self):
        rows = [(60000, 1000, 997, 1001), (120000, 1000, 999, 1000),
                (180000, 1000, 999, 1001), (240000, 1000, 999, 1001),
                (300000, 1000, 999, 1001), (86460000, 1000, 998, 1001)]
        hits = r.signals(rows)
        self.assertEqual(hits[3, 3], [300000])
        self.assertEqual(hits[2, 1], [60000, 86460000])
        self.assertEqual(hits[4, 1], [])

    def test_at_cutoff(self):
        bars = [(m*60000, 1000, 996, 1002) for m in (958, 959, 960, 961)]
        self.assertEqual(r.signals(bars)[3, 3], [57600000])
        self.assertFalse(r.signals(bars)[3, 4])

    def test_ties(self):
        scores = {(y, k): (0, 1) for y in r.YEARS for k in r.GRID}
        scores[2022, r.GRID[0]] = 0, 2
        self.assertEqual(r.pick(scores, 2024), r.GRID[1])


    def test_variants(self):
        for sym, qty in (("BTC", "0.05"), ("ETH", "1"), ("SOL", "20")):
            doc = r.strategy(sym, r.BASE, "atr")
            nodes = {n["id"]: n.get("params", {}) for n in doc["nodes"]}
            self.assertEqual(nodes["enter"]["sizing"]["value"], qty)
            self.assertEqual(nodes["protect"]["stop"]["offset"], {"unit": "atr", "value": "4"})
            self.assertEqual(nodes["protect"]["target"], {"unit": "r", "value": "2"})
            self.assertEqual(nodes["quiet"]["value"], "0.0015")
            self.assertEqual([e["from"] for e in doc["edges"] if e["to"] == "enter:trigger"], ["safe:out"])
            self.assertIn({"from": "first:out", "to": "safe:a"}, doc["edges"])

    def test_veto_only(self):
        def protect(case):
            return next(n for n in r.strategy("BTC", r.BASE, case)["nodes"] if n["id"] == "protect")
        self.assertEqual(protect("plain"), protect("veto"))

    def test_pause(self):
        v = r.overlay({f"2025-01-0{i}": D(x) for i, x in enumerate([-1, -1, -1, 50, 60, 2], 1)})
        self.assertEqual((v["paused"], v["net"]), (2, -1))

    def test_peak_and_halt(self):
        v = r.overlay({"2025-01-01": D(0), "2025-01-02": D(-500),
                       "2025-01-03": D(-1000), "2025-01-04": D(5000)})
        self.assertEqual((v["halved"], v["blocked"], v["net"]), (1, 1, -1000))

    def test_shock_and_warmup(self):
        def fixture(shock):
            for i in range(100):
                c = D("100.01") if i >= 18 else D(100)
                low = D("99.99") if i != 18 else D("99.60")
                yield (i+1)*60000, D(100), D(105 if shock and i == 18 else "100.02"), low, c
        self.assertEqual(r.atr_signals(fixture(False)), [21*60000])
        self.assertFalse(r.atr_signals(fixture(True)))
        self.assertFalse(r.atr_signals(list(fixture(False))[18:25]))

    def test_count_control(self):
        self.assertEqual(r.control(dict(net=-100, trades=10), dict(net=-60, trades=5)), -10)


    def test_heatmap(self):
        import charts
        import xml.etree.ElementTree as ET
        rows = [dict(drop_pct=d/10, closes=c, stop_pct=s/10, net=-1)
                for d, c, s in r.GRID for _ in range(4)]
        self.assertEqual(len(ET.fromstring(charts.heatmap(rows)).findall(".//{*}rect")), 61)
        with self.assertRaises(ValueError):
            charts.heatmap(rows[:-1])

    def test_months(self):
        import charts
        data = [("2024-01-01T00:01","100002"), ("2024-01-01T01:00","99999"),
                ("2024-02-01T00:00","100001"), ("2024-02-01T00:01","99998")]
        self.assertEqual(charts.months(data), ([1,-2], [3,4]))


if __name__ == "__main__":
    unittest.main()
