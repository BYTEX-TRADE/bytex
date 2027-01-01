#!/usr/bin/env python3
"""Independent replay/audit of the committed backtest report against the raw CSV.

Stdlib only. Run from the repository root:
    python examples/community/athmabhiram1-chop-grid-killswitch/check.py
    python .../check.py --report-dir reports/chop-grid-btc15m-2023-2025-main \
        --csv examples/community/athmabhiram1-chop-grid-killswitch/btcusdt-15m.csv
        --result examples/community/athmabhiram1-chop-grid-killswitch/result.json
    python .../check.py --compare reports-det/chop-grid-btc15m-2023-2025-main

Determinism (run the main backtest twice, then compare):
    dotnet run --project src/Bytex.Cli -- backtest \
      --config examples/community/athmabhiram1-chop-grid-killswitch/backtest.json \
      --output ./reports --document-diagnostics
    dotnet run --project src/Bytex.Cli -- backtest \
      --config examples/community/athmabhiram1-chop-grid-killswitch/backtest.json \
      --output ./reports-det --document-diagnostics
    python examples/community/athmabhiram1-chop-grid-killswitch/check.py \
      --compare reports-det/chop-grid-btc15m-2023-2025-main

Checks (each prints PASS/FAIL; exit 1 if any FAIL):
 1. CSV: SHA-256 hash, bar count, first/last close-stamp timestamps, and gaps
    (15m spacing; exactly the documented gaps are allowed, nothing else).
    Defaults pin the 2023-2025 main CSV; override with --csv-sha256,
    --expected-bars, --first-ts, --last-ts, --expected-gaps for other windows
    (e.g. the 2026 out-of-sample CSV documented in README section 10).
 2. Accounting: recompute ending cash and total commissions from fills.csv alone
    (100000 - buy notionals - buy fees + sell notionals - sell fees; final BTC 0)
    and compare to result.json currencies[USDT]. Per-fill fee = 0.001*exec value.
 3. Every fill price inside [low, high] of the raw bar containing its timestamp.
    CSV timestamps are bar CLOSE stamps (open+15m, the engine adapter's stamp),
    and fill event times are bar stamps, so the aligned bucket is the bar itself.
 4. Positions: sum(RealizedPnl) == result realized PnL; max peak qty <= 0.08 BTC
    (8 levels x 0.01); no position held across a UTC midnight (session close).
 5. Decisions (if decisions.jsonl present): grid arm bounds equal prior-96-bar
    range high/low (exclude current bar) for every arm; count arms whose 96-bar
    linreg R-squared (incl. current close) is >= 0.35 -- expected small: the
    flow.latch holds the grid through brief gate flickers until a reset.
 6. Yearly equity slices from result.json equityCurves.
 7. --compare DIR: normalized result.json hash equality (runStarted/runFinished/
    elapsedSeconds removed) and byte-identical fills.csv between two runs.
"""
import argparse, csv, hashlib, json, sys
from datetime import datetime, timezone
from pathlib import Path

EPOCH_DAY_BAR_MS = 86_400_000
BAR_MS = 900_000

# Defaults pin the committed 2023-2025 main CSV (close-stamped; see README §6).
DEF_BARS = 105211
DEF_FIRST = 1672532100000   # 2023-01-01T00:15:00Z close stamp (first bar opens 00:00)
DEF_LAST = 1767225600000    # 2026-01-01T00:00:00Z close stamp (last bar opens 2025-12-31T23:45Z)
DEF_SHA256 = "6390f64894417cb4e39f27885a5606709d50b380f16f0c86958190d84c7ca25f"
DEF_GAPS = "1679661900000:1679667300000"  # 2023-03-24 12:45 -> 14:15 close stamps (exchange halt)


def ts_ms(s: str) -> int:
    return int(datetime.fromisoformat(s.replace("Z", "+00:00")).timestamp() * 1000)


