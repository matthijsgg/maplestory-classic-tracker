import {
  approx,
  compact,
  hours,
  levelBand,
  mesos,
  oneIn,
  oneInRange,
  perHour,
  restsOn,
  share,
  spreadRange,
  utcStamp,
} from './format';

describe('format', () => {
  it('writes chances as "1 in N", never as a percentage', () => {
    expect(oneIn(3.6)).toBe('1 in 3.6');
    expect(oneIn(4)).toBe('1 in 4');
    expect(oneIn(25)).toBe('1 in 25');
    expect(oneIn(1234)).toBe('1 in 1,200');
    expect(oneIn(1)).toBe('every time');
    expect(oneIn(0)).toBe('–');
  });

  it('writes a "1 in N" range with the same number of decimals at both ends', () => {
    expect(oneInRange(3.4, 3.9)).toBe('1 in 3.4–3.9');
    expect(oneInRange(3.9, 4)).toBe('1 in 3.9–4.0');
    expect(oneInRange(89, 99)).toBe('1 in 89–99');
    expect(oneInRange(8.5, 12)).toBe('1 in 8.5–12');
  });

  it('shortens big numbers to k and M with at most 3 significant figures', () => {
    expect(compact(950)).toBe('950');
    expect(compact(4.25)).toBe('4.3');
    expect(compact(12345)).toBe('12.3k');
    expect(compact(152000)).toBe('152k');
    expect(compact(152340)).toBe('152k');
    expect(compact(1_500_000)).toBe('1.5M');
    expect(compact(999_600)).toBe('1M');
    expect(compact(-4200)).toBe('−4.2k');
    expect(spreadRange({ low: 120000, high: 180000 })).toBe('120k–180k');
  });

  it('writes level bands as the levels they hold', () => {
    expect(levelBand(35)).toBe('35–39');
    expect(levelBand(10)).toBe('10–14');
    expect(levelBand(0)).toBe('1–4');
  });

  it('marks estimates with ≈', () => {
    expect(approx('1 in 25', true)).toBe('≈ 1 in 25');
    expect(approx('1 in 25', false)).toBe('1 in 25');
  });

  it('says what a number rests on', () => {
    expect(restsOn(7, 31.2)).toBe('7 players · 31 h');
    expect(restsOn(1)).toBe('1 player');
    expect(restsOn(3, 4.25)).toBe('3 players · 4.3 h');
    expect(hours(1520)).toBe('1,520 h');
  });

  it('writes rare things an hour as "1 every N h"', () => {
    expect(perHour(230)).toBe('230');
    expect(perHour(6.84)).toBe('6.8');
    expect(perHour(0.27)).toBe('1 every 3.7 h');
    expect(perHour(0.05)).toBe('1 every 20 h');
  });

  it('writes mesos, shares and the data date', () => {
    expect(mesos(1200)).toBe('1,200');
    expect(mesos(38000)).toBe('38k');
    expect(mesos(null)).toBe('–');
    expect(share(0.83)).toBe('83%');
    expect(share(0.004)).toBe('<1%');
    expect(utcStamp('2026-12-30T04:00:00Z')).toBe('30 Dec 2026, 04:00 UTC');
  });
});
