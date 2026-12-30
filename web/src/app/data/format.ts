// How numbers read on the site (plan §8, rule 3): "1 in 25" not "4%", "152k EXP/h", "≈" when uncertain, never more
// digits than the data supports. Pure functions, so every page writes a number the same way.

import type { Spread } from './contract';

const thousands = new Intl.NumberFormat('en-US', { maximumFractionDigits: 0 });

/** Rounds to `digits` significant figures. */
export function sig(x: number, digits = 3): number {
  if (x === 0 || !Number.isFinite(x)) return x;
  const p = Math.pow(10, digits - Math.ceil(Math.log10(Math.abs(x))));
  return Math.round(x * p) / p;
}

/** A whole number with thousands separators: 41200 → "41,200". */
export function whole(x: number): string {
  return thousands.format(Math.round(x));
}

/**
 * Short form, at most 3 significant figures: 950 → "950", 12345 → "12.3k", 152000 → "152k", 1500000 → "1.5M".
 * Negative numbers keep their sign with a true minus: −4.2k.
 */
export function compact(x: number): string {
  if (!Number.isFinite(x)) return '–';
  const sign = x < 0 ? '−' : '';
  const a = Math.abs(sig(x, 3));
  if (a < 1000) return sign + trim(a < 10 ? sig(a, 2) : Math.round(a));
  if (a < 1_000_000) return sign + trim(sig(a / 1000, 3)) + 'k';
  return sign + trim(sig(a / 1_000_000, 3)) + 'M';
}

/** "1 in 3.6", "1 in 25", "1 in 1,200". One decimal below 10 (the files keep 2 significant figures). */
export function oneIn(n: number): string {
  if (!Number.isFinite(n) || n <= 0) return '–';
  if (n <= 1) return 'every time';
  return `1 in ${n < 10 ? trim(Math.round(n * 10) / 10) : whole(sig(n, 2))}`;
}

/** The 95% range of a "1 in N" rate: low is the more frequent end. "1 in 3.4–3.9". */
export function oneInRange(low: number, high: number): string {
  if (low > 1 && high < 10) return `1 in ${low.toFixed(1)}–${high.toFixed(1)}`;
  return `${oneIn(low)}–${oneIn(high).replace('1 in ', '')}`;
}

/** Level band 35 → "35–39"; band 0 → "1–4". */
export function levelBand(band: number): string {
  return `${band === 0 ? 1 : band}–${band + 4}`;
}

/** Prefixes "≈ " when the number is an estimate. */
export function approx(text: string, uncertain: boolean): string {
  return uncertain ? `≈ ${text}` : text;
}

/** "120k–180k". */
export function spreadRange(s: Pick<Spread, 'low' | 'high'>): string {
  return `${compact(s.low)}–${compact(s.high)}`;
}

/** Hours with as many digits as they deserve: 4.25 → "4.3 h", 31.2 → "31 h", 1520 → "1,520 h". */
export function hours(h: number): string {
  return `${h < 10 ? trim(Math.round(h * 10) / 10) : whole(h)} h`;
}

/** What a number rests on: "7 players · 31 h". */
export function restsOn(players: number, h?: number): string {
  const p = `${whole(players)} ${players === 1 ? 'player' : 'players'}`;
  return h === undefined ? p : `${p} · ${hours(h)}`;
}

/** 0.83 → "83%". Only for shares of a whole (kill share), never for drop chances. */
export function share(x: number): string {
  if (x > 0 && x < 0.01) return '<1%';
  return `${Math.round(x * 100)}%`;
}

/** "30 Dec 2026, 04:00 UTC". Fixed format, so a page reads the same everywhere. */
export function utcStamp(iso: string): string {
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso;
  const months = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${d.getUTCDate()} ${months[d.getUTCMonth()]} ${d.getUTCFullYear()}, ${pad(d.getUTCHours())}:${pad(d.getUTCMinutes())} UTC`;
}

function trim(x: number): string {
  return String(x);
}

/** Things an hour: 230 → "230", 4.25 → "4.3", 0.17 → "1 every 6 h". */
export function perHour(x: number): string {
  if (!Number.isFinite(x) || x <= 0) return '–';
  if (x >= 10) return compact(x);
  if (x >= 1) return String(Math.round(x * 10) / 10);
  return `1 every ${hours(sig(1 / x, 2)).replace(' h', '')} h`;
}

/** A price or value in mesos, short: "1,200", "38k". */
export function mesos(x: number | null): string {
  if (x === null || !Number.isFinite(x)) return '–';
  return Math.abs(x) < 10_000 ? whole(x) : compact(x);
}