def main() -> int:
    here = Path(__file__).resolve().parent
    root = here.parents[2]  # examples/community/<dir> -> repo root
    ap = argparse.ArgumentParser()
    ap.add_argument("--csv", default=str(here / "btcusdt-15m.csv"))
    ap.add_argument("--report-dir", default=str(root / "reports" / "chop-grid-btc15m-2023-2025-main"))
    ap.add_argument("--result", default=str(here / "result.json"))
    ap.add_argument("--compare", default="")
    ap.add_argument("--csv-sha256", default=DEF_SHA256)
    ap.add_argument("--expected-bars", type=int, default=DEF_BARS)
    ap.add_argument("--first-ts", type=int, default=DEF_FIRST)
    ap.add_argument("--last-ts", type=int, default=DEF_LAST)
    ap.add_argument("--expected-gaps", default=DEF_GAPS,
                    help="'start:end,start:end' close-stamp gaps allowed; empty string means none")
    a = ap.parse_args()
    fails = []

    def check(name, ok, detail=""):
        print(f"{'PASS' if ok else 'FAIL'}  {name}  {detail}")
        if not ok:
            fails.append(name)

    # 1. CSV integrity: hash, endpoints, count, exact gap set
    digest = hashlib.sha256(Path(a.csv).read_bytes()).hexdigest()
    check("csv sha256", digest == a.csv_sha256, f"sha256={digest[:16]}... expected={a.csv_sha256[:16]}...")
    bars = list(csv.DictReader(open(a.csv)))
    ts = [int(b["timestamp"]) for b in bars]
    gaps = [(ts[i - 1], ts[i]) for i in range(1, len(ts)) if ts[i] - ts[i - 1] != BAR_MS]
    expected_gaps = []
    if a.expected_gaps.strip():
        for part in a.expected_gaps.split(","):
            s, e = part.split(":")
            expected_gaps.append((int(s), int(e)))
    check("csv endpoints", ts[0] == a.first_ts and ts[-1] == a.last_ts,
          f"first={ts[0]} (exp {a.first_ts}) last={ts[-1]} (exp {a.last_ts})")
    check("csv bars", len(bars) == a.expected_bars and gaps == expected_gaps,
          f"n={len(bars)} (exp {a.expected_bars}) gaps={gaps} (exp {expected_gaps})")
    for x, y in gaps:
        print(f"     gap {datetime.fromtimestamp(x/1000, timezone.utc)} -> {datetime.fromtimestamp(y/1000, timezone.utc)} ({(y-x)//BAR_MS} bars apart)")

    result = json.load(open(a.result))
    usdt = next(c for c in result["currencies"] if c["currency"] == "USDT")
    rep = Path(a.report_dir)

    # 2. Accounting from fills alone
    fills = list(csv.DictReader(open(rep / "fills.csv")))
    buy_not = sell_not = fees = btc = 0.0
    fee_bad = 0
    for f in fills:
        q, p = float(f["LastQty"]), float(f["LastPx"])
        fee = float(f["Commission"].split()[0])
        if abs(fee - 0.001 * q * p) > 1e-6:
            fee_bad += 1
        fees += fee
        if f["Side"] == "Buy":
            buy_not += q * p; btc += q
        else:
            sell_not += q * p; btc -= q
    end_cash = 100000 - buy_not + sell_not - fees
    check("accounting ending cash", abs(end_cash - float(usdt["endingBalance"])) < 0.01,
          f"recomputed={end_cash:.7f} result={usdt['endingBalance']} fees_recomputed={fees:.7f} result_fees={usdt['totalCommissions']}")
    check("accounting fees", abs(fees - float(usdt["totalCommissions"])) < 0.01 and fee_bad == 0,
          f"fills={len(fills)} per-fill-fee-mismatches={fee_bad}")
    check("flat at end", abs(btc) < 1e-9, f"final BTC={btc}")

    # 3. Fill prices inside raw bars (close-stamped: aligned bucket == the bar's own stamp)
    by_ts = {int(b["timestamp"]): b for b in bars}
    outside = 0
    for f in fills:
        t = ts_ms(f["EventTime"])
        bucket = t - (t % BAR_MS)
        bar = by_ts.get(bucket)
        if bar is None or not (float(bar["low"]) - 1e-9 <= float(f["LastPx"]) <= float(bar["high"]) + 1e-9):
            outside += 1
    check("fill prices within bars", outside == 0, f"outside={outside}/{len(fills)}")

    # 4. Positions
    pos = list(csv.DictReader(open(rep / "positions.csv")))
    rpnl = sum(float(p["RealizedPnl"].split()[0]) for p in pos)
    peak = max(float(p["PeakQuantity"]) for p in pos)
    across = sum(1 for p in pos if ts_ms(p["TsClosed"]) // EPOCH_DAY_BAR_MS != ts_ms(p["TsOpened"]) // EPOCH_DAY_BAR_MS)
    check("positions realized sum", abs(rpnl - float(usdt["realizedPnl"])) < 0.01,
          f"positions={len(pos)} sum={rpnl:.7f}")
    check("peak qty <= 8x0.01", peak <= 0.08 + 1e-12, f"max peak={peak}")
    check("no position across UTC midnight", across == 0, f"cross-midnight={across}")

    # 5. Decisions: arm bounds + R2 audit
    dec_path = rep / "decisions.jsonl"
    if dec_path.exists():
        idx = {int(b["timestamp"]): i for i, b in enumerate(bars)}
        closes = [float(b["close"]) for b in bars]
        def r2(vals):
            n = len(vals); mx = (n - 1) / 2; my = sum(vals) / n
            sxy = sum((i - mx) * (v - my) for i, v in enumerate(vals))
            sxx = sum((i - mx) ** 2 for i in range(n)); syy = sum((v - my) ** 2 for v in vals)
            return sxy * sxy / (sxx * syy) if syy else 0.0
        arms = [json.loads(l) for l in open(dec_path) if "grid armed" in l]
        bound_bad = r2_high = audited = 0
        for d in arms:
            i = idx.get(ts_ms(d["at"]))
            if i is None or i < 96:
                continue
            audited += 1
            lo = min(float(b["low"]) for b in bars[i - 96:i]); hi = max(float(b["high"]) for b in bars[i - 96:i])
            if abs(lo - float(d["values"]["from"])) > 0.011 or abs(hi - float(d["values"]["to"])) > 0.011:
                bound_bad += 1
            if r2(closes[i - 95:i + 1]) >= 0.35:
                r2_high += 1
        check("arm bounds = prior-96 range", bound_bad == 0, f"arms={audited} bound-mismatches={bound_bad}")
        print(f"INFO  arms with incl-current R2>=0.35 (latch persistence): {r2_high}/{audited}")
    else:
        print("INFO  no decisions.jsonl in report-dir; arm audit skipped (rerun with --document-diagnostics)")

    # 6. Yearly equity
    eq = {int(p["timestamp"] // 1_000_000_000): float(p["equity"]) for p in result["equityCurves"]["USDT"]}
    def equity_at(y, m, d):
        t = int(datetime(y, m, d, tzinfo=timezone.utc).timestamp())
        ks = [k for k in eq if k <= t]
        return f"{eq[max(ks)]:.2f}" if ks else "n/a"
    print(f"INFO  equity 2023-12-31={equity_at(2024,1,1)} 2024-12-31={equity_at(2025,1,1)} 2025-12-31={equity_at(2026,1,1)} 2026-12-31={equity_at(2027,1,1)}")

    # 7. Determinism compare
    if a.compare:
        other = Path(a.compare)
        def norm_hash(p):
            r = json.load(open(p))
            for k in ("runStarted", "runFinished", "elapsedSeconds"):
                r.pop(k, None)
            return hashlib.sha256(json.dumps(r, sort_keys=True).encode()).hexdigest()
        h1, h2 = norm_hash(rep / "result.json"), norm_hash(other / "result.json")
        f1 = hashlib.sha256((rep / "fills.csv").read_bytes()).hexdigest()
        f2 = hashlib.sha256((other / "fills.csv").read_bytes()).hexdigest()
        check("determinism normalized result.json", h1 == h2, f"{h1} vs {h2}")
        check("determinism fills.csv identical", f1 == f2, f"{f1} vs {f2}")

    print("RESULT:", "FAIL " + ",".join(fails) if fails else "ALL CHECKS PASS")
    return 1 if fails else 0


if __name__ == "__main__":
    raise SystemExit(main())
