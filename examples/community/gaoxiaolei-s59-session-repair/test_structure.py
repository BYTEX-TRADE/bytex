"""Offline boundary tests and optional Bytex counterfactual replay."""
import argparse
import csv
import unittest
from decimal import Decimal as D
from pathlib import Path

from research import buys
import structure as s


def tape(tail=100000, start=1735689600000):
    prev = 100000
    for m in range(1,1441):
        close = 100000
        if m==1:
            close = 100400
        if m==3:
            close = 99600
        if m==16:
            close = 99900
        if m in (31,32,33,35,36,37):
            close = 100006
        if m==34:
            close = 99960
        if m>=38:
            close = tail
        yield (start+m*s.MINUTE,*map(D,(prev,max(prev,close)+1,min(prev,close)-1,close,100)))
        prev = close


class RecoveryTests(unittest.TestCase):
    def test_windows_exclude_confirmation(self):
        rows = list(tape())
        self.assertEqual(s.classify(rows,31),"early")
        self.assertEqual(s.classify(rows,32),"rising")
        for i in (30,31,32):
            rows[i] = (*rows[i][:3],D(99000),*rows[i][4:])
        self.assertEqual(s.classify(rows,32),"rising")
        rows[29] = (*rows[29][:3],D(99599),*rows[29][4:])
        self.assertEqual(s.classify(rows,32),"other")

    def test_opposite_exits_same_entry(self):
        expected = dict(first=32,rising=32,failure=33,second=36,candidate=36)
        for tail in (98000,102000):
            self.assertEqual(s.identify(list(tape(tail))),expected)

    def test_touch_is_not_failure(self):
        rows = list(tape())
        rows[33] = (*rows[33][:4],D(100000),rows[33][5])
        self.assertEqual(s.identify(rows),dict(first=32,rising=32))

    def test_retest_floor_and_no_third_attempt(self):
        rows = list(tape())
        rows[33] = (*rows[33][:3],D(99599),*rows[33][4:])
        rows[40:44] = [(1735689600000+(41+j)*s.MINUTE,*row[1:]) for j,row in enumerate(rows[33:37])]
        hits = s.identify(rows)
        self.assertEqual(hits["second"],36)
        self.assertNotIn("candidate",hits)

    def test_failure_marker_and_paired_clock(self):
        start = 1735689600000
        result = list(s.observations([*tape(),*tape(start=start+7*s.DAY)]))
        failed = [r for r in result if r["event"]=="failure" and r["horizon"]==360]
        self.assertEqual([r["minute"] for r in failed],[34,34])
        self.assertEqual([r["paired_bp"] for r in failed],["",0])
        self.assertLess(failed[0]["down_bp"],0)

    def test_signal_precedes_veto(self):
        for arm in s.ARMS:
            d = s.document("BTC",arm)
            edges = {(e["from"],e["to"]) for e in d["edges"]}
            if arm!="first":
                name = "candidate" if arm=="stress" else arm
                self.assertIn(("first:out","structure:first"),edges)
                self.assertIn(("structure:"+name,"safe:a"),edges)
                self.assertNotIn(("first:out","safe:a"),edges)
            self.assertIn(("brake:size","enter:quantity"),edges)

    def test_development_and_holdout_disjoint(self):
        used = {line.split()[1] for p in ("archives","cycle","holdout")
                for line in (s.ENTRY/(p+".sha256")).read_text().splitlines()}
        new = {line.split()[1] for line in (s.ENTRY/"structure.sha256").read_text().splitlines()}
        self.assertEqual(len(new),96)
        self.assertFalse(new & used)

    def test_no_promotion_on_sparse_or_uncertain_evidence(self):
        rows = [dict(arm=arm,trades=5,net=2 if arm=="candidate" else 1,drawdown=1)
                for arm in s.ARMS for _ in s.TEST]
        self.assertTrue(s.promote(rows,"0.1"))
        for lower in ("","0","-1"):
            self.assertFalse(s.promote(rows,lower))
        self.assertFalse(s.promote([dict(r,trades=4) for r in rows],"1"))
        self.assertFalse(s.promote([dict(r,net=0) if r["arm"]=="stress" else r for r in rows],"1"))


def replay(root):
    for tail,reason in ((98000,"stop"),(102000,"target")):
        folder = root/str(tail)
        folder.mkdir(parents=True)
        with (folder/"minutes.csv").open("w",newline="") as f:
            out = csv.writer(f)
            out.writerow("timestamp open high low close volume".split())
            out.writerows(tape(tail))
        s.import_market(folder,"BTC",2)
        for arm,minute in (("rising",33),("candidate",37)):
            s.trial(folder,"BTC",arm)
            dest = folder/arm/"session-repair"
            s.require(buys(dest)==[1735689600000+minute*s.MINUTE],dest)
            positions = s.read(dest/"positions.csv")
            s.require(len(positions)==1 and positions[0]["ExitReason"]==reason,positions)
    print("Opposite tails verified at minutes 33 and 37")


if __name__=="__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--replay",type=Path)
    args = parser.parse_args()
    if args.replay:
        replay(args.replay.resolve())
    else:
        unittest.main()
