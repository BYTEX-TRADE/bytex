"""Explain each exit in the primary ledger with its last observed distance and running area."""
import csv
from datetime import datetime, timezone
from decimal import Decimal as D
from reference import EX, HOUR, Period, stamp

p = Period(("BTC", "ETH"), stamp("2018-01-01"), stamp("2026-12-01"))
with (EX / "obj/full-trades.csv").open() as source, (EX / "obj/decisions.csv").open("w", newline="") as f:
    out = csv.writer(f, lineterminator="\n")
    out.writerow(["asset", "entry_signal_utc", "both_highs", "exit_signal_utc", "exit_reason",
                  "peak_close", "last_close", "last_deficit_pct", "area_pct_days"])
    for trade in csv.DictReader(source):
        symbol = trade["asset"]
        market = p.data[p.assets.index(symbol)]
        signal = stamp(trade["entry_utc"]) - HOUR
        peak = market[signal][2]
        area = D(0)
        for day in p.days:
            if day <= signal:
                continue
            price = market[day][2]
            peak = max(price, peak)
            deficit = (peak - price) / peak
            area = D(0) if price == peak else area + deficit
            if deficit >= D(".20") or area >= 1:
                reason = "depth" if deficit >= D(".20") else "area"
                if deficit >= D(".20") and area >= 1:
                    reason = "both"
                assert day + HOUR == stamp(trade["exit_utc"])
                out.writerow([symbol, datetime.fromtimestamp(signal // 1000, timezone.utc).date(),
                              len(p.scores(112)[signal]) == 2, datetime.fromtimestamp(day // 1000, timezone.utc).date(),
                              reason, peak, price, f"{100*deficit:.4f}", f"{100*area:.4f}"])
                break
        else:
            raise ValueError("Unexpected terminal liquidation")
