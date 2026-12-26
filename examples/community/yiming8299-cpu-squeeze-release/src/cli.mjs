#!/usr/bin/env node
// CLI demo: generate the seeded dataset, run the reference backtest,
// print the report and write result.json + data.csv next to the project.
import { writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { generateBars, barsToCsv } from './data.mjs';
import { runBacktest } from './backtest.mjs';

const root = join(dirname(fileURLToPath(import.meta.url)), '..');
const args = process.argv.slice(2);
const opt = (name, fallback) => {
  const i = args.indexOf(`--${name}`);
  return i >= 0 ? Number(args[i + 1]) : fallback;
};

const bars = generateBars({ count: opt('bars', 20000), seed: opt('seed', 20261226) });
const result = runBacktest(bars, { startingEquity: opt('equity', 100000), feeRate: opt('fee', 0.001) });
const m = result.metrics;

console.log('Squeeze release with trend gate — reference backtest');
console.log(`bars ${result.bars}  squeeze bars ${result.squeezeBars} (${(result.squeezeBars / result.bars * 100).toFixed(1)}%)  signals ${result.signals}`);
console.log(`equity ${m.startingEquity} -> ${m.finalEquity} USDT  net ${m.netPnl} (${m.netPnlPct}%)  fees ${m.totalFees}`);
console.log(`trades ${m.trades}  win rate ${m.winRatePct}%  profit factor ${m.profitFactor ?? 'n/a'}  max drawdown ${m.maxDrawdown} (${m.maxDrawdownPct}%)`);
console.log(`exits ${JSON.stringify(m.exitsByReason)}  avg bars held ${m.avgBarsHeld}`);
for (const t of result.trades.slice(0, 5)) {
  console.log(`  #${t.entryIndex} buy ${t.qty} @ ${t.entryPrice} -> #${t.exitIndex} @ ${t.exitPrice} (${t.reason}) pnl ${t.pnl} R ${t.rMultiple}`);
}
if (result.trades.length > 5) console.log(`  ... ${result.trades.length - 5} more trades in result.json`);

if (!args.includes('--no-write')) {
  const { snapshots, equityCurve, ...serialisable } = result;
  writeFileSync(join(root, 'result.json'), JSON.stringify({
    ...serialisable,
    note: 'Reference-implementation result on seeded synthetic data (src/data.mjs). '
      + 'The Bytex Engine result is produced by the commands in README.md and will differ in fills and fees.',
    dataset: { bars: bars.length, seed: opt('seed', 20261226), generator: 'src/data.mjs generateBars' },
    equityCurveSample: equityCurve.filter((_, i) => i % 100 === 0),
  }, null, 2) + '\n');
  writeFileSync(join(root, 'data.csv'), barsToCsv(bars));
  console.log('wrote result.json and data.csv');
}
