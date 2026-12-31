#!/usr/bin/env python3
"""Depeg strategy breadth simulation (NOT the Bytex engine).

Models simplified exit tiers on Binance archive 1m klines:
start 10,000 base stablecoin; close < tier1 sells up to 5,000; close < tier2 sells
rest; re-entry after 60 consecutive 1m closes >= 0.999 (scaled by timeframe:
60 bars at 1m, 4 at 15m, 1 at 1h/1d) AND at least 1,440 minutes after the
most recent sale (24h cooldown, scaled by timeframe), buying with 99% of USDT.
Tick evaluation in the engine document is NOT replicated (bar closes only).
Fee 0.1% per trade, fill at candle close. Higher-timeframe regime conditions of the
engine document are NOT replicated here; this is labelled simulation and is
cross-checked against the engine USD1 result in summary.md.

Usage: python3 simulate.py <data-dir-with-zips> <out-csv>
Data: https://data.binance.vision/data/spot/monthly/klines/<PAIR>/1m/<PAIR>-1m-<YYYY-MM>.zip
Verify each .CHECKSUM (sha256) before use; see checksums.txt.
"""
import csv, hashlib, os, sys, zipfile
from decimal import Decimal as D, ROUND_DOWN
from datetime import datetime, timezone

WINDOWS = [
    ("USD1", "USD1USDT", "2026-10", "normal"), ("USD1", "USD1USDT", "2026-11", "event: 28 Nov depeg to 0.94"),
    ("USDC", "USDCUSDT", "2023-03", "event: SVB depeg (archive starts 11 Mar 14:00 UTC, mid-depeg)"), ("USDC", "USDCUSDT", "2023-04", "normal"),
    ("TUSD", "TUSDUSDT", "2023-06", "minor deviation"), ("TUSD", "TUSDUSDT", "2023-11", "minor depeg"),
    ("TUSD", "TUSDUSDT", "2023-12", "normal"), ("TUSD", "TUSDUSDT", "2024-01", "event: Jan depeg to ~0.97"),
    ("FDUSD", "FDUSDUSDT", "2025-03", "normal"), ("FDUSD", "FDUSDUSDT", "2025-04", "event: 2 Apr depeg to ~0.87"),
    ("UST", "USTUSDT", "2022-04", "normal"), ("UST", "USTUSDT", "2022-05", "event: Terra collapse"),
    ("USDe", "USDEUSDT", "2025-09", "normal"), ("USDe", "USDEUSDT", "2025-10", "event: 10 Oct Binance print ~0.65"),
    ("BUSD", "BUSDUSDT", "2022-11", "FTX period"), ("BUSD", "BUSDUSDT", "2023-01", "normal"),
    ("BUSD", "BUSDUSDT", "2023-02", "wind-down, no major depeg"),
    ("USDP", "USDPUSDT", "2023-03", "SVB contagion (archive starts 11 Mar 14:00 UTC, mid-event)"), ("USDP", "USDPUSDT", "2023-04", "normal"),
    ("RLUSD", "RLUSDUSDT", "2026-06", "normal"),
]
VARIANTS = [(D("0.998"), D("0.995")), (D("0.997"), D("0.993")), (D("0.995"), D("0.990")), (D("0.993"), D("0.985")), (D("0.990"), D("0.980"))]
BASE = (D("0.995"), D("0.990"))
TF_MIN = {"1m": 1, "15m": 15, "1h": 60, "1d": 1440}
FEE = D("0.001")

def load(data_dir, pair, month):
    path = os.path.join(data_dir, f"{pair}-1m-{month}.zip")
    rows = []
    with zipfile.ZipFile(path) as z:
        name = z.namelist()[0]
        for line in z.read(name).decode().splitlines():
            p = line.split(",")
            try:
                ts = int(p[0]); close = D(p[4]); low = D(p[3])
            except ValueError:
                continue  # header row in newer archives
            if ts > 10**15:  # microseconds in newer archives
                ts //= 1000
            rows.append((ts, low, close))
    rows.sort()
    return rows

def resample(rows, minutes):
    if minutes == 1:
        return rows
    out, bucket = [], None
    span = minutes * 60_000
    for ts, low, close in rows:
        b = ts // span
        if bucket is None or b != bucket[0]:
            if bucket: out.append((bucket[1], bucket[2], bucket[3]))
            bucket = [b, ts, low, close]
        else:
            bucket[1] = ts; bucket[2] = min(bucket[2], low); bucket[3] = close
    if bucket: out.append((bucket[1], bucket[2], bucket[3]))
    return out

