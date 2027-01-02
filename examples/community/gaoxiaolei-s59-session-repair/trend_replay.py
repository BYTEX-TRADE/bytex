"""Run three identical setups with opposite price tails and thin or deep liquidity."""
import argparse
import csv
from decimal import Decimal as D
from pathlib import Path
from test_trend import tape
from trend import Q, RULES, import_market, millis, read, require, trial


def check(root,volume,tail):
    folder = root/str(volume)/str(tail)
    folder.mkdir(parents=True)
    bars = tape()
    bars[-1] = (bars[-1][0],110,111,109,110,volume)
    t = bars[-1][0]
    bars.extend((t+i*Q,tail,tail+1,tail-1,tail,volume) for i in range(1,204))
    with (folder/"minutes.csv").open("w",newline="") as f:
        w = csv.writer(f)
        w.writerow("timestamp open high low close volume".split())
        w.writerows(bars)
    import_market(folder,"BTC",2,15)
    for rule in RULES:
        trial(folder,"BTC",rule,"brake")
        path = folder/(rule+"-brake")/"session-repair"
        positions = read(path/"positions.csv")
        fills = read(path/"fills.csv")
        buys = [r for r in fills if r["Side"]=="Buy"]
        sells = [r for r in fills if r["Side"]=="Sell"]
        require(len(positions)==1 and positions[0]["Side"]=="Flat",positions)
        require(millis(buys[0]["EventTime"])==t and D(buys[0]["LastPx"])==D("110.01"),buys)
        require(sum(D(f["LastQty"]) for f in buys)==sum(D(f["LastQty"]) for f in sells),fills)
        require((len(buys)>1)==(volume==100),buys)
        p = positions[0]
        if volume==10000:
            require(D(p["AvgPxOpen"])==D("110.01") and
                    (D(p["RealizedPnl"].split()[0])>0)==(tail>110),p)
        print(rule,volume,tail,len(buys),p["AvgPxOpen"],p["ExitReason"],flush=True)


if __name__=="__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("root",type=Path)
    args = parser.parse_args()
    for volume in (10000,100):
        for tail in (95,125):
            check(args.root.resolve(),volume,tail)
    print("Identical first fills and partial execution verified")
