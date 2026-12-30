// The training table's rules, apart from the page, so they can be tested on their own.

import type { Meta, Party, TrainingRow } from '../../data/contract';

export type Rank = 'exp' | 'profit';

/** What the training page shows: the filters (in the URL) and how it ranks. */
export interface TrainingQuery {
  level: number;
  /** "all", a group key or a job key. */
  job: string;
  party: Exclude<Party, 'unknown'>;
  rank: Rank;
}

/** Rows resting on fewer players than this are greyed (plan §8, rule 4). Still shown. */
export const THIN_PLAYERS = 5;

/** The band a first visit shows: the middle of the bands with data. */
export function defaultLevel(meta: Meta): number {
  const bands = meta.levelBands;
  return bands.length ? bands[Math.floor((bands.length - 1) / 2)] : 0;
}

/** Reads the URL's query parameters; anything unknown falls back to the default. */
export function parseQuery(params: Record<string, string | undefined>, meta: Meta): TrainingQuery {
  const level = Number(params['level']);
  const job = params['job'];
  const jobs = new Set(['all', ...meta.groups.map((g) => g.key), ...meta.jobs.map((j) => j.key)]);
  return {
    level: params['level'] && meta.levelBands.includes(level) ? level : defaultLevel(meta),
    job: job && jobs.has(job) ? job : 'all',
    party: params['party'] === 'party' ? 'party' : 'solo',
    rank: params['rank'] === 'profit' ? 'profit' : 'exp',
  };
}

/** The query parameters for a view: defaults are left out (null removes them); the level is always written. */
export function toParams(q: TrainingQuery): Record<string, string | null> {
  return {
    level: String(q.level),
    job: q.job === 'all' ? null : q.job,
    party: q.party === 'solo' ? null : q.party,
    rank: q.rank === 'exp' ? null : q.rank,
  };
}

/** The ranked number of a row, or null when the row hasn't got it. */
export function rankValue(r: TrainingRow, rank: Rank): number | null {
  return (rank === 'exp' ? r.expPerHour?.median : r.profitPerHour.median) ?? null;
}

/** The rows of one view, best first. Rows without the ranked number go last, most players first. */
export function rankRows(rows: readonly TrainingRow[], q: TrainingQuery): TrainingRow[] {
  return rows
    .filter((r) => r.levelBand === q.level && r.job === q.job && r.party === q.party)
    .sort((a, b) => {
      const va = rankValue(a, q.rank);
      const vb = rankValue(b, q.rank);
      if (va === null && vb === null) return b.players - a.players;
      if (va === null) return 1;
      if (vb === null) return -1;
      return vb - va || b.players - a.players;
    });
}

/** The right end of the bar scale: the highest "high" among the rows shown, so every range fits. */
export function scaleMax(rows: readonly TrainingRow[], rank: Rank): number {
  let max = 0;
  for (const r of rows) {
    const s = rank === 'exp' ? r.expPerHour : r.profitPerHour;
    if (s) max = Math.max(max, s.high, s.median);
  }
  return max;
}

/** A label for the class filter value: "All classes", "Warriors", "Spearman". */
export function jobLabel(job: string, meta: Meta): string {
  if (job === 'all') return 'All classes';
  return meta.groups.find((g) => g.key === job)?.name ?? meta.jobs.find((j) => j.key === job)?.name ?? job;
}

/** The class filter inside a sentence: "all classes", "warriors", "Wizard (Fire,Poison)". */
export function jobPhrase(job: string, meta: Meta): string {
  const isJob = meta.jobs.some((j) => j.key === job);
  const label = jobLabel(job, meta);
  return isJob ? label : label.toLowerCase();
}

/** Broader class filters to suggest when a view has no rows: the job's group, then all classes. */
export function broaderJobs(job: string, meta: Meta): string[] {
  if (job === 'all') return [];
  const group = meta.jobs.find((j) => j.key === job)?.group;
  return group ? [group, 'all'] : ['all'];
}

/** The class select: all classes, then per group "All warriors" and its jobs (first job first); jobs without a group apart. */
export function classOptions(meta: Meta) {
  return {
    groups: meta.groups.map((g) => ({
      key: g.key,
      name: g.name,
      jobs: meta.jobs.filter((j) => j.group === g.key).sort((a, b) => a.tier - b.tier || a.name.localeCompare(b.name)),
    })),
    loose: meta.jobs.filter((j) => !j.group),
  };
}
