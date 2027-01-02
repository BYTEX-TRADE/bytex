"""Clock, control, attribution and decision tests with no data downloads."""
from decimal import Decimal as D
import unittest

import regime as r
import trend as t


def tape(days,first=90,middle=100,last=110):
    rows = []
    for i in range(1,days*96+2):
        value = first if i==96 else last if i==days*96 else middle
        rows.append((t.boundary(2024)+i*t.Q,100,150,50,D(value),100))
    return rows


class RegimeTests(unittest.TestCase):
    def test_day_close_not_entry_price(self):
        rows = tape(31)
        for value in (1,200):
            rows[-1] = (*rows[-1][:4],D(value),1)
            self.assertEqual(r.classify(rows,len(rows)-1),"trend")

    def test_only_fully_closed_days(self):
        rows = tape(31)
        self.assertEqual(r.classify(rows,len(rows)-5),"cold")
        rows.extend((rows[-1][0]+t.Q,1,1,1,1,1) for _ in range(80))
        self.assertEqual(r.classify(rows,len(rows)-1),"trend")

    def test_gaps_rewarm(self):
        for days,expected in ((32,"cold"),(33,"trend")):
            rows = tape(days)
            del rows[100]
            self.assertEqual(r.classify(rows,len(rows)-1),expected)

    def test_flat_average_and_touch_do_not_qualify(self):
        for first,middle in [(110,90),(90,110),(120,90),(90,120)]:
            rows = tape(31,first=first,middle=middle)
            self.assertEqual(r.classify(rows,len(rows)-1),"other")

    def test_prior_december_for_warmup_only(self):
        rows = tape(5)
        seed = [D(85)]*31
        self.assertEqual(r.classify(rows,len(rows)-1),"cold")
        self.assertEqual(r.classify(rows,len(rows)-1,seed),"trend")
        rows = tape(31)
        self.assertEqual(r.classify(rows,len(rows)-1,seed),r.classify(rows,len(rows)-1))
        del rows[22]
        self.assertEqual(r.classify(rows,len(rows)-1,seed),"cold")

    def test_controls_keep_the_same_ready_set(self):
        for state in ("cold","trend","other"):
            self.assertTrue(r.accepts("base",state))
            self.assertEqual(r.accepts("ready",state),state!="cold")
            for arm in ("trend","cap","stress"):
                self.assertEqual(r.accepts(arm,state),state=="trend")

    def test_arm_wiring(self):
        for arm,output in r.OUTPUT.items():
            doc = r.document("BCH",2026,arm,"sample")
            nodes = {n["id"]:n for n in doc["nodes"]}
            self.assertEqual(nodes["daily"]["params"]["lastMonth"],11)
            self.assertEqual("history" in nodes["daily"]["params"],arm.startswith("seeded"))
            self.assertEqual("brake" in nodes,arm not in r.UNBRAKED)
            self.assertIn("daily:"+output,[x["from"] for x in doc["edges"]])
            self.assertEqual(nodes["protect"]["params"]["target"]["unit"],"none")
            self.assertEqual(nodes["protect"]["params"]["timeStopBars"],192)
        self.assertEqual(r.limit(2026),t.boundary(2027)-31*t.DAY)
        self.assertEqual(r.limit(2024),t.boundary(2025))

    def test_attribution_and_concentration(self):
        positions = [dict(ExitReason=exit,RealizedPnl=str(value)+" USDT")
                     for exit,value in [("stop",-3),("market",-1),("market",4),("market",6)]]
        result = r.describe(positions)
        self.assertEqual((result["stop_net"],result["timeout_net"]),(-3,9))
        self.assertEqual(result["median"],D("1.5"))
        self.assertEqual(result["ex_top3"],-3)

    def test_bootstrap_keeps_common_months_together(self):
        dates = [(f"2026-{i:02}",D(i)) for i in range(1,12)]
        _,delta = r.intervals({"trend":dates,"ready":dates},{2026})
        self.assertEqual(delta,(0,0))

    def test_selection_is_fail_closed(self):
        rows = [dict(year=y,arm="trend",trades=5,net=D(5)) for _,y in r.TEST]
        win = [("2025-05",D(1))]*60
        ledgers = {"trend":win,"base":[("2025-05",D(0))],"ready":[("2025-05",D(0))],"stress":win}
        self.assertTrue(r.passes("test",rows,ledgers,0.1))
        self.assertFalse(r.passes("test",rows,ledgers,0))
        self.assertFalse(r.passes("test",rows,dict(ledgers,stress=[]),0.1))
        self.assertFalse(r.passes("test",rows,dict(ledgers,ready=win),0.1))
        self.assertFalse(r.passes("test",rows,dict(ledgers,trend=win[:-1]),0.1))
        concentrated = [("2025-05",D(100))]*3+[("2025-05",D(-1))]*57
        self.assertFalse(r.passes("test",rows,dict(ledgers,trend=concentrated),0.1))
        rows[0]["trades"] = 0
        self.assertFalse(r.passes("test",rows,ledgers,0.1))


if __name__=="__main__":
    unittest.main()
