"""Offline stress fixture. Run as a script after building SessionBrake."""
import argparse
from pathlib import Path
from controls import ENTRY, trial, read, candidates, audit
from study import prepare, require


def repeated_stops():
    # A qualifying recovery, followed by a stop. Repeat well past the halt.
    for day in range(110):
        prev = 100000
        for minute in range(1440):
            close = 100000
            if minute == 0:
                close = 100400
            elif minute == 1:
                close = 99600
            elif minute in (30, 31, 32):
                close = 100010
            elif minute == 33:
                close = 99000
            stamp = 1735689600000 + (day*1440+minute+1)*60000
            yield stamp, prev, max(prev,close)+1, min(prev,close)-1, close, 100
            prev = close


def check(folder):
    prepare(repeated_stops(), folder)
    entries = list(candidates(folder/"minutes.csv"))
    require(len(entries)==110, "Expected one candidate per day")
    trial(folder, "BTC", "brake", ENTRY/"Brake/bin/Release/net10.0")
    path = folder/"brake/session-repair"
    counts = audit(path, "BTC", "brake", entries)
    require(all(counts.values()), counts)
    trades = read(path/"positions.csv")
    require(all(p["ExitReason"]=="stop" for p in trades), "Expected only stop exits")
    print("Verified", len(trades), "positions", counts)


if __name__=="__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True)
    check(parser.parse_args().out.resolve())
