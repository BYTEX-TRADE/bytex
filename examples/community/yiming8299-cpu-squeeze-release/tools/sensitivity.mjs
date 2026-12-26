#!/usr/bin/env node
// One-parameter neighbours + a no-regime control. The synthetic generator
// alternates contraction with expansion, which flatters any breakout rule;
// the control (a plain random walk with matched volatility) shows what the
// same rules do when there is no regime structure to exploit.
import { generateBars, mulberry32 } from '../src/data.mjs';
import { runBacktest } from '../src/backtest.mjs';

const bars = generateBars({});
const show = (label, m) => console.log(
  `${label.padEnd(28)} trades ${String(m.trades).padStart(4)}  pnl ${m.netPnlPct}%  PF ${m.profitFactor ?? 'n/a'}  maxDD ${m.maxDrawdownPct}%`,
);

console.log('defaults and one-parameter neighbours (seeded regime data, 20,000 bars)');
show('defaults', runBacktest(bars).metrics);
for (const [key, values] of Object.entries({
  kcK: [1.25, 1.75], squeezeBars: [2, 5], targetR: [1.5, 3],
  stopAtrOffset: [0, 1], trendPeriod: [30, 100], cooldownBars: [0, 60],
})) {
  for (const v of values) show(`${key}=${v}`, runBacktest(bars, { params: { [key]: v } }).metrics);
}

console.log('\nother seeds, defaults');
for (const seed of [1, 42, 777, 20260101]) {
  show(`seed=${seed}`, runBacktest(generateBars({ seed })).metrics);
}

console.log('\ncontrol: plain random walk, no regimes (vol 0.11%/bar)');
for (const seed of [1, 42, 777]) {
  const rand = mulberry32(seed);
  let price = 100;
  const walk = [];
  for (let i = 0; i < 20000; i++) {
    const open = price;
    const close = open * Math.exp((rand() - 0.5) * 2 * 0.0011);
    walk.push({
      ts: i * 60000, open,
      high: Math.max(open, close) * (1 + rand() * 0.0006),
      low: Math.min(open, close) * (1 - rand() * 0.0006),
      close, volume: 100,
    });
    price = close;
  }
  show(`random-walk seed=${seed}`, runBacktest(walk).metrics);
}
