// The leveling route's rules, apart from the page, so they can be tested on their own. Everything is computed here in
// the browser from training.json and meta.expTable (CONTRACT §4.1, §4.2): no file of its own.

import type { Meta, Party, TrainingRow } from '../../data/contract';
import { defaultLevel } from '../training/training.logic';

export interface RouteQuery {
  /** The level the player is now. */
  from: number;
  /** The level to reach. */
  to: number;
  /** "all", a group key or a job key. */
  job: string;
  party: Exclude<Party, 'unknown'>;
}

/** The job advancements: a route's default end is the next one. */
export const ADVANCEMENTS = [10, 30, 70];

export const MIN_LEVEL = 1;

/** The highest level a route can end at: the EXP table's end (level 99 → 100). */
export function maxLevel(meta: Meta): number {
  return (meta.expTable?.length ?? 0) + 1;
}

/** The next job advancement above `from`; past the last one, ten levels on. */
export function defaultTo(from: number, meta: Meta): number {
  return Math.min(maxLevel(meta), ADVANCEMENTS.find((a) => a > from) ?? from + 10);
}

/** Reads the URL's query parameters; anything unknown or out of range falls back to the default. */
export function parseRouteQuery(
  params: Record<string, string | undefined>,
  meta: Meta,
): RouteQuery {
  const top = maxLevel(meta);
  const whole = (v: string | undefined) => (v && /^\d+$/.test(v) ? Number(v) : NaN);
  let from = whole(params['from']);
  if (!(from >= MIN_LEVEL && from < top)) from = Math.max(MIN_LEVEL, defaultLevel(meta));
  let to = whole(params['to']);
  if (!(to > from && to <= top)) to = defaultTo(from, meta);
  const job = params['job'];
  const jobs = new Set(['all', ...meta.groups.map((g) => g.key), ...meta.jobs.map((j) => j.key)]);
  return {
    from,
    to,
    job: job && jobs.has(job) ? job : 'all',
    party: params['party'] === 'party' ? 'party' : 'solo',
  };
}

/** The query parameters for a view: `from` always; `to` only when it isn't the default for `from` (so it follows). */
export function toRouteParams(q: RouteQuery, meta: Meta): Record<string, string | null> {
  return {
    from: String(q.from),
    to: q.to === defaultTo(q.from, meta) ? null : String(q.to),
    job: q.job === 'all' ? null : q.job,
    party: q.party === 'solo' ? null : q.party,
  };
}

/** One stretch of levels on one map (or, `map` null, levels nobody has enough data on). */
export interface RouteStep {
  /** The first level of the step. */
  from: number;
  /** The level reached at its end. */
  to: number;
  /** A key of `Training.maps`; null: no map has enough data for these levels. */
  map: string | null;
  /** The class filter the numbers are from: the one asked for, or a broader one when it had no data here. */
  source: string;
  /** EXP these levels need. */
  exp: number;
  /** Hours they take at the map's EXP an hour; null without data. */
  hours: number | null;
  /** The step's EXP ÷ its hours: the map's EXP an hour, averaged over its levels by time. */
  expPerHour: number | null;
  /** The lowest and highest median EXP an hour of the level bands in the step (they differ when it spans bands). */
  expLow: number | null;
  expHigh: number | null;
  /** Some band's EXP an hour is mostly from the bar's percentage (levels 57+): written with "≈". */
  approximate: boolean;
  /** The fewest and most players behind a band of the step. */
  playersLow: number;
  playersHigh: number;
}

export interface Route {
  steps: RouteStep[];
  /** Hours over the steps with data. */
  hours: number;
  /** Every level of the route has data. */
  complete: boolean;
  /** Levels with data, and without. */
  levelsWithData: number;
  levelsWithout: number;
}

/** Broader class filters, tried in turn when the chosen one has no map for a band: the job's group, then all classes. */
export function fallbacks(job: string, meta: Meta): string[] {
  if (job === 'all') return ['all'];
  const group = meta.jobs.find((j) => j.key === job)?.group;
  return group ? [job, group, 'all'] : [job, 'all'];
}

