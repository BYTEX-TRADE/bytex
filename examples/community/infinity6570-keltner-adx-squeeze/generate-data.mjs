#!/usr/bin/env node
/**
 * Deterministic synthetic 1h BTC/USDT OHLCV dataset generator (3,000 bars).
 * Uses a Mulberry32 PRNG (seed 424242) cycling through realistic compression,
 * directional trend, and mean-reversion pullback regimes so the strategy can
 * be reproduced identically with zero external downloads or licensing issues.
 *
 * Usage:
 *   node examples/community/infinity6570-keltner-adx-squeeze/generate-data.mjs <out.csv>
 */
import { writeFileSync } from 'node:fs';
import { createHash } from 'node:crypto';
import { resolve } from 'node:path';

const outPath = resolve(process.argv[2] ?? 'bars.csv');
const BARS = 3000;
const SEED = 424242;

function mulberry32(seed) {
  let a = seed >>> 0;
  return () => {
    a |= 0;
    a = (a + 0x6d2b79f5) | 0;
    let t = Math.imul(a ^ (a >>> 15), 1 | a);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

const rng = mulberry32(SEED);
const gauss = () => {
  const u1 = Math.max(1e-12, rng());
  const u2 = rng();
  return Math.sqrt(-2 * Math.log(u1)) * Math.cos(2 * Math.PI * u2);
};

// Cycle through compression -> bull trend -> consolidation -> bear pullback -> recovery
const regimes = [
  { len: 140, drift: 0.0, vol: 0.0028 },
  { len: 110, drift: 0.0036, vol: 0.0085 },
  { len: 120, drift: -0.0002, vol: 0.0030 },
  { len: 90, drift: -0.0030, vol: 0.0090 },
  { len: 100, drift: 0.0028, vol: 0.0075 },
];

const startMs = Date.parse('2026-01-01T00:00:00.000Z');
const hourMs = 3600_000;
let price = 60000.0;
const lines = ['timestamp,open,high,low,close,volume'];

for (let i = 0; i < BARS; i++) {
  let pos = i % 560;
  let regime = regimes[0];
  for (const r of regimes) {
    if (pos < r.len) {
      regime = r;
      break;
    }
    pos -= r.len;
  }
  const open = price;
  const ret = regime.drift + regime.vol * gauss();
  const close = Math.max(5000, open * Math.exp(ret));
  const wickUp = Math.abs(gauss()) * regime.vol * 0.55;
  const wickDn = Math.abs(gauss()) * regime.vol * 0.55;
  const high = Math.max(open, close) * (1 + wickUp);
  const low = Math.min(open, close) * (1 - wickDn);
  const vol = (150 + 400 * Math.abs(ret) / 0.005 + rng() * 120).toFixed(4);
  const ts = new Date(startMs + i * hourMs).toISOString();
  lines.push(`${ts},${open.toFixed(2)},${high.toFixed(2)},${low.toFixed(2)},${close.toFixed(2)},${vol}`);
  price = close;
}

const content = lines.join('\n') + '\n';
writeFileSync(outPath, content, 'utf8');
const sha256 = createHash('sha256').update(content).digest('hex');
console.log(`Wrote ${BARS} bars to ${outPath} (seed=${SEED}, sha256=${sha256})`);
