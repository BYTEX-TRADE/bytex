// Deterministic bar backtester for the squeeze-release strategy.
// Fill model (stated plainly so a reviewer can reproduce or dispute it):
//  - a signal on bar t fills at bar t+1's open (no same-bar lookahead)
//  - stop/target are resting orders checked against each bar's high/low;
//    if both are touched in one bar the stop is assumed first (pessimistic)
//  - after +1R (bar high reaches entry + 1R) the stop moves to breakeven
//    from the next bar on
//  - 240-bar time stop exits at that bar's close
//  - fees are charged on entry and exit notional; slippage is 0
//  - sizing risks `riskPct`% of equity to the stop, notional capped at
//    `maxPercentOfBalance`% of equity (the document's act.order sizing)
//  - after a losing close, entries are blocked for `cooldownBars` bars
import { SqueezeRelease, DEFAULT_PARAMS } from './strategy.mjs';

export function runBacktest(bars, {
  params = {}, startingEquity = 100000, feeRate = 0.001,
} = {}) {
  const p = { ...DEFAULT_PARAMS, ...params };
  const strategy = new SqueezeRelease(p);
  let equity = startingEquity;
  let position = null;      // {entryIndex, entryPrice, qty, stop, initialStop, target, risk, trailed}
  let pending = null;       // {stopLevel} signal waiting for next open
  let cooldownUntil = -1;   // entries blocked while barIndex <= this
  const trades = [];
  const equityCurve = [];
  const snapshots = [];
  let squeezeBars = 0;
  let signals = 0;

  const closePosition = (index, ts, price, reason) => {
    const gross = (price - position.entryPrice) * position.qty;
    const fees = position.entryFee + price * position.qty * feeRate;
    const pnl = gross - fees;
    equity += pnl;
    trades.push({
      entryIndex: position.entryIndex, exitIndex: index,
      entryTs: position.entryTs, exitTs: ts,
      entryPrice: round(position.entryPrice), exitPrice: round(price),
      qty: round(position.qty), stop: round(position.initialStop),
      target: round(position.target), reason,
      barsHeld: index - position.entryIndex,
      pnl: round(pnl), fees: round(fees),
      rMultiple: round(pnl / (position.risk * position.qty)),
    });
    if (pnl < 0) cooldownUntil = index + p.cooldownBars;
    position = null;
  };

  for (let i = 0; i < bars.length; i++) {
    const bar = bars[i];

    // 1) fill a pending signal at this bar's open
    if (pending && !position) {
      const entryPrice = bar.open;
      const stop = pending.stopLevel;
      const risk = entryPrice - stop;
      if (risk > 0) {
        const byRisk = (equity * p.riskPct / 100) / risk;
        const byNotional = (equity * p.maxPercentOfBalance / 100) / entryPrice;
        const qty = Math.min(byRisk, byNotional);
        position = {
          entryIndex: i, entryTs: bar.ts, entryPrice, qty,
          stop, initialStop: stop, target: entryPrice + p.targetR * risk,
          risk, trailed: false, entryFee: entryPrice * qty * feeRate,
        };
        strategy.onEntryFilled();
      }
      pending = null;
    }

    // 2) manage an open position against this bar (not on the entry bar's
    //    pre-entry range: the entry bar is checked from its open onward,
    //    which the high/low check approximates conservatively)
    if (position) {
      const held = i - position.entryIndex;
      if (bar.low <= position.stop) {
        closePosition(i, bar.ts, position.stop, position.trailed ? 'breakeven-stop' : 'stop');
      } else if (bar.high >= position.target) {
        closePosition(i, bar.ts, position.target, 'target');
      } else if (held >= p.timeStopBars) {
        closePosition(i, bar.ts, bar.close, 'time-stop');
      } else if (!position.trailed && bar.high >= position.entryPrice + p.trailAfterR * position.risk) {
        position.stop = position.entryPrice;
        position.trailed = true;
      }
    }

    // 3) indicators + signal on the close
    const snap = strategy.update(bar);
    snapshots.push(snap);
    if (snap.squeeze) squeezeBars++;
    if (snap.signal && !position && !pending && i > cooldownUntil && i + 1 < bars.length) {
      pending = { stopLevel: snap.stopLevel };
      signals++;
    }

    const mark = position ? equity + (bar.close - position.entryPrice) * position.qty - position.entryFee : equity;
    equityCurve.push({ index: i, ts: bar.ts, equity: round(mark) });
  }

  if (position) {
    const last = bars[bars.length - 1];
    closePosition(bars.length - 1, last.ts, last.close, 'end-of-data');
    equityCurve[equityCurve.length - 1].equity = round(equity);
  }

  return {
    params: p, startingEquity, feeRate,
    bars: bars.length, squeezeBars, signals,
    trades, equityCurve, snapshots,
    metrics: computeMetrics(trades, equityCurve, startingEquity),
  };
}

export function computeMetrics(trades, equityCurve, startingEquity) {
  const finalEquity = equityCurve.length ? equityCurve[equityCurve.length - 1].equity : startingEquity;
  const wins = trades.filter((t) => t.pnl > 0);
  const losses = trades.filter((t) => t.pnl <= 0);
  const grossWin = wins.reduce((s, t) => s + t.pnl, 0);
  const grossLoss = Math.abs(losses.reduce((s, t) => s + t.pnl, 0));
  let peak = startingEquity;
  let maxDrawdown = 0;
  for (const point of equityCurve) {
    peak = Math.max(peak, point.equity);
    maxDrawdown = Math.max(maxDrawdown, peak - point.equity);
  }
  const exits = {};
  for (const t of trades) exits[t.reason] = (exits[t.reason] ?? 0) + 1;
  return {
    startingEquity,
    finalEquity: round(finalEquity),
    netPnl: round(finalEquity - startingEquity),
    netPnlPct: round((finalEquity / startingEquity - 1) * 100),
    trades: trades.length,
    wins: wins.length,
    losses: losses.length,
    winRatePct: trades.length ? round((wins.length / trades.length) * 100) : 0,
    profitFactor: grossLoss === 0 ? null : round(grossWin / grossLoss),
    maxDrawdown: round(maxDrawdown),
    maxDrawdownPct: round((maxDrawdown / startingEquity) * 100),
    totalFees: round(trades.reduce((s, t) => s + t.fees, 0)),
    avgBarsHeld: trades.length ? round(trades.reduce((s, t) => s + t.barsHeld, 0) / trades.length) : 0,
    exitsByReason: exits,
  };
}

function round(x) { return Math.round(x * 1e6) / 1e6; }
