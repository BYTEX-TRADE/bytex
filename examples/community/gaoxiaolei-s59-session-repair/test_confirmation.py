import json
import unittest
from decimal import Decimal as D

from study import ENTRY
import confirmation as c


class ConfirmationTests(unittest.TestCase):
    def test_reference_identical(self):
        self.assertEqual(c.document("BTC", "reference"),
                         json.loads((ENTRY/"strategy.json").read_text()))

    def test_standalone_pair(self):
        cfg = json.loads((ENTRY/"backtest-confirmed.json").read_text())
        original = json.loads((ENTRY/"backtest.json").read_text())
        path = cfg["strategies"][0]["payload"].pop("documentPath")
        prior = original["strategies"][0]["payload"].pop("documentPath")
        self.assertEqual(cfg, original)
        self.assertEqual(path, prior.replace("strategy.json","confirmed.json"))
        self.assertEqual(c.document("BTC","both"), json.loads((ENTRY/"confirmed.json").read_text()))

    def test_no_second_attempt(self):
        rows = [(1,1,60000,100,True)]
        for arm, wanted in [("both",False), ("trend",True), ("volume",False)]:
            out = list(c.eligible(rows, {1:(True,False), 2:(True,True)}, arm))
            self.assertEqual(len(out),1)
            self.assertEqual(out[0][-1],wanted)

    def test_brake_is_downstream(self):
        d = c.document("BTC","both",True)
        edges = {(e["from"],e["to"]) for e in d["edges"]}
        self.assertIn(("confirmedEntry:out","approved:a"), edges)
        self.assertIn(("brake:allow","approved:b"), edges)
        self.assertIn(("brake:size","enter:quantity"), edges)
        self.assertNotIn(("confirmedEntry:out","enter:trigger"), edges)

    def test_momentum_is_strict(self):
        w = c.Windows()
        for _ in range(1439):
            self.assertFalse(w.add(100, 10)[0])
        self.assertEqual(w.add(100, 10), (False, False))
        self.assertEqual(w.add(101, 11), (True, True))
        self.assertEqual(w.add(99, 10), (False, False))

    def test_volume_warmup_and_equality(self):
        w = c.Windows()
        for _ in range(58):
            w.add(100, 1)
        self.assertFalse(w.add(100, 60)[1])
        self.assertTrue(w.add(100, 3)[1])
        self.assertFalse(w.add(100, 0)[1])

    def test_after_one_shot(self):
        for arm in ("trend", "volume", "both"):
            d = c.document("BTC", arm)
            edges = {(e["from"],e["to"]) for e in d["edges"]}
            self.assertIn(("first:out","safe:a"), edges)
            self.assertIn(("admit:out","confirmedEntry:a"), edges)
            self.assertEqual([a for a,b in edges if b=="enter:trigger"], ["confirmedEntry:out"])
            self.assertEqual(("bars:volume","relVolume:value") in edges, arm!="trend")
            self.assertEqual(("fast:value","uptrend:a") in edges, arm!="volume")

    def test_incomplete_utc_date(self):
        rows = [(i*60000, 100, 101, 98, 99, 100) for i in range(1,1441)]
        self.assertTrue(c.complete(rows, 0))
        self.assertFalse(c.complete(rows[1:], 0))
        self.assertFalse(c.complete([rows[1]]+rows[1:], 0))
        self.assertFalse(c.complete(rows, 86400000))

    def test_promotion_requires_breadth(self):
        refs = [dict(trades=10,net=-1,drawdown=3)]*6
        ok = dict(trades=5,net=1,drawdown=2)
        self.assertTrue(c.promote(refs, [ok]*6))
        for change in [dict(trades=0),dict(drawdown=4),dict(net=-8)]:
            self.assertFalse(c.promote(refs, [ok]*5+[dict(ok,**change)]))
        self.assertFalse(c.promote(refs, [ok]*3+[dict(ok,net=0)]*3))
        self.assertFalse(c.promote(refs, [dict(ok,trades=4)]*6))
        self.assertFalse(c.promote([dict(ok,net=5)]*6, [ok]*6))


if __name__ == "__main__":
    unittest.main()
