#!/usr/bin/env python3
"""Independent Python mirror of the liquidity-sweep-reclaim Bytex document.

Indicator formulas copied from engine source semantics (read-only study):
- EMA: seed = first close, alpha = 2/(p+1), ready at count>=p
- ATR: Wilder-style Value += (TR-Value)/min(count,p), ready count>=p
- RSI: Wilder sums (avgGain/avgLoss stored as sums), ready changes>=p

Execution model (conservative, stated in README):
- signal evaluated at bar close; entry market at NEXT bar open + 2bp slippage
- fee 0.10% per side on notional
- resting stop/target checked intrabar from entry bar; if both touched in one
  bar, stop fills first; gap through stop fills at bar open
- breakeven trail: at a bar close with profit >= 1R, stop moves to entry
  (effective next bar), mirroring risk.exit trail evaluation at bar close
- time stop: exit at close of entry_bar + time_stop_bars
- sizing: qty = risk_pct% * equity / (1.2*ATR_signal), capped at
  max_notional_pct% of equity at signal close; one position, long only
- cooldown: no new signal for cooldown_bars bars after a losing exit
"""
import csv, json, math, sys
from dataclasses import dataclass, field
from datetime import datetime, timezone
from pathlib import Path

DATA = Path(__file__).parent / "data/BTCUSDT-4h-2022-01_2026-11.csv"

@dataclass
class Params:
    lookback: int = 36
    ema_period: int = 50
    ema_factor: float = 0.97
    atr_period: int = 14
    atr_pct_cap: float = 2.5      # percent
    rsi_period: int = 14
    close_pos_min: float = 0.5    # close in upper half of bar range
    sweep_depth_atr: float = 0.3  # sweep must undercut prior low by >= this * ATR
    rsi_cap: float = 45.0         # sweep trigger requires RSI below this
    rsi_reclaim_level: float = 30.0  # second trigger: RSI crosses up through this
    risk_pct: float = 0.75
    max_notional_pct: float = 50.0
    stop_atr_mult: float = 1.2
    target_r: float = 2.5
    trail_after_r: float = 1.0    # 0 disables
    time_stop_bars: int = 42
    cooldown_bars: int = 6
    fee_rate: float = 0.001
    slippage_bps: float = 2.0
    start_equity: float = 100_000.0

def load_bars(path=DATA):
    bars = []
    with open(path) as f:
        for row in csv.DictReader(f):
            bars.append({
                "ts": int(row["timestamp"]), "o": float(row["open"]), "h": float(row["high"]),
                "l": float(row["low"]), "c": float(row["close"]), "v": float(row["volume"])})
    return bars

def indicators(bars, p: Params):
    n = len(bars)
    ema = [None]*n; atr = [None]*n; rsi = [None]*n
    alpha = 2/(p.ema_period+1); ev = None
    atr_v = 0.0; prev_c = None
    avg_gain = avg_loss = 0.0; last = None; rcount = 0; rsi_v = 0.0
    for i, b in enumerate(bars):
        c = b["c"]
        ev = c if ev is None else alpha*c + (1-alpha)*ev
        if i+1 >= p.ema_period: ema[i] = ev
        tr = b["h"]-b["l"]
        if prev_c is not None:
            tr = max(tr, abs(b["h"]-prev_c), abs(b["l"]-prev_c))
        prev_c = c
        atr_v += (tr-atr_v)/min(i+1, p.atr_period)
        if i+1 >= p.atr_period: atr[i] = atr_v
        if last is None:
            last = c
        else:
            ch = c-last; last = c
            gain = ch if ch > 0 else 0.0; loss = -ch if ch < 0 else 0.0
            rcount += 1
            if rcount <= p.rsi_period:
                avg_gain += gain; avg_loss += loss
            else:
                avg_gain += gain - avg_gain/p.rsi_period
                avg_loss += loss - avg_loss/p.rsi_period
            if ch != 0 or rcount == 1:
                rsi_v = 100.0 if avg_loss == 0 else avg_gain/(avg_gain+avg_loss)*100
            if rcount >= p.rsi_period: rsi[i] = rsi_v
    return ema, atr, rsi

