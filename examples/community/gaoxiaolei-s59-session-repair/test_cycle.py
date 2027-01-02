"""Unit tests plus an optional Bytex stress run on synthetic quarter hours."""
import argparse
import csv
import unittest
from decimal import Decimal as D
from pathlib import Path

import cycle as c


class CycleTests(unittest.TestCase):
    def test_clocks(self):
        d = c.build("BTC","slow_brake")
        nodes = {n["id"]:n.get("params") for n in d["nodes"]}
        self.assertEqual([nodes[x]["period"] for x in ("fast","slow","relVolume")],[4,96,4])
        self.assertEqual(nodes["rest"]["bars"],96)
        self.assertEqual(nodes["early"]["value"],"64")
        self.assertEqual(nodes["protect"]["timeStopBars"],24)
        self.assertEqual(nodes["bars"]["candleSeries"],"m15")
        self.assertEqual(d["candleSeriesDefinitions"][0]["step"],15)
        self.assertIn({"from":"confirmedEntry:out","to":"approved:a"},d["edges"])
        self.assertIn({"from":"brake:size","to":"enter:quantity"},d["edges"])
        self.assertEqual(d,c.build("BTC","stress"))

    def test_clock_boundaries(self):
        flat = (0,100,100,100,100,1)
        signal = (0,100,101,D("99.70"),101,1)
        for step in (1,15):
            last = 960//step
            self.assertEqual(c.recovery([flat]*(last-3)+[signal]*3,step),last-1)
            self.assertIsNone(c.recovery([flat]*(last-2)+[signal]*3,step))
            self.assertIsNone(c.recovery([signal,signal,flat,signal],step))
            self.assertEqual(c.recovery([signal]*6,step),2)

    def test_ohlcv_and_midnight(self):
        rows = [((i+1)*c.MINUTE,i,i+2,i-1,i+1,2) for i in range(1440)]
        bars = c.aggregate(next(c.days(rows))[1],15)
        self.assertEqual(bars[0],(900000,0,16,-1,15,30))
        self.assertEqual(bars[-1][0],c.DAY)
        with self.assertRaises(ValueError):
            list(c.days(rows[:30]+rows[31:]))
        with self.assertRaises(ValueError):
            list(c.days(rows[:-1]))

    def test_future_closes_cannot_change_confirmation(self):
        first = [(0,100,102,99,101,10)]*3
        for price in (1,500):
            tail = [(0,price,price,price,price,10)]*93
            self.assertEqual(c.recovery(first+tail,15),2)

    def test_off_grid_minute(self):
        rows = [((i+1)*c.MINUTE,1,1,1,1,1) for i in range(1440)]
        rows[700] = (701*c.MINUTE+789,1,1,1,1,1)
        with self.assertRaises(ValueError):
            list(c.days(rows))

    def test_costs(self):
        self.assertEqual(c.mark([D(100),D(100)],0,1),-20)
        self.assertEqual(c.mark([D(100),D(110)],0,1),D("979"))

    def test_exact_calendar_match(self):
        def rows(day):
            for i in range(1440):
                yield (day*c.DAY+(i+1)*c.MINUTE,100,101,99,101,1)
        for gap,expected in [(7,D(0)),(8,"")]:
            results = list(c.events([*rows(0),*rows(gap)]))
            self.assertEqual(len(results),8)
            self.assertEqual(results[4]["delta_bp"],expected)

    def test_month_cluster(self):
        pairs = [("jan",D(3)),("jan",D(-3)),("feb",D(0))]
        self.assertEqual(c.bootstrap(pairs,["jan","feb"]),(0,0))

    def test_promotion(self):
        row = dict(trades=10,net=5,fees=10,drawdown=20)
        slow,fast = [row]*6,[dict(row,net=1,fees=15)]*6
        self.assertTrue(c.promote(slow,fast,0.1))
        self.assertFalse(c.promote(slow,fast,0))
        self.assertFalse(c.promote(slow,slow,1))
        self.assertFalse(c.promote(slow[:3]+[dict(row,net=-1)]*3,fast,1))
        self.assertFalse(c.promote([dict(row,trades=9)]*6,fast,1))


def stress(folder):
    root = folder/"15m"
    root.mkdir(parents=True)
    with (root/"minutes.csv").open("w",newline="") as f:
        out = csv.writer(f)
        out.writerow("timestamp open high low close volume".split())
        for day in range(125):
            prev = 100000
            for bar in range(96):
                price = 98000 if bar>=33 else 100000
                if bar==0:
                    price = 100400
                if bar==1:
                    price = 99600
                if 30<=bar<=32:
                    price = 100010
                ms = 1735689600000 + day*c.DAY + (bar+1)*15*c.MINUTE
                out.writerow([ms,prev,max(prev,price)+1,min(prev,price)-1,
                              price,500 if bar==32 else 100])
                prev = price
    c.import_market(root,"BTC",2,15)
    c.trial(folder,"BTC","slow_brake")
    path = folder/"slow_brake/session-repair"
    entries = [(i,d,t,p,ok and both) for i,d,t,p,ok,both in c.scan(root/"minutes.csv",15)]
    counts = c.audit(path,"BTC","brake",entries,step=15)
    trades = c.read(path/"positions.csv")
    c.require(counts==dict(halved=25,paused=12,halted=36),counts)
    c.require(len(trades)==38 and all(r["ExitReason"]=="stop" for r in trades),"expected 38 stops")
    print("Combined fixture",len(trades),counts)


if __name__=="__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--stress",type=Path)
    args = parser.parse_args()
    if args.stress:
        stress(args.stress.resolve())
    else:
        unittest.main()