/** The best map for one level band: the highest median EXP an hour (more players break a tie), from the first class filter that has one. */
export function bestFor(
  rows: readonly TrainingRow[],
  band: number,
  job: string,
  party: RouteQuery['party'],
  meta: Meta,
): { row: TrainingRow; source: string } | null {
  for (const source of fallbacks(job, meta)) {
    let best: TrainingRow | null = null;
    for (const r of rows) {
      if (
        r.levelBand !== band ||
        r.job !== source ||
        r.party !== party ||
        !r.expPerHour ||
        r.expPerHour.median <= 0
      )
        continue;
      if (
        !best ||
        r.expPerHour.median > best.expPerHour!.median ||
        (r.expPerHour.median === best.expPerHour!.median && r.players > best.players)
      ) {
        best = r;
      }
    }
    if (best) return { row: best, source };
  }
  return null;
}

const bandOf = (level: number) => Math.floor(level / 5) * 5;

/**
 * The route from `q.from` to `q.to`: per level the best map of its band (`bestFor`), and the hours it takes (the EXP the
 * level needs ÷ that map's median EXP an hour). Neighbouring levels on the same map, from the same class filter, make one
 * step; neighbouring levels without data make one step too, and count in no total. Null without an EXP table.
 */
export function buildRoute(rows: readonly TrainingRow[], meta: Meta, q: RouteQuery): Route | null {
  const table = meta.expTable;
  if (!table?.length) return null;
  const steps: RouteStep[] = [];
  const best = new Map<number, ReturnType<typeof bestFor>>();
  for (let level = q.from; level < q.to; level++) {
    const need = table[level - 1];
    if (need === undefined) break;
    const band = bandOf(level);
    if (!best.has(band)) best.set(band, bestFor(rows, band, q.job, q.party, meta));
    const hit = best.get(band) ?? null;
    const map = hit?.row.map ?? null;
    const source = hit?.source ?? q.job;
    const last = steps[steps.length - 1];
    const step: RouteStep =
      last && last.map === map && last.source === source
        ? last
        : {
            from: level,
            to: level,
            map,
            source,
            exp: 0,
            hours: hit ? 0 : null,
            expPerHour: null,
            expLow: null,
            expHigh: null,
            approximate: false,
            playersLow: Infinity,
            playersHigh: 0,
          };
    if (step !== last) steps.push(step);
    step.to = level + 1;
    step.exp += need;
    if (hit) {
      const e = hit.row.expPerHour!.median;
      step.hours! += need / e;
      step.expLow = Math.min(step.expLow ?? e, e);
      step.expHigh = Math.max(step.expHigh ?? e, e);
      step.approximate ||= hit.row.expApproximate;
      step.playersLow = Math.min(step.playersLow, hit.row.players);
      step.playersHigh = Math.max(step.playersHigh, hit.row.players);
    }
  }
  let hours = 0;
  let withData = 0;
  let without = 0;
  for (const s of steps) {
    if (!Number.isFinite(s.playersLow)) s.playersLow = 0;
    if (s.hours !== null) {
      s.expPerHour = s.hours > 0 ? s.exp / s.hours : null;
      hours += s.hours;
      withData += s.to - s.from;
    } else {
      without += s.to - s.from;
    }
  }
  return {
    steps,
    hours,
    complete: without === 0,
    levelsWithData: withData,
    levelsWithout: without,
  };
}

/** "35–44" for the levels a step covers (its last level is `to − 1`); one level alone: "35". */
export function stepLevels(s: Pick<RouteStep, 'from' | 'to'>): string {
  return s.to - 1 > s.from ? `${s.from}–${s.to - 1}` : String(s.from);
}

/** How long, in words that fit the size: "40 min", "4.3 h", "31 h", "1,520 h". */
export function duration(h: number): string {
  if (!Number.isFinite(h)) return '–';
  if (h < 1) return `${Math.max(1, Math.round(h * 60))} min`;
  if (h < 10) return `${Math.round(h * 10) / 10} h`;
  return `${Math.round(h).toLocaleString('en-US')} h`;
}
