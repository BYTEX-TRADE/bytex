#!/usr/bin/env python3
"""Derive every trade of the main run a second time, without the Engine, and compare entry bar, exit bar and entry price.

Run after reproduce.py, from the repository root:

    python examples/community/tomiyato-half-kept/crosscheck.py
"""
import csv
import decimal
import json
import pathlib
import statistics
import sys

WORK = pathlib.Path("half-kept-work")
HERE = pathlib.Path(__file__).resolve().parent
HOUR = 3_600_000
CONFIG = json.loads((HERE / "backtest.json").read_text(encoding="utf-8"))
START, END = 1_601_510_400_000, 1_796_083_200_000  # 2020-10-01 and 2026-12-01, UTC


def expected(symbol, settings):
    """(entry bar, exit bar, entry price) of each trade, bars named by their closing time."""
    instrument = json.loads((HERE / f"{symbol}.instrument.json").read_text(encoding="utf-8"))
    tick = decimal.Decimal(instrument["priceIncrement"])
    with open(WORK / f"{symbol}-1h.csv", newline="") as file:
        bars = [tuple(map(decimal.Decimal, row[:5])) for row in list(csv.reader(file))[1:] if START <= int(row[0]) <= END]
    closes = [float(bar[4]) for bar in bars]
    returns = [0.0] + [b / a - 1 for a, b in zip(closes, closes[1:])]
    window, trades, i = settings["window"], [], settings["window"]
    while i < len(bars):
        sample = returns[i - window + 1:i + 1]
        if returns[i] - statistics.fmean(sample) <= settings["jump"] * statistics.pstdev(sample):
            i += 1
            continue
        limit = bars[i][4] - tick
        stop = ((bars[i][1] + bars[i][4]) / 2).quantize(tick, decimal.ROUND_HALF_EVEN)
        entry = next((j for j in range(i + 1, min(i + 1 + settings["entryBars"], len(bars))) if bars[j][3] < limit), None)
        if entry is None:
            i += settings["entryBars"] + 1
            continue
        last = entry + settings["maxBars"] - 1
        leave = next((j for j in range(entry, min(last + 1, len(bars))) if bars[j][3] <= stop), None)
        if leave is None and last >= len(bars):
            break
        trades.append((int(bars[entry][0]), int(bars[last if leave is None else leave][0]), limit))
        # A stop hit inside a bar leaves the strategy flat at that bar's close, so the same bar may be the next jump.
        i = last + 1 if leave is None else max(leave, i + 1)
    return trades


def main():
    result = json.loads((WORK / "reports" / CONFIG["engine"]["runId"] / "result.json").read_text(encoding="utf-8"))
    close = lambda ns: -(-(ns // 1_000_000) // HOUR) * HOUR
    agree = total = 0
    for strategy in CONFIG["strategies"]:
        settings = strategy["payload"]
        symbol = settings["marketKey"].rsplit("/", 1)[1]
        mine = {trade[0:2] + (f"{trade[2]:.6f}",) for trade in expected(symbol, settings)}
        engine = {(close(p["tsOpened"]), close(p["tsClosed"]), f"{p['avgPxOpen']:.6f}")
                  for p in result["positions"] if p["strategyId"] == settings["strategyId"]}
        agree, total = agree + len(mine & engine), total + len(mine | engine)
        print(f"{symbol}: Engine {len(engine)}, second derivation {len(mine)}, identical {len(mine & engine)}")
        for trade in sorted(mine ^ engine)[:3]:
            print("   only in the", "Engine:" if trade in engine else "second derivation:", trade)
    print(f"{agree} of {total} identical")


if __name__ == "__main__":
    sys.exit(main())