def simulate(rows, tier1, tier2, tf, confirm=1, slip_bps=0, fee_rate=None):
    base, usdt, fees = D(10000), D(0), D(0)
    phase, hold, below, cool = "holding", 0, 0, 0
    fee_rate = FEE if fee_rate is None else fee_rate
    cooldown_bars = max(1, 1440 // TF_MIN[tf])
    need = max(1, 60 // TF_MIN[tf])
    exits, reentries = [], 0
    min_close = min(r[2] for r in rows); min_low = min(r[1] for r in rows)
    factor = 1 - D(slip_bps) / 10000
    recovered = D("0.999")
    for ts, low, close in rows:
        if phase == "holding":
            below = below + 1 if close < tier1 else 0
        if phase == "holding" and (close < tier2 or below >= confirm):
            qty = min(base, D(5000))
            proceeds = qty * close * factor
            fee = proceeds * fee_rate
            base -= qty
            usdt += proceeds - fee
            fees += fee
            exits.append((ts, close, qty))
            phase = "reduced" if base else "exited"
            hold = cool = 0
        if phase == "reduced" and close < tier2:
            proceeds = base * close * factor
            fee = proceeds * fee_rate
            usdt += proceeds - fee
            fees += fee
            exits.append((ts, close, base))
            base = D(0)
            phase = "exited"
            hold = cool = 0
        if phase != "holding" and ts != exits[-1][0]:
            cool += 1
            hold = hold + 1 if close >= recovered else 0
            if hold >= need and cool >= cooldown_bars:
                qty = (usdt * D("0.99") / close).quantize(D("0.01"), rounding=ROUND_DOWN)
                spend = qty * close
                fee = spend * fee_rate
                base += qty
                usdt -= spend + fee
                fees += fee
                reentries += 1
                phase = "holding"
                hold = below = 0
    final = rows[-1][2]
    end_value = usdt + base * final
    return dict(exits=exits, reentries=reentries, fees=fees, end_value=end_value,
                base_end=base, usdt_end=usdt, final_close=final,
                min_close=min_close, min_low=min_low,
                hold_trough=10000 * min_low, hold_end=10000 * final)

def fmt_ts(ts):
    return datetime.fromtimestamp(ts / 1000, timezone.utc).strftime("%Y-%m-%d %H:%M UTC")

def main():
    data_dir, out_csv = sys.argv[1], sys.argv[2]
    with open(os.path.join(os.path.dirname(__file__), "checksums.txt")) as manifest:
        hashes = dict(line.split()[::-1] for line in manifest if line.strip())
    for _, pair, month, _ in WINDOWS:
        filename = f"{pair}-1m-{month}.zip"
        with open(os.path.join(data_dir, filename), "rb") as archive:
            if hashlib.sha256(archive.read()).hexdigest() != hashes[filename]:
                raise ValueError(f"Archive checksum mismatch for {filename}")
    records = []
    cache = {}
    for coin, pair, month, kind in WINDOWS:
        rows1m = cache[pair, month] = load(data_dir, pair, month)
        for tf in TF_MIN:
            rows = resample(rows1m, TF_MIN[tf])
            variants = VARIANTS if tf == "1m" else [BASE]
            for tier1, tier2 in variants:
                r = simulate(rows, tier1, tier2, tf)
                ex = "; ".join(f"{fmt_ts(t + 59999)} @{c:.5f} x{q:.0f}" for t, c, q in r["exits"])
                records.append({
                    "stablecoin": coin, "pair": pair, "window": month, "window_kind": kind,
                    "timeframe": tf, "tier1": tier1, "tier2": tier2,
                    "bars": len(rows), "min_low": round(r["min_low"], 5),
                    "min_close": round(r["min_close"], 5), "final_close": round(r["final_close"], 5),
                    "exits": ex, "exit_count": len(r["exits"]), "reentries": r["reentries"],
                    "fees_usdt": round(r["fees"], 2), "guard_end_usdt": round(r["end_value"], 2),
                    "hold_trough_usdt": round(r["hold_trough"], 2),
                    "hold_end_usdt": round(r["hold_end"], 2),
                    "guard_vs_hold_end": round(r["end_value"] - r["hold_end"], 2),
                    "guard_end_minus_hold_trough": round(r["end_value"] - r["hold_trough"], 2),
                    "method": "simulation (close fills, 0.1% fee)",
                })
    with open(out_csv, "w", newline="") as f:
        w = csv.DictWriter(f, lineterminator="\n", fieldnames=list(records[0].keys())); w.writeheader(); w.writerows(records)
    print(f"{len(records)} records -> {out_csv}")
    # Sensitivity: slippage, fees, tier-1 confirmation (1m, base tiers, 20 windows)
    sens = []
    scenarios = ([("slippage_bps", s, dict(slip_bps=s)) for s in (0, 10, 25, 50, 100)]
                 + [("fee_rate", f, dict(fee_rate=f)) for f in (D("0.0005"), D("0.001"), D("0.002"))]
                 + [("confirm_bars", c, dict(confirm=c)) for c in (1, 2, 3, 5, 10)])
    normal_count = sum(w[3] == "normal" for w in WINDOWS)
    for kind, value, kw in scenarios:
        diffs, fees, false_exits = [], D(0), 0
        for coin, pair, month, wkind in WINDOWS:
            r = simulate(cache[pair, month], BASE[0], BASE[1], "1m", **kw)
            diffs.append((coin, month, r["end_value"] - r["hold_end"]))
            fees += r["fees"]
            if wkind == "normal" and r["exits"]:
                false_exits += 1
        sens.append({"scenario": kind, "value": value,
                     "sum_guard_vs_hold": round(sum(d for _, _, d in diffs), 2),
                     "sum_excl_ust_collapse": round(sum(d for c, m, d in diffs if not (c == "UST" and m == "2022-05")), 2),
                     "ust_collapse_diff": round([d for c, m, d in diffs if c == "UST" and m == "2022-05"][0], 2),
                     "total_fees_usdt": round(fees, 2), "false_exit_normal_windows": f"{false_exits}/{normal_count}"})
    sens_path = os.path.join(os.path.dirname(os.path.abspath(out_csv)), "sensitivity.csv")
    with open(sens_path, "w", newline="") as f:
        w = csv.DictWriter(f, lineterminator="\n", fieldnames=list(sens[0].keys())); w.writeheader(); w.writerows(sens)
    print(f"{len(sens)} sensitivity rows -> {sens_path}")
    for s in sens: print(s)
    base_recs = [r for r in records if (r["tier1"], r["tier2"]) == BASE and r["timeframe"] == "1m"]
    for r in base_recs:
        print(r["stablecoin"], r["window"], r["window_kind"][:28], "minlow", r["min_low"],
              "exits", r["exit_count"], "guard", r["guard_end_usdt"], "hold_end", r["hold_end_usdt"],
              "diff", r["guard_vs_hold_end"], "fees", r["fees_usdt"])

if __name__ == "__main__":
    main()
