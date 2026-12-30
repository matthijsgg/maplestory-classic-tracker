// The monster list's filters and order, apart from the page, so they can be tested on their own.

import type { MonsterSummary } from '../../data/contract';

export type MonsterSort = 'level' | 'exp-hp';

export interface MonstersQuery {
  /** Part of the name; empty: any. */
  q: string;
  /** "Near my level": monsters within ±NEAR of it; null: any level. */
  level: number | null;
  sort: MonsterSort;
}

/** How far from the player's level a monster still counts as near. */
export const NEAR = 5;

export function parseMonstersQuery(params: Record<string, string | undefined>): MonstersQuery {
  const level = params['level'];
  const n = level && /^\d{1,3}$/.test(level) ? Number(level) : NaN;
  return {
    q: params['q'] ?? '',
    level: n >= 1 && n <= 250 ? n : null,
    sort: params['sort'] === 'exp-hp' ? 'exp-hp' : 'level',
  };
}

/** Defaults are left out of the URL. */
export function toMonstersParams(q: MonstersQuery): Record<string, string | null> {
  return {
    q: q.q || null,
    level: q.level === null ? null : String(q.level),
    sort: q.sort === 'level' ? null : q.sort,
  };
}

/** EXP for each 1,000 HP the monster has (maplestory.io's numbers): how much a hit's worth of damage pays. Null when unknown. */
export function expPerThousandHp(m: Pick<MonsterSummary, 'exp' | 'hp'>): number | null {
  return m.exp !== null && m.hp !== null && m.hp > 0 ? (m.exp / m.hp) * 1000 : null;
}

/** The list for a view: name and level filters, then lowest level first, or most EXP for its HP first (unknowns last). */
export function monsterRows(list: readonly MonsterSummary[], q: MonstersQuery): MonsterSummary[] {
  const name = q.q.trim().toLowerCase();
  const byLevel = (a: MonsterSummary, b: MonsterSummary) =>
    (a.level ?? 999) - (b.level ?? 999) || a.name.localeCompare(b.name);
  return list
    .filter((m) => !name || m.name.toLowerCase().includes(name))
    .filter((m) => q.level === null || (m.level !== null && Math.abs(m.level - q.level) <= NEAR))
    .sort((a, b) => {
      if (q.sort === 'level') return byLevel(a, b);
      const va = expPerThousandHp(a);
      const vb = expPerThousandHp(b);
      if (va === null || vb === null)
        return va === null && vb === null ? byLevel(a, b) : va === null ? 1 : -1;
      return vb - va || byLevel(a, b);
    });
}

/** "62", "8.3", "210": EXP per 1,000 HP with as many digits as it deserves. */
export function expPerHpText(x: number | null): string {
  if (x === null || !Number.isFinite(x)) return '–';
  if (x >= 10) return String(Math.round(x));
  return String(Math.round(x * 10) / 10);
}