def signals(bars, p: Params):
    ema, atr, rsi = indicators(bars, p)
    sig = []
    for i, b in enumerate(bars):
        if i < p.lookback or ema[i] is None or atr[i] is None or rsi[i] is None or rsi[i-1] is None:
            continue
        prior_low = min(x["l"] for x in bars[i-p.lookback:i])
        rng = b["h"]-b["l"]
        trend_ok = b["c"] > p.ema_factor*ema[i]
        sweep = (
            b["l"] < prior_low
            and prior_low - b["l"] >= p.sweep_depth_atr*atr[i]
            and b["c"] > prior_low
            and rng > 0 and b["c"] >= b["l"] + p.close_pos_min*rng
            and trend_ok
            and atr[i]/b["c"]*100 <= p.atr_pct_cap
            and rsi[i] > rsi[i-1]
            and rsi[i] < p.rsi_cap
        )
        rsi_reclaim = rsi[i-1] <= p.rsi_reclaim_level < rsi[i] and trend_ok
        ok = sweep or rsi_reclaim
        if ok:
            sig.append(i)
    return sig, ema, atr, rsi

def run(bars, p: Params, start_idx=0, end_idx=None):
    end_idx = len(bars) if end_idx is None else end_idx
    sig, ema, atr, rsi = signals(bars, p)
    sig_set = {i for i in sig if start_idx <= i < end_idx}
    cash = p.start_equity; qty = 0.0
    pos = None; trades = []; equity_curve = []
    cooldown_until = -1; pending = None
    slip = p.slippage_bps/10000
    for i in range(start_idx, end_idx):
        b = bars[i]
        # entry at open from yesterday's signal
        if pending is not None and pos is None:
            s_idx, s_atr, s_close, eq_at_signal = pending; pending = None
            entry = b["o"]*(1+slip)
            stop_dist = p.stop_atr_mult*s_atr
            q = (p.risk_pct/100*eq_at_signal)/stop_dist
            q = min(q, (p.max_notional_pct/100*eq_at_signal)/s_close)
            cost = q*entry*(1+p.fee_rate)
            if cost > cash:
                q = cash/(entry*(1+p.fee_rate)); cost = q*entry*(1+p.fee_rate)
            if q > 0:
                cash -= cost; qty = q
                pos = {"signal_idx": s_idx, "entry_idx": i, "entry": entry, "qty": q,
                       "stop": entry-stop_dist, "target": entry+p.target_r*stop_dist,
                       "risk_dist": stop_dist, "entry_fee": q*entry*p.fee_rate, "trailed": False}
        # intrabar exits
        if pos is not None:
            exit_price = exit_reason = None
            if b["l"] <= pos["stop"]:
                exit_price = min(b["o"], pos["stop"]) if b["o"] < pos["stop"] else pos["stop"]
                exit_price *= (1-slip); exit_reason = "stop" if not pos["trailed"] else "breakeven_stop"
            elif b["h"] >= pos["target"]:
                exit_price = max(b["o"], pos["target"]) if b["o"] > pos["target"] else pos["target"]
                exit_price *= (1-slip); exit_reason = "target"
            elif i - pos["entry_idx"] >= p.time_stop_bars:
                exit_price = b["c"]*(1-slip); exit_reason = "time_stop"
            if exit_price is not None:
                proceeds = pos["qty"]*exit_price*(1-p.fee_rate)
                cash += proceeds
                pnl = proceeds - pos["qty"]*pos["entry"] - pos["entry_fee"]
                trades.append({**{k: pos[k] for k in ("signal_idx","entry_idx","entry","qty","stop","target")},
                               "exit_idx": i, "exit": exit_price, "reason": exit_reason, "pnl": pnl,
                               "r": pnl/(pos["qty"]*pos["risk_dist"]),
                               "entry_time": bars[pos["entry_idx"]]["ts"], "exit_time": b["ts"]})
                if pnl < 0:
                    cooldown_until = i + p.cooldown_bars
                pos = None; qty = 0.0
            else:
                # breakeven trail judged at bar close
                if p.trail_after_r > 0 and not pos["trailed"] and b["c"] - pos["entry"] >= p.trail_after_r*pos["risk_dist"]:
                    pos["stop"] = pos["entry"]; pos["trailed"] = True
        # signal at close -> pending entry next open
        if pos is None and pending is None and i in sig_set and i >= cooldown_until and i+1 < end_idx:
            eq = cash + qty*b["c"]
            pending = (i, atr[i], b["c"], eq)
        equity_curve.append((b["ts"], cash + qty*b["c"]))
    # force close at end
    if pos is not None:
        b = bars[end_idx-1]; exit_price = b["c"]*(1-slip)
        proceeds = pos["qty"]*exit_price*(1-p.fee_rate); cash += proceeds
        pnl = proceeds - pos["qty"]*pos["entry"] - pos["entry_fee"]
        trades.append({**{k: pos[k] for k in ("signal_idx","entry_idx","entry","qty","stop","target")},
                       "exit_idx": end_idx-1, "exit": exit_price, "reason": "end_of_data", "pnl": pnl,
                       "r": pnl/(pos["qty"]*pos["risk_dist"]),
                       "entry_time": bars[pos["entry_idx"]]["ts"], "exit_time": b["ts"]})
        equity_curve[-1] = (b["ts"], cash)
    return trades, equity_curve, sig

