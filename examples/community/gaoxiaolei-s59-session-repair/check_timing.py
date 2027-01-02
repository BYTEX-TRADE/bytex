"""Two synthetic tapes diverge after the last signal. Their entries must agree."""
import argparse
from pathlib import Path

from confirmation import trial
from research import buys
from study import DAY, MINUTE, prepare, require

START = 1735689600000  # 2025-01-01 UTC


def tape(tail):
    for day in range(4):
        prev = 100000
        for i in range(1440):
            volume = 100
            if day==0:
                close = 99000
            elif i==0:
                close = 100400
            elif i==1:
                close = 99600
            elif i<60:
                close = 100000
            elif i<=64:
                close = 100010
                # On the first recovery the spike arrives one bar too late.
                if i==(63 if day==1 else 62):
                    volume = 500
            else:
                close = {1:101000, 2:99000, 3:tail}[day]
            yield (START+DAY*day+(i+1)*MINUTE, prev, max(prev,close)+1,
                   min(prev,close)-1, close, volume)
            prev = close


def check(root):
    # Day 1 fails volume, day 2 fails trend, day 3 passes both.
    # Differing tails should change the exit, never the buy time.
    from research import read
    exits = []
    for tail in (98000, 102000):
        folder = root/str(tail)
        prepare(tape(tail),folder)
        trial(folder,"BTC","both")
        path = folder/"both/session-repair"
        require(buys(path)==[START+3*DAY+63*MINUTE], buys(path))
        exits.append(read(path/"positions.csv")[0]["ExitReason"])
    require(exits==["stop","target"], exits)
    print("Same entry, opposite exits. Late volume and falling trend blocked.")


if __name__=="__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True)
    check(parser.parse_args().out.resolve())
