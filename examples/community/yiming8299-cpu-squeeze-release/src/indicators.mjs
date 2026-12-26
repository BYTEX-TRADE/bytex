// Reference indicators mirroring the Bytex engine conventions
// (src/Bytex.Indicators in BYTEX-TRADE/bytex):
//  - EMA seeds with the first input, alpha = 2 / (period + 1)
//  - ATR uses Wilder smoothing seeded as a running mean
//  - Bollinger Bands and Keltner Channel read the typical price (H+L+C)/3,
//    Bollinger deviation is the population standard deviation
//  - ADX is Wilder's, first value on bar 2N-1
// Each indicator is a streaming class: update(bar) -> value object,
// `initialized` mirrors the engine's IsInitialized.

export const typical = (b) => (b.high + b.low + b.close) / 3;

export class Ema {
  constructor(period) {
    if (!Number.isInteger(period) || period < 1) throw new RangeError('period must be >= 1');
    this.period = period;
    this.alpha = 2 / (period + 1);
    this.value = 0;
    this.count = 0;
  }
  get initialized() { return this.count >= this.period; }
  update(x) {
    this.value = this.count === 0 ? x : this.alpha * x + (1 - this.alpha) * this.value;
    this.count++;
    return this.value;
  }
  reset() { this.value = 0; this.count = 0; }
}

export class Atr {
  constructor(period = 14) {
    if (!Number.isInteger(period) || period < 1) throw new RangeError('period must be >= 1');
    this.period = period;
    this.value = 0;
    this.count = 0;
    this.lastClose = null;
  }
  get initialized() { return this.count >= this.period; }
  update(bar) {
    let tr = bar.high - bar.low;
    if (this.lastClose !== null) {
      tr = Math.max(tr, Math.abs(bar.high - this.lastClose), Math.abs(bar.low - this.lastClose));
    }
    this.lastClose = bar.close;
    this.count++;
    this.value += (tr - this.value) / Math.min(this.count, this.period);
    return this.value;
  }
  reset() { this.value = 0; this.count = 0; this.lastClose = null; }
}

export class BollingerBands {
  constructor(period = 20, k = 2) {
    if (!Number.isInteger(period) || period < 1) throw new RangeError('period must be >= 1');
    if (!(k > 0)) throw new RangeError('k must be > 0');
    this.period = period;
    this.k = k;
    this.window = [];
    this.upper = 0; this.middle = 0; this.lower = 0;
  }
  get initialized() { return this.window.length >= this.period; }
  get width() { return this.middle === 0 ? 0 : (this.upper - this.lower) / this.middle; }
  update(bar) {
    this.window.push(typical(bar));
    if (this.window.length > this.period) this.window.shift();
    const n = this.window.length;
    const mean = this.window.reduce((s, v) => s + v, 0) / n;
    const variance = this.window.reduce((s, v) => s + (v - mean) ** 2, 0) / n;
    const deviation = Math.sqrt(variance) * this.k;
    this.middle = mean;
    this.upper = mean + deviation;
    this.lower = mean - deviation;
    return { upper: this.upper, middle: this.middle, lower: this.lower, width: this.width };
  }
  reset() { this.window = []; this.upper = this.middle = this.lower = 0; }
}

export class KeltnerChannel {
  constructor(period = 20, k = 1.5, atrPeriod = 10) {
    if (!(k > 0)) throw new RangeError('k must be > 0');
    this.k = k;
    this.ema = new Ema(period);
    this.atr = new Atr(atrPeriod);
    this.upper = 0; this.middle = 0; this.lower = 0;
  }
  get initialized() { return this.ema.initialized && this.atr.initialized; }
  update(bar) {
    this.middle = this.ema.update(typical(bar));
    const atr = this.atr.update(bar);
    this.upper = this.middle + this.k * atr;
    this.lower = this.middle - this.k * atr;
    return { upper: this.upper, middle: this.middle, lower: this.lower };
  }
  reset() { this.ema.reset(); this.atr.reset(); this.upper = this.middle = this.lower = 0; }
}

// Wilder ADX with +DI / -DI. Seeding follows the textbook: sums of TR/+DM/-DM
// over the first `period` moves, then Wilder smoothing; ADX itself is the
// Wilder-smoothed DX, so the first ADX value lands on bar 2N-1.
export class Adx {
  constructor(period = 14) {
    if (!Number.isInteger(period) || period < 1) throw new RangeError('period must be >= 1');
    this.period = period;
    this.reset();
  }
  reset() {
    this.prev = null;
    this.count = 0;          // bars seen
    this.sTr = 0; this.sPlus = 0; this.sMinus = 0;
    this.dxSum = 0; this.dxCount = 0;
    this.value = 0; this.plusDi = 0; this.minusDi = 0;
  }
  get initialized() { return this.count >= 2 * this.period - 1; }
  update(bar) {
    this.count++;
    if (this.prev) {
      const up = bar.high - this.prev.high;
      const down = this.prev.low - bar.low;
      const plusDm = up > down && up > 0 ? up : 0;
      const minusDm = down > up && down > 0 ? down : 0;
      const tr = Math.max(
        bar.high - bar.low,
        Math.abs(bar.high - this.prev.close),
        Math.abs(bar.low - this.prev.close),
      );
      const moves = this.count - 1; // DM/TR samples so far including this one
      if (moves <= this.period) {
        this.sTr += tr; this.sPlus += plusDm; this.sMinus += minusDm;
      } else {
        this.sTr += tr - this.sTr / this.period;
        this.sPlus += plusDm - this.sPlus / this.period;
        this.sMinus += minusDm - this.sMinus / this.period;
      }
      if (moves >= this.period) {
        this.plusDi = this.sTr === 0 ? 0 : (this.sPlus / this.sTr) * 100;
        this.minusDi = this.sTr === 0 ? 0 : (this.sMinus / this.sTr) * 100;
        const denom = this.plusDi + this.minusDi;
        const dx = denom === 0 ? 0 : (Math.abs(this.plusDi - this.minusDi) / denom) * 100;
        this.dxCount++;
        if (this.dxCount <= this.period) {
          this.dxSum += dx;
          this.value = this.dxSum / this.dxCount;
        } else {
          this.value = (this.value * (this.period - 1) + dx) / this.period;
        }
      }
    }
    this.prev = bar;
    return { value: this.value, plusDi: this.plusDi, minusDi: this.minusDi };
  }
}
