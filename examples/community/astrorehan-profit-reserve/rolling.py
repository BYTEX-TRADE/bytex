"""Overlapping 24-month starts with all 15 settings per start."""
import csv
from reference import EX, interval, simulate, stamp, votes

wins = ties = 0
with (EX / "obj/rolling.csv").open("w", newline="") as out:
    writer = csv.writer(out, lineterminator="\n")
    writer.writerow(["start", "reserve_pct", "lag_hours", "ending_usdt", "max_dd_pct", "fees_usdt"])
    for year in range(2018, 2025):
        for month in range(1, 13):
            start = f"{year}-{month:02}-01"
            times, rows = interval("BTC", stamp(start), stamp(f"{year+2}-{month:02}-01"))
            signals = votes(times, rows)
            losses = {}
            for pct in (0, 20, 40, 60, 80):
                for lag in (1, 6, 12):
                    value, draw, fees, _, _ = simulate(times, rows, signals, pct, lag)
                    writer.writerow([start, pct, lag, f"{value:.8f}", f"{draw:.8f}", f"{fees:.8f}"])
                    if lag == 1:
                        losses[pct] = draw
            wins += losses[40] < losses[0]
            ties += losses[40] == losses[0]
        print(year, wins, "lower,", ties, "equal", flush=True)
print("Pass" if wins > 42 else "Fail")
