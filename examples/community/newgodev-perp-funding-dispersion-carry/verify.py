#!/usr/bin/env python3
"""
Independent offline Decimal verifier for newgodev-perp-funding-dispersion-carry.

Verifies:
  1. Accounting reconciliation of result.json (balances, realized/unrealized/total PnL, return%).
  2. Maker vs Taker fill breakdown and total commission reconciliation from fills.csv.
  3. Funding settlement cash-flow decomposition from funding.csv.
  4. Independent pure-Decimal Max Drawdown recomputation from equity_USDT.csv.
  5. Optional 2-run bit-for-bit determinism across all CSV artifacts and timing-stripped result.json.
  6. Canonical LF SHA-256 digest of result.json.

Uses only the Python standard library and exact Decimal arithmetic.
"""

from __future__ import annotations

import argparse
import csv
import hashlib
import json
import sys
from decimal import Decimal
from pathlib import Path
from typing import Any

TIMING_KEYS = {"runStarted", "runFinished", "elapsedSeconds"}
DETERMINISM_CSVS = (
    "orders.csv",
    "fills.csv",
    "positions.csv",
    "accounts.csv",
    "funding.csv",
    "equity_USDT.csv",
    "liquidations.csv",
)


def parse_decimal_money(raw: str) -> Decimal:
    text = (raw or "").strip()
    if not text:
        return Decimal("0")
    token = text.split()[0]
    return Decimal(token)


def sha256_lf_bytes(path: Path) -> str:
    raw = path.read_bytes().replace(b"\r\n", b"\n")
    return hashlib.sha256(raw).hexdigest()


def load_result_json(path: Path) -> dict[str, Any]:
    return json.loads(path.read_text(encoding="utf-8"), parse_float=Decimal, parse_int=Decimal)


def canonical_result_without_timing(path: Path) -> str:
    data = json.loads(path.read_text(encoding="utf-8"))
    for k in TIMING_KEYS:
        data.pop(k, None)
    return json.dumps(data, sort_keys=True, separators=(",", ":"))


def read_csv_rows(path: Path) -> list[dict[str, str]]:
    if not path.exists():
        return []
    with path.open("r", encoding="utf-8", newline="") as f:
        return list(csv.DictReader(f))


def pick_col(row: dict[str, str], *candidates: str) -> str:
    lower_map = {k.lower(): v for k, v in row.items()}
    for cand in candidates:
        if cand in row:
            return row[cand]
        if cand.lower() in lower_map:
            return lower_map[cand.lower()]
    return ""


