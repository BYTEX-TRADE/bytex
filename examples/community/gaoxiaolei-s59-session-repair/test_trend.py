"""Offline clock, data and execution tests for the longer-horizon study."""
import unittest
from decimal import Decimal as D
import trend as t


def tape(end=None, price=110):
    end = end or t.boundary(2025)+3*t.DAY
    rows = []
    for n in range(287,-2,-1):
        high,low,close = (101,90,95) if n>=96 else (101,99,100)
        if n==0:
            high,close = price,price
        rows.append((end-n*t.Q,100,high,low,close,1))
    return rows


class TrendTests(unittest.TestCase):
    def test_delay_and_future_independence(self):
        rows = tape()
        for close in (70,130):
            rows[-1] = (rows[-1][0],110,130,70,close,1)
            self.assertEqual(t.signals(rows,2025),{k:[288] for k in ("clock",*t.RULES)})

    def test_missing_bar_resets_history(self):
        rows = tape()
        del rows[100]
        self.assertFalse(any(t.signals(rows,2025).values()))
        rows = tape()
        rows[-1] = (rows[-1][0]+t.Q,*rows[-1][1:])
        self.assertFalse(any(t.signals(rows,2025).values()))

    def test_exclude_incomplete_four_hour_candle(self):
        self.assertFalse(any(t.signals(tape(t.boundary(2025)+73*t.H),2025).values()))

    def test_no_double_entry(self):
        rows = tape()
        end = rows[-1][0]
        for i in range(1,12):
            rows.append((end+i*t.Q,100,130 if i==3 else 101,99,130 if i==3 else 100,1))
        self.assertEqual(t.signals(rows,2025)["alignment"],[288])

    def test_ties_and_year_boundary(self):
        self.assertEqual(t.signals(tape(price=101),2025)["breakout"],[])
        late = tape(t.boundary(2026)-48*t.H)
        self.assertFalse(any(t.signals(late,2025).values()))

    def test_both_costs_on_each_side(self):
        self.assertEqual(t.mark(D(100),D(100),D(".01")),D(-26))
        self.assertEqual(t.mark(D(100),D(110),D(".01")),D("972.8"))

    def test_exit_and_brake_controls(self):
        for rule in t.RULES:
            for arm in t.ARMS:
                doc = t.document("DOT",rule,arm)
                nodes = {n["id"]:n for n in doc["nodes"]}
                self.assertEqual("brake" in nodes,arm!="cap")
                self.assertIn("trend:"+rule,[e["from"] for e in doc["edges"]])
                p = nodes["protect"]["params"]
                self.assertEqual(p["target"]["unit"]=="none",arm.startswith("uncapped_"))
                self.assertEqual(p["timeStopBars"],192)
                self.assertEqual(p["stop"]["offset"]["value"],"2")

    def test_empty_calendar_not_success(self):
        self.assertLess(t.lower_bound([], {2025}),0)
        self.assertEqual(t.lower_bound([(f"2025-{m:02}",D(1)) for m in range(1,13)],{2025}),1)


if __name__=="__main__":
    unittest.main()
