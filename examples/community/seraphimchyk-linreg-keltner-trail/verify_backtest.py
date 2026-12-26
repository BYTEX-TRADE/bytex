#!/usr/bin/env python3
"""
Independent decimal accounting and determinism verifier for
examples/community/seraphimchyk-linreg-keltner-trail.

Reconstructs ending cash, total commissions, realized P&L, and per-year breakdown
strictly from the raw fill events in result.json using exact Decimal arithmetic.
Optionally compares two result.json files to assert deterministic replay.
"""

from __future__ import annotations

import argparse
import json
import sys
from datetime import datetime, timezone
from decimal import Decimal
from pathlib import Path

TOL = Decimal("0.00000001")


def parse_money(text: str) -> tuple[Decimal, str]:
    parts = text.strip().split()
    return Decimal(parts[0]), parts[1]


def verify_single(result_path: Path) -> int:
    data = json.loads(result_path.read_text(encoding="utf-8"))
    if data.get("faultedStrategies"):
        print("FAIL: faultedStrategies is non-empty:", data["faultedStrategies"])
        return 1

    usdt = next(c for c in data["currencies"] if c["currency"] == "USDT")
    start_usdt = Decimal(str(usdt["startingBalance"]))
    reported_end = Decimal(str(usdt["endingBalance"]))
    reported_realized = Decimal(str(usdt["realizedPnl"]))
    reported_fees = Decimal(str(usdt["totalCommissions"]))

    cash = start_usdt
    btc = Decimal("0")
    total_fees = Decimal("0")
    for fill in data["fills"]:
        qty = Decimal(str(fill["lastQty"]))
        px = Decimal(str(fill["lastPx"]))
        fee, fee_ccy = parse_money(fill["commission"])
        assert fee_ccy == "USDT", f"Unexpected fee currency: {fee_ccy}"
        notional = qty * px
        if fill["side"] == "buy":
            cash -= notional + fee
            btc += qty
        elif fill["side"] == "sell":
            cash += notional - fee
            btc -= qty
        else:
            raise ValueError(f"Unknown side: {fill['side']}")
        total_fees += fee

    realized_from_positions = sum(
        (parse_money(p["realizedPnl"])[0] for p in data["positions"]),
        Decimal("0"),
    )
    reconstructed_pnl = cash - start_usdt

    # Year-by-year breakdown by closing timestamp (UTC)
    by_year: dict[int, list[Decimal]] = {}
    for pos in data["positions"]:
        close_dt = datetime.fromtimestamp(pos["tsClosed"] / 1e9, tz=timezone.utc)
        pnl, _ = parse_money(pos["realizedPnl"])
        by_year.setdefault(close_dt.year, []).append(pnl)

    print("=" * 72)
    print("INDEPENDENT DECIMAL ACCOUNTING AUDIT")
    print("=" * 72)
    print(f"Fills checked             : {len(data['fills'])}")
    print(f"Positions checked         : {len(data['positions'])}")
    print(f"Ending BTC residual       : {btc}")
    print(f"Reconstructed ending USDT : {cash:.8f} (engine: {reported_end:.8f}, diff={abs(cash - reported_end):.8f})")
    print(f"Reconstructed total fees  : {total_fees:.8f} (engine: {reported_fees:.8f}, diff={abs(total_fees - reported_fees):.8f})")
    print(f"Reconstructed realized PnL: {reconstructed_pnl:.8f} (engine: {reported_realized:.8f}, diff={abs(reconstructed_pnl - reported_realized):.8f})")
    print(f"Sum of position PnLs      : {realized_from_positions:.8f} (diff={abs(realized_from_positions - reported_realized):.8f})")
    print("\nYear-by-year closed positions (UTC close year):")
    for yr in sorted(by_year):
        pnls = by_year[yr]
        wins = sum(1 for x in pnls if x > 0)
        losses = sum(1 for x in pnls if x <= 0)
        net = sum(pnls, Decimal("0"))
        print(f"  {yr}: positions={len(pnls):2d}  winners={wins:2d}  losers={losses:2d}  win_rate={100*wins/len(pnls):5.1f}%  realized_pnl={net:+.2f} USDT")

    assert btc == Decimal("0"), f"Non-zero ending BTC position: {btc}"
    assert abs(cash - reported_end) <= TOL, "Ending USDT mismatch"
    assert abs(total_fees - reported_fees) <= TOL, "Commission total mismatch"
    assert abs(reconstructed_pnl - reported_realized) <= TOL, "Realized PnL mismatch"
    assert abs(realized_from_positions - reported_realized) <= TOL, "Position PnL sum mismatch"
    print("\nACCOUNTING VERIFICATION: 100% EXACT MATCH (<= 1e-8 USDT)")
    return 0


def verify_determinism(first_path: Path, second_path: Path) -> None:
    d1 = json.loads(first_path.read_text(encoding="utf-8"))
    d2 = json.loads(second_path.read_text(encoding="utf-8"))
    for key in ("iterations", "totalOrders", "totalPositions", "currencies", "trades", "orders", "fills", "positions"):
        assert d1[key] == d2[key], f"Non-deterministic field: {key}"
    print("DETERMINISM VERIFICATION: 100% BIT-FOR-BIT IDENTICAL ACROSS TWO RUNS")


def main() -> int:
    parser = argparse.ArgumentParser(description="Verify backtest accounting and determinism.")
    parser.add_argument("result", type=Path, help="Path to result.json")
    parser.add_argument("--compare", type=Path, help="Optional second result.json to assert determinism.")
    args = parser.parse_args()

    rc = verify_single(args.result)
    if rc != 0:
        return rc
    if args.compare:
        verify_determinism(args.result, args.compare)
    return 0


if __name__ == "__main__":
    sys.exit(main())