def stats(bars, trades, equity_curve, p: Params):
    eq = [e for _, e in equity_curve]
    peak = eq[0]; max_dd = 0.0; max_dd_pct = 0.0
    for e in eq:
        peak = max(peak, e); dd = peak-e
        if dd > max_dd: max_dd = dd; max_dd_pct = dd/peak*100
    wins = [t for t in trades if t["pnl"] > 0]; losses = [t for t in trades if t["pnl"] <= 0]
    gross_w = sum(t["pnl"] for t in wins); gross_l = -sum(t["pnl"] for t in losses)
    years = (equity_curve[-1][0]-equity_curve[0][0])/(365.25*24*3600*1000)
    total_ret = eq[-1]/p.start_equity - 1
    # daily-ish sharpe from 4h equity returns
    rets = [eq[i]/eq[i-1]-1 for i in range(1, len(eq)) if eq[i-1] > 0]
    mean = sum(rets)/len(rets); var = sum((r-mean)**2 for r in rets)/len(rets)
    sharpe = mean/math.sqrt(var)*math.sqrt(6*365.25) if var > 0 else 0.0
    reasons = {}
    for t in trades: reasons[t["reason"]] = reasons.get(t["reason"], 0)+1
    return {
        "start_equity": p.start_equity, "end_equity": round(eq[-1], 2),
        "net_pnl": round(eq[-1]-p.start_equity, 2), "total_return_pct": round(total_ret*100, 3),
        "cagr_pct": round(((eq[-1]/p.start_equity)**(1/years)-1)*100, 3) if years > 0 else None,
        "max_drawdown_usdt": round(max_dd, 2), "max_drawdown_pct": round(max_dd_pct, 3),
        "trades": len(trades), "wins": len(wins), "losses": len(losses),
        "win_rate_pct": round(len(wins)/len(trades)*100, 2) if trades else None,
        "profit_factor": round(gross_w/gross_l, 3) if gross_l > 0 else None,
        "avg_r": round(sum(t["r"] for t in trades)/len(trades), 3) if trades else None,
        "total_r": round(sum(t["r"] for t in trades), 2),
        "sharpe_4h_annualized": round(sharpe, 3),
        "exit_reasons": reasons,
        "best_trade_pnl": round(max((t["pnl"] for t in trades), default=0), 2),
        "worst_trade_pnl": round(min((t["pnl"] for t in trades), default=0), 2),
    }

def yearly(bars, trades):
    out = {}
    for t in trades:
        y = datetime.fromtimestamp(t["exit_time"]/1000, tz=timezone.utc).year
        d = out.setdefault(y, {"trades": 0, "pnl": 0.0, "wins": 0})
        d["trades"] += 1; d["pnl"] += t["pnl"]; d["wins"] += 1 if t["pnl"] > 0 else 0
    return {y: {"trades": d["trades"], "pnl": round(d["pnl"], 2),
                "win_rate_pct": round(d["wins"]/d["trades"]*100, 1)} for y, d in sorted(out.items())}

