#!/usr/bin/env node
// Zero-dependency demo server: serves public/index.html and the backtest
// as JSON at /api/backtest (bars, bands, squeeze flags, trades, metrics).
import { createServer } from 'node:http';
import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { generateBars } from './data.mjs';
import { runBacktest } from './backtest.mjs';

const root = join(dirname(fileURLToPath(import.meta.url)), '..');
const port = Number(process.env.PORT ?? 4173);

function payload() {
  const bars = generateBars({});
  const result = runBacktest(bars);
  const step = 4; // downsample for the chart; trades keep full resolution
  const series = [];
  for (let i = 0; i < bars.length; i += step) {
    const s = result.snapshots[i];
    series.push({
      i, close: bars[i].close,
      bbUpper: round(s.bb.upper), bbLower: round(s.bb.lower),
      kcUpper: round(s.kc.upper), kcLower: round(s.kc.lower),
      squeeze: s.squeeze, armed: s.armed,
      equity: result.equityCurve[i].equity,
    });
  }
  const detail = [];
  for (let i = bars.length - 1600; i < bars.length; i++) {
    const s = result.snapshots[i];
    detail.push({
      i, close: bars[i].close,
      bbUpper: round(s.bb.upper), bbLower: round(s.bb.lower),
      kcUpper: round(s.kc.upper), kcLower: round(s.kc.lower),
      squeeze: s.squeeze, armed: s.armed,
    });
  }
  return {
    detail,
    metrics: result.metrics, squeezeBars: result.squeezeBars,
    bars: result.bars, signals: result.signals, step,
    series, trades: result.trades,
  };
}
const round = (x) => Math.round(x * 10000) / 10000;

const cached = payload();
createServer((req, res) => {
  if (req.url === '/api/backtest') {
    res.writeHead(200, { 'content-type': 'application/json' });
    res.end(JSON.stringify(cached));
  } else if (req.url === '/' || req.url === '/index.html') {
    res.writeHead(200, { 'content-type': 'text/html; charset=utf-8' });
    res.end(readFileSync(join(root, 'public/index.html')));
  } else {
    res.writeHead(404); res.end('not found');
  }
}).listen(port, () => console.log(`demo at http://localhost:${port}`));
