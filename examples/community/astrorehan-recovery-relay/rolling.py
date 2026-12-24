"""Reference model sensitivity, one account per 24-month window and rule."""
import csv
from decimal import Decimal as D
from reference import Period, stamp, EX

with (EX / "obj/rolling.csv").open("w", newline="") as out:
    writer = csv.writer(out, lineterminator="\n")
    writer.writerow(["start", "window", "budget", "lag", "end_usdt", "max_dd_pct", "fees_usdt", "over_cap"])
    for year in range(2018, 2025):
        for month in range(1, 13):
            start = f"{year}-{month:02}-01"
            p = Period(("BTC", "ETH"), stamp(start), stamp(f"{year+2}-{month:02}-01"))
            for window in (84, 112, 140):
                for budget in ("0.5", "1", "1.5", "depth"):
                    for lag in (1, 6):
                        rule = "depth" if budget == "depth" else "relay"
                        cash, dd, fee, cap, _, _ = p.ledger(window, D(1 if budget == "depth" else budget), lag, rule)
                        writer.writerow([start, window, budget, lag, f"{cash:.8f}", f"{dd:.8f}", f"{fee:.8f}", cap])
        print(year, flush=True)