def verify_single_run(report_dir: Path) -> dict[str, Any]:
    errors: list[str] = []
    result_path = report_dir / "result.json"
    if not result_path.exists():
        raise FileNotFoundError(f"Missing result.json in {report_dir}")

    result = load_result_json(result_path)
    faulted = result.get("faultedStrategies", [])
    if faulted:
        errors.append(f"Faulted strategies detected: {faulted}")

    liq_rows = read_csv_rows(report_dir / "liquidations.csv")
    if liq_rows:
        errors.append(f"Unexpected liquidations detected: {len(liq_rows)}")

    currencies = result.get("currencies", [])
    usdt = next((c for c in currencies if c.get("currency") == "USDT"), None)
    if usdt is None:
        errors.append("Missing USDT entry in result.json currencies[]")
        return {"passed": False, "errors": errors}

    start_bal = Decimal(usdt["startingBalance"])
    end_bal = Decimal(usdt["endingBalance"])
    realized = Decimal(usdt["realizedPnl"])
    unrealized = Decimal(usdt["unrealizedPnl"])
    total_pnl = Decimal(usdt["totalPnl"])
    total_comm = Decimal(usdt["totalCommissions"])
    ret_pct = Decimal(usdt["returnPercent"])
    reported_dd = Decimal(usdt["maxDrawdown"])
    reported_dd_pct = Decimal(usdt["maxDrawdownPercent"])

    tol = Decimal("0.01")
    if abs((end_bal - start_bal) - realized) > tol:
        errors.append(f"Balance identity mismatch: end-start={end_bal - start_bal} vs realized={realized}")
    if abs((realized + unrealized) - total_pnl) > tol:
        errors.append(f"TotalPnL identity mismatch: realized+unrealized={realized + unrealized} vs totalPnl={total_pnl}")
    if start_bal > 0:
        expected_ret = (total_pnl / start_bal) * Decimal("100")
        if abs(expected_ret - ret_pct) > Decimal("0.0001"):
            errors.append(f"ReturnPercent mismatch: expected={expected_ret} vs reported={ret_pct}")

    # Analyze fills.csv (Maker vs Taker + Commissions)
    fill_rows = read_csv_rows(report_dir / "fills.csv")
    maker_fills = 0
    taker_fills = 0
    other_fills = 0
    comm_sum = Decimal("0")
    for row in fill_rows:
        liq = pick_col(row, "LiquiditySide", "liquiditySide").strip().lower()
        if liq == "maker":
            maker_fills += 1
        elif liq == "taker":
            taker_fills += 1
        else:
            other_fills += 1
        comm_val = parse_decimal_money(pick_col(row, "Commission", "commission"))
        comm_sum += abs(comm_val)

    if fill_rows and abs(comm_sum - abs(total_comm)) > Decimal("0.05"):
        errors.append(f"Commission sum mismatch: fills.csv={comm_sum} vs result.json={total_comm}")

    total_fills = len(fill_rows)
    maker_ratio_pct = (Decimal(maker_fills) * Decimal("100") / Decimal(total_fills)) if total_fills > 0 else Decimal("0")

    # Analyze funding.csv
    funding_rows = read_csv_rows(report_dir / "funding.csv")
    funding_net = Decimal("0")
    funding_collected = Decimal("0")
    funding_paid = Decimal("0")
    funding_symbols: set[str] = set()
    for row in funding_rows:
        amt = parse_decimal_money(pick_col(row, "Amount", "amount"))
        funding_net += amt
        if amt > 0:
            funding_collected += amt
        elif amt < 0:
            funding_paid += amt
        mk = pick_col(row, "MarketKey", "marketKey").strip()
        if mk:
            funding_symbols.add(mk)

    # Analyze positions.csv
    pos_rows = read_csv_rows(report_dir / "positions.csv")
    long_pos = 0
    short_pos = 0
    traded_symbols: set[str] = set()
    for row in pos_rows:
        es = pick_col(row, "EntrySide", "entrySide").strip().lower()
        if es == "long":
            long_pos += 1
        elif es == "short":
            short_pos += 1
        mk = pick_col(row, "MarketKey", "marketKey").strip()
        if mk:
            traded_symbols.add(mk)

    # Recompute exact peak-to-trough Max Drawdown from equity_USDT.csv
    eq_rows = read_csv_rows(report_dir / "equity_USDT.csv")
    peak = Decimal("-1")
    recomputed_dd = Decimal("0")
    recomputed_dd_pct = Decimal("0")
    for row in eq_rows:
        eq = parse_decimal_money(pick_col(row, "Equity", "equity"))
        if peak < 0 or eq > peak:
            peak = eq
        dd = peak - eq
        if dd > recomputed_dd:
            recomputed_dd = dd
        if peak > 0:
            dd_pct = (dd / peak) * Decimal("100")
            if dd_pct > recomputed_dd_pct:
                recomputed_dd_pct = dd_pct

    if eq_rows:
        if abs(recomputed_dd - reported_dd) > Decimal("0.05"):
            errors.append(f"MaxDrawdown mismatch: equity_USDT.csv={recomputed_dd} vs result.json={reported_dd}")
        if abs(recomputed_dd_pct - reported_dd_pct) > Decimal("0.01"):
            errors.append(f"MaxDrawdownPercent mismatch: equity_USDT.csv={recomputed_dd_pct} vs result.json={reported_dd_pct}")

    return {
        "passed": len(errors) == 0,
        "errors": errors,
        "resultSha256Lf": sha256_lf_bytes(result_path),
        "canonicalSha256": hashlib.sha256(canonical_result_without_timing(result_path).encode("utf-8")).hexdigest(),
        "runId": result.get("runId"),
        "startingBalance": str(start_bal),
        "endingBalance": str(end_bal),
        "totalPnl": str(total_pnl),
        "returnPercent": str(ret_pct),
        "totalCommissions": str(total_comm),
        "maxDrawdownPercent": str(reported_dd_pct),
        "recomputedMaxDrawdownPercent": f"{recomputed_dd_pct:.6f}",
        "sharpeRatio": str(usdt.get("sharpeRatio")),
        "sortinoRatio": str(usdt.get("sortinoRatio")),
        "profitFactor": str(usdt.get("profitFactor")),
        "totalOrders": int(result.get("totalOrders", 0)),
        "totalPositions": int(result.get("totalPositions", 0)),
        "longPositions": long_pos,
        "shortPositions": short_pos,
        "distinctTradedSymbols": len(traded_symbols),
        "totalFills": total_fills,
        "makerFills": maker_fills,
        "takerFills": taker_fills,
        "otherFills": other_fills,
        "makerRatioPercent": f"{maker_ratio_pct:.2f}",
        "fundingPayments": len(funding_rows),
        "fundingSymbols": len(funding_symbols),
        "fundingCollectedUsdt": f"{funding_collected:.4f}",
        "fundingPaidUsdt": f"{funding_paid:.4f}",
        "fundingNetUsdt": f"{funding_net:.4f}",
        "liquidations": len(liq_rows),
    }


