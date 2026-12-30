import type { Meta } from '../../data/contract';
import { meta as baseMeta, row, training } from '../../testing/sample';
import {
  buildRoute,
  defaultTo,
  duration,
  fallbacks,
  parseRouteQuery,
  stepLevels,
  toRouteParams,
} from './route.logic';

/** Level L needs L × 1,000 EXP to the next: easy sums. */
const meta: Meta = { ...baseMeta, expTable: Array.from({ length: 99 }, (_, i) => (i + 1) * 1000) };
const q = (over: Partial<Parameters<typeof buildRoute>[2]> = {}) => ({
  from: 35,
  to: 40,
  job: 'all',
  party: 'solo' as const,
  ...over,
});

describe('route logic', () => {
  it('takes per level the EXP it needs ÷ the best map’s median EXP an hour', () => {
    const r = buildRoute(training.rows, meta, q())!;
    expect(r.steps).toHaveLength(1);
    const s = r.steps[0];
    expect(s.map).toBe('the-burnt-land-ii'); // 171k beats 152k; Ant Tunnel has no EXP an hour
    expect(s.exp).toBe((35 + 36 + 37 + 38 + 39) * 1000);
    expect(s.hours).toBeCloseTo(185_000 / 171_000, 10);
    expect(s.expPerHour).toBeCloseTo(171_000, 6);
    expect(r.hours).toBeCloseTo(185_000 / 171_000, 10);
    expect(r.complete).toBe(true);
  });

  it('starts and ends mid-band, and makes one step per run of levels on the same map', () => {
    const r = buildRoute(training.rows, meta, q({ from: 32, to: 37 }))!;
    expect(r.steps.map((s) => [s.from, s.to, s.map])).toEqual([
      [32, 35, 'forest-up-north-ix'],
      [35, 37, 'the-burnt-land-ii'],
    ]);
    expect(r.hours).toBeCloseTo(
      ((32 + 33 + 34) * 1000) / 120_000 + ((35 + 36) * 1000) / 171_000,
      10,
    );
    expect(stepLevels(r.steps[0])).toBe('32–34');
    expect(stepLevels({ from: 35, to: 36 })).toBe('35');
  });

  it('merges bands on the same map into one step, with the step’s EXP an hour averaged by time', () => {
    const rows = [
      row('forest-up-north-ix', {
        levelBand: 30,
        expPerHour: { median: 100_000, low: 1, high: 2 },
      }),
      row('forest-up-north-ix', {
        levelBand: 35,
        expPerHour: { median: 200_000, low: 1, high: 2 },
        players: 4,
      }),
    ];
    const r = buildRoute(rows, meta, q({ from: 30, to: 40 }))!;
    expect(r.steps).toHaveLength(1);
    const s = r.steps[0];
    const hours = 160_000 / 100_000 + 185_000 / 200_000;
    expect(s.hours).toBeCloseTo(hours, 10);
    expect(s.expPerHour).toBeCloseTo(345_000 / hours, 6);
    expect([s.expLow, s.expHigh]).toEqual([100_000, 200_000]);
    expect([s.playersLow, s.playersHigh]).toEqual([4, 7]);
  });

  it('uses the class asked for, else its group, else all classes, and says which', () => {
    expect(fallbacks('spearman', meta)).toEqual(['spearman', 'warriors', 'all']);
    expect(fallbacks('all', meta)).toEqual(['all']);
    const r = buildRoute(training.rows, meta, q({ from: 30, to: 40, job: 'spearman' }))!;
    expect(r.steps.map((s) => [s.from, s.map, s.source])).toEqual([
      [30, 'forest-up-north-ix', 'all'], // no spearman or warrior row at 30–34
      [35, 'forest-up-north-ix', 'spearman'],
    ]);
    const hunter = buildRoute(training.rows, meta, q({ job: 'hunter' }))!;
    expect(hunter.steps[0].source).toBe('all');
    expect(hunter.steps[0].map).toBe('the-burnt-land-ii');
  });

  it('leaves levels without data out of the total and says how many there are', () => {
    const r = buildRoute(training.rows, meta, q({ from: 35, to: 50 }))!;
    expect(r.steps.map((s) => [s.from, s.to, s.map])).toEqual([
      [35, 40, 'the-burnt-land-ii'],
      [40, 50, null],
    ]);
    expect(r.steps[1].hours).toBeNull();
    expect(r.hours).toBeCloseTo(185_000 / 171_000, 10);
    expect(r.complete).toBe(false);
    expect([r.levelsWithData, r.levelsWithout]).toEqual([5, 10]);
  });

  it('has no hours at all where no level has data', () => {
    const r = buildRoute(training.rows, meta, q({ from: 45, to: 55 }))!;
    expect(r.levelsWithData).toBe(0);
    expect(r.hours).toBe(0);
  });

  it('marks a step whose EXP is mostly from the bar’s percentage, and keeps party apart from solo', () => {
    expect(buildRoute(training.rows, meta, q({ from: 60, to: 62 }))!.steps[0].approximate).toBe(
      true,
    );
    expect(buildRoute(training.rows, meta, q())!.steps[0].approximate).toBe(false);
    const party = buildRoute(training.rows, meta, q({ party: 'party' }))!;
    expect(party.steps[0].map).toBe('forest-up-north-ix');
    expect(party.steps[0].expPerHour).toBeCloseTo(190_000, 6);
  });

  it('gives no route without an EXP table', () => {
    expect(buildRoute(training.rows, baseMeta, q())).toBeNull();
  });

  it('ends by default at the next job advancement', () => {
    expect(defaultTo(5, meta)).toBe(10);
    expect(defaultTo(10, meta)).toBe(30);
    expect(defaultTo(35, meta)).toBe(70);
    expect(defaultTo(75, meta)).toBe(85);
    expect(defaultTo(95, meta)).toBe(100);
  });

  it('reads the URL, falling back to defaults for anything unknown or out of range', () => {
    expect(
      parseRouteQuery({ from: '35', to: '50', job: 'spearman', party: 'party' }, meta),
    ).toEqual({
      from: 35,
      to: 50,
      job: 'spearman',
      party: 'party',
    });
    expect(parseRouteQuery({}, meta)).toEqual({ from: 35, to: 70, job: 'all', party: 'solo' });
    expect(parseRouteQuery({ from: '40', to: '30' }, meta).to).toBe(70);
    expect(parseRouteQuery({ from: '0', to: '200', job: 'pirate', party: 'x' }, meta)).toEqual({
      from: 35,
      to: 70,
      job: 'all',
      party: 'solo',
    });
    expect(parseRouteQuery({ from: '3.5' }, meta).from).toBe(35);
  });

  it('writes only what differs from the default, and always the start', () => {
    expect(toRouteParams({ from: 35, to: 70, job: 'all', party: 'solo' }, meta)).toEqual({
      from: '35',
      to: null,
      job: null,
      party: null,
    });
    expect(toRouteParams({ from: 35, to: 50, job: 'hunter', party: 'party' }, meta)).toEqual({
      from: '35',
      to: '50',
      job: 'hunter',
      party: 'party',
    });
  });

  it('writes durations with as many digits as they deserve', () => {
    expect(duration(0.25)).toBe('15 min');
    expect(duration(0.001)).toBe('1 min');
    expect(duration(4.26)).toBe('4.3 h');
    expect(duration(31.4)).toBe('31 h');
    expect(duration(1520)).toBe('1,520 h');
  });
});