if __name__ == "__main__":
    import hashlib
    here = Path(__file__).parent
    bars = load_bars()
    p = Params()
    trades, eq, sig = run(bars, p)
    result = {
        "kind": "independent-python-mirror (NOT the Bytex engine result; engine run pending, see README)",
        "strategy": "liquidity-sweep-reclaim",
        "market": "BTCUSDT spot 4h (Binance public monthly klines, imported as SIM instrument for engine runs)",
        "data_file": "data/BTCUSDT-4h-2022-01_2026-11.csv",
        "data_sha256": hashlib.sha256(DATA.read_bytes()).hexdigest(),
        "bars": len(bars),
        "period_utc": [datetime.fromtimestamp(bars[0]["ts"]/1000, tz=timezone.utc).isoformat(),
                       datetime.fromtimestamp(bars[-1]["ts"]/1000, tz=timezone.utc).isoformat()],
        "signals": len(sig),
        "params": p.__dict__,
        "execution_model": "signal at bar close, entry next bar open +2bp slippage, 0.10% fee/side, "
                           "resting stop/target intrabar (stop first if both touched), breakeven trail "
                           "judged at bar close after 1R, 42-bar time stop, 6-bar cooldown after loss",
        "full_sample": stats(bars, trades, eq, p),
        "yearly": yearly(bars, trades),
    }
    split = next(i for i, b in enumerate(bars) if b["ts"] >= 1735689600000)
    tr_tr, eq_tr, _ = run(bars, p, 0, split)
    tr_te, eq_te, _ = run(bars, p, split, len(bars))
    result["in_sample_2022_2024"] = stats(bars, tr_tr, eq_tr, p)
    result["out_of_sample_2025_2026"] = stats(bars, tr_te, eq_te, p)
    sens = {}
    for label, kw in [("lookback30", {"lookback": 30}), ("lookback42", {"lookback": 42}),
                      ("depth0.25", {"sweep_depth_atr": 0.25}), ("depth0.35", {"sweep_depth_atr": 0.35}),
                      ("rsiCap40", {"rsi_cap": 40}), ("rsiCap50", {"rsi_cap": 50}),
                      ("target2.25", {"target_r": 2.25}), ("target2.75", {"target_r": 2.75}),
                      ("stop1.1", {"stop_atr_mult": 1.1}), ("stop1.3", {"stop_atr_mult": 1.3}),
                      ("fee0.15pct", {"fee_rate": 0.0015}), ("slippage5bp", {"slippage_bps": 5})]:
        pp = Params(**kw); tt, ee, _ = run(bars, pp); ss = stats(bars, tt, ee, pp)
        sens[label] = {k: ss[k] for k in ("profit_factor", "total_return_pct", "max_drawdown_pct", "trades")}
    result["sensitivity"] = sens
    (here / "result.json").write_text(json.dumps(result, indent=2) + "\n")
    with open(here / "trades.csv", "w", newline="") as f:
        w = csv.writer(f)
        w.writerow(["signal_time_utc", "entry_time_utc", "exit_time_utc", "entry", "exit", "qty_btc",
                    "stop", "target", "reason", "pnl_usdt", "r_multiple"])
        for t in trades:
            w.writerow([datetime.fromtimestamp(bars[t["signal_idx"]]["ts"]/1000, tz=timezone.utc).isoformat(),
                        datetime.fromtimestamp(t["entry_time"]/1000, tz=timezone.utc).isoformat(),
                        datetime.fromtimestamp(t["exit_time"]/1000, tz=timezone.utc).isoformat(),
                        f'{t["entry"]:.2f}', f'{t["exit"]:.2f}', f'{t["qty"]:.6f}',
                        f'{t["stop"]:.2f}', f'{t["target"]:.2f}', t["reason"],
                        f'{t["pnl"]:.2f}', f'{t["r"]:.3f}'])
    with open(here / "equity.csv", "w", newline="") as f:
        w = csv.writer(f); w.writerow(["timestamp_ms", "equity_usdt"])
        for ts, e in eq:
            w.writerow([ts, f"{e:.2f}"])
    print(json.dumps(result["full_sample"], indent=2))
    print("out_of_sample_2025_2026", json.dumps(result["out_of_sample_2025_2026"]))
    print("wrote result.json trades.csv equity.csv")