def verify_determinism(run1: Path, run2: Path) -> list[str]:
    diffs: list[str] = []
    c1 = canonical_result_without_timing(run1 / "result.json")
    c2 = canonical_result_without_timing(run2 / "result.json")
    if c1 != c2:
        diffs.append("Timing-stripped result.json differs between run1 and run2")

    for name in DETERMINISM_CSVS:
        p1 = run1 / name
        p2 = run2 / name
        if p1.exists() != p2.exists():
            diffs.append(f"Presence mismatch for {name}: run1={p1.exists()} run2={p2.exists()}")
            continue
        if p1.exists():
            h1 = sha256_lf_bytes(p1)
            h2 = sha256_lf_bytes(p2)
            if h1 != h2:
                diffs.append(f"CSV content mismatch for {name}: {h1} != {h2}")
    return diffs


def main() -> int:
    parser = argparse.ArgumentParser(description="Verify FundingDispersionCarry backtest artifacts with exact Decimal math.")
    parser.add_argument("--run1", type=Path, default=Path("./reports"), help="Primary reports directory (default: ./reports)")
    parser.add_argument("--run2", type=Path, default=None, help="Optional second reports directory for 2-run bit-for-bit determinism check")
    parser.add_argument("--json", action="store_true", help="Emit machine-readable JSON output")
    args = parser.parse_args()

    summary = verify_single_run(args.run1)
    if args.run2 is not None:
        det_diffs = verify_determinism(args.run1, args.run2)
        summary["determinismChecked"] = True
        summary["determinismPassed"] = len(det_diffs) == 0
        if det_diffs:
            summary["errors"].extend(det_diffs)
            summary["passed"] = False
    else:
        summary["determinismChecked"] = False

    if args.json:
        print(json.dumps(summary, indent=2))
    else:
        status = "PASS" if summary["passed"] else "FAIL"
        print(f"[{status}] FundingDispersionCarry independent Decimal verification")
        print(f"  Run ID                : {summary.get('runId')}")
        print(f"  result.json SHA256(LF): {summary.get('resultSha256Lf')}")
        print(f"  Return / Total PnL    : {summary.get('returnPercent')}% ({summary.get('totalPnl')} USDT)")
        print(f"  Max DD (recomputed)   : {summary.get('maxDrawdownPercent')}% ({summary.get('recomputedMaxDrawdownPercent')}%)")
        print(f"  Sharpe / Sortino / PF : {summary.get('sharpeRatio')} / {summary.get('sortinoRatio')} / {summary.get('profitFactor')}")
        print(f"  Orders / Positions    : {summary.get('totalOrders')} / {summary.get('totalPositions')} (L={summary.get('longPositions')}, S={summary.get('shortPositions')}, {summary.get('distinctTradedSymbols')} symbols)")
        print(f"  Fills (Maker / Taker) : {summary.get('totalFills')} ({summary.get('makerFills')} Maker / {summary.get('takerFills')} Taker = {summary.get('makerRatioPercent')}% Maker)")
        print(f"  Commissions           : {summary.get('totalCommissions')} USDT")
        print(f"  Funding Net / Gross   : {summary.get('fundingNetUsdt')} USDT (+{summary.get('fundingCollectedUsdt')} / {summary.get('fundingPaidUsdt')}, {summary.get('fundingPayments')} payments across {summary.get('fundingSymbols')} symbols)")
        print(f"  Liquidations          : {summary.get('liquidations')}")
        if summary.get("determinismChecked"):
            print(f"  2-Run Determinism     : {'PASS (bit-for-bit identical)' if summary.get('determinismPassed') else 'FAIL'}")
        if summary["errors"]:
            for err in summary["errors"]:
                print(f"  ERROR: {err}", file=sys.stderr)

    return 0 if summary["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
