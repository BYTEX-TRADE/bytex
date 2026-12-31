"""Counterfactual instantaneous gaps on existing holdings, without assuming a stop fill."""
import csv
from datetime import datetime, timezone
from decimal import Decimal as D
from reference import EX, load, START, ATOM

times, rows = load("BTC")
with (EX / "obj/shocks.csv").open("w", newline="") as stream:
    out = csv.writer(stream, lineterminator="\n")
    out.writerow(["case", "gap_pct", "peak_to_shock_pct", "hour_utc", "usdt", "btc", "close"])
    for case in ("btc", "btc60", "unreserved", "mix40", "hold95"):
        path = EX / "obj" / case / "profit-reserve"
        with (path / "fills.csv").open() as f:
            events = {int(datetime.fromisoformat(r["EventTime"]).timestamp()) * 1000: r
                      for r in csv.DictReader(f)}
        worst = {gap: (D(0),) for gap in (0, 10, 25, 50, 100)}
        cash = peak = START
        qty = D(0)
        with (path / "equity_USDT.csv").open() as f:
            for t, mark in zip(times, csv.DictReader(f), strict=True):
                if t in events:
                    trade = events.pop(t)
                    net = D(trade["LastQty"]) * (1 if trade["Side"] == "Buy" else -1)
                    qty += net
                    cash -= (net * D(trade["LastPx"])).quantize(ATOM) + D(trade["Commission"].split()[0])
                price = rows[t][2]
                risk = qty * price
                assert cash >= 0 and qty >= 0 and abs(cash + risk - D(mark["Equity"])) <= ATOM
                peak = max(peak, cash + risk)
                for gap in worst:
                    loss = ((peak - cash - risk) * 100 + gap * risk) / peak
                    if loss > worst[gap][0]:
                        worst[gap] = loss, t, cash, qty, price
        assert not events and qty == 0
        for gap, (loss, t, cash, qty, price) in worst.items():
            when = datetime.fromtimestamp(t // 1000, timezone.utc).isoformat()
            out.writerow([case, gap, f"{loss:.6f}", when, cash, qty, price])
