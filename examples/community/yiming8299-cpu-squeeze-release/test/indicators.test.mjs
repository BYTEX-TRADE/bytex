import { test } from 'node:test';
import assert from 'node:assert/strict';
import { Adx, Atr, BollingerBands, Ema, KeltnerChannel } from '../src/indicators.mjs';

const bar = (high, low, close) => ({ high, low, close, open: close, volume: 1, ts: 0 });
const closeTo = (actual, expected, eps = 1e-9) =>
  assert.ok(Math.abs(actual - expected) < eps, `${actual} != ${expected}`);

test('EMA seeds with the first input and uses alpha = 2/(period+1)', () => {
  const ema = new Ema(3); // alpha 0.5
  closeTo(ema.update(10), 10);
  closeTo(ema.update(20), 15);
  closeTo(ema.update(20), 17.5);
  assert.equal(ema.initialized, true);
});

test('EMA period 1 reproduces the input', () => {
  const ema = new Ema(1);
  for (const v of [5, 9, 3]) closeTo(ema.update(v), v);
});

test('indicators reject a period below one', () => {
  assert.throws(() => new Ema(0), RangeError);
  assert.throws(() => new Atr(0), RangeError);
  assert.throws(() => new BollingerBands(0), RangeError);
  assert.throws(() => new Adx(0), RangeError);
  assert.throws(() => new BollingerBands(20, 0), RangeError);
  assert.throws(() => new KeltnerChannel(20, -1), RangeError);
});

test('ATR is the Wilder mean of true ranges including gaps', () => {
  const atr = new Atr(2);
  closeTo(atr.update(bar(12, 8, 10)), 4);           // TR 4
  closeTo(atr.update(bar(15, 13, 14)), 4.5);        // TR max(2, |15-10|, |13-10|)=5, mean (4+5)/2
  closeTo(atr.update(bar(15, 13, 14)), 3.25);       // TR 2, Wilder: 4.5 + (2-4.5)/2
  assert.equal(atr.initialized, true);
});

test('Bollinger Bands use typical price and population deviation', () => {
  const bb = new BollingerBands(3, 2);
  bb.update(bar(12, 8, 10));  // typical 10
  bb.update(bar(14, 10, 12)); // typical 12
  const out = bb.update(bar(16, 12, 14)); // typical 14
  const sd = Math.sqrt(((10 - 12) ** 2 + 0 + (14 - 12) ** 2) / 3);
  closeTo(out.middle, 12);
  closeTo(out.upper, 12 + 2 * sd);
  closeTo(out.lower, 12 - 2 * sd);
  closeTo(out.width, (4 * sd) / 12);
  assert.equal(bb.initialized, true);
});

test('flat bars give zero-width bands, not NaN', () => {
  const bb = new BollingerBands(5, 2);
  let out;
  for (let i = 0; i < 5; i++) out = bb.update(bar(100, 100, 100));
  assert.equal(out.upper, 100);
  assert.equal(out.lower, 100);
  assert.equal(out.width, 0);
});

test('Keltner Channel is EMA(typical) plus/minus k * ATR', () => {
  const kc = new KeltnerChannel(1, 1.5, 1); // EMA(1)=typical, ATR(1)=TR
  const out = kc.update(bar(12, 8, 10));     // typical 10, TR 4
  closeTo(out.middle, 10);
  closeTo(out.upper, 16);
  closeTo(out.lower, 4);
  assert.equal(kc.initialized, true);
});

test('ADX: a steady uptrend gives +DI > -DI and initializes on bar 2N-1', () => {
  const adx = new Adx(14);
  let out;
  for (let i = 0; i < 40; i++) {
    const base = 100 + i;
    out = adx.update(bar(base + 1, base - 0.5, base + 0.8));
    if (i === 25) assert.equal(adx.initialized, false);
    if (i === 26) assert.equal(adx.initialized, true); // bar 27 = 2*14-1
  }
  assert.ok(out.plusDi > out.minusDi, `${out.plusDi} !> ${out.minusDi}`);
  assert.ok(out.value > 50, `ADX ${out.value} should show a strong trend`);
});

test('ADX: flat market gives zero DI instead of dividing by zero', () => {
  const adx = new Adx(5);
  let out;
  for (let i = 0; i < 20; i++) out = adx.update(bar(100, 100, 100));
  assert.equal(out.plusDi, 0);
  assert.equal(out.minusDi, 0);
  assert.equal(out.value, 0);
});

test('reset forgets state', () => {
  const ema = new Ema(3);
  ema.update(100); ema.update(100);
  ema.reset();
  assert.equal(ema.initialized, false);
  closeTo(ema.update(10), 10);
});
