import { Injectable, computed, inject } from '@angular/core';
import type { Meta } from './contract';
import { DataService } from './data.service';
import { load } from './load';

/**
 * The rules the data files were made with (CONTRACT §4.1 and §4.9): how many players and days a number needs, below how
 * many players it is greyed as thin, and so on. Read from meta.json, never assumed: a small pool of friends shows numbers
 * resting on one player, the standard rules need 3 players on 2 days.
 */
export interface Limits {
  /** "standard", "small" or "custom". */
  profile: string;
  minPlayers: number;
  minDays: number;
  /** A number resting on fewer players than this is greyed as thin (plan §8, rule 4). Still shown. */
  thinPlayers: number;
  newInstallDays: number;
  holdOutliers: boolean;
  /** One install's most share of a number; null: no cap. */
  maxShare: number | null;
}

/** The standard rules: what files made before meta.json carried the rules were made with. */
export const STANDARD_LIMITS: Limits = {
  profile: 'standard',
  minPlayers: 3,
  minDays: 2,
  thinPlayers: 5,
  newInstallDays: 2,
  holdOutliers: true,
  maxShare: 0.25,
};

export function limitsOf(meta: Meta | undefined): Limits {
  if (!meta) return STANDARD_LIMITS;
  const d = STANDARD_LIMITS;
  return {
    profile: meta.profile ?? d.profile,
    minPlayers: meta.minPlayers ?? d.minPlayers,
    minDays: meta.minDays ?? d.minDays,
    thinPlayers: meta.thinPlayers ?? d.thinPlayers,
    newInstallDays: meta.newInstallDays ?? d.newInstallDays,
    holdOutliers: meta.holdOutliers ?? d.holdOutliers,
    maxShare: meta.maxShare === undefined ? d.maxShare : meta.maxShare,
  };
}

const plural = (n: number, one: string, many: string) => `${n} ${n === 1 ? one : many}`;

/** True when a number resting on this many players is greyed. */
export function isThin(players: number, l: Limits): boolean {
  return players < l.thinPlayers;
}

/** A small pool: numbers may rest on a single player. */
export function isSmall(l: Limits): boolean {
  return l.minPlayers < 2;
}

/** Why a number may be missing: "Fewer than 3 players have shared time on this map, or only on one day". */
export function tooFew(l: Limits, did: string): string {
  const days =
    l.minDays > 1
      ? l.minDays === 2
        ? ', or only on one day'
        : `, or on fewer than ${l.minDays} days`
      : '';
  return l.minPlayers > 1
    ? `Fewer than ${l.minPlayers} players have ${did}${days}`
    : `Nobody has ${did} yet${days}`;
}

/** Under the training table: which maps show at all. */
export function whichShow(l: Limits): string {
  if (l.minPlayers <= 1 && l.minDays <= 1)
    return "Every map someone shared shows, even one player's.";
  return `Only maps with at least ${plural(l.minPlayers, 'player', 'players')} on ${plural(l.minDays, 'day', 'days')} show.`;
}

/** The chart key's part for greyed rows: "grey: fewer than 5 players", "grey: one player only"; empty when nothing greys. */
export function thinKey(l: Limits): string {
  if (l.thinPlayers <= 1) return '';
  return l.thinPlayers === 2
    ? 'grey: one player only'
    : `grey: fewer than ${l.thinPlayers} players`;
}

/** A tooltip for a greyed number. */
export function thinTitle(players: number, l: Limits): string {
  return players === 1
    ? "Rests on one player's play: it may not hold for others."
    : `Rests on fewer than ${l.thinPlayers} players: it may not hold for others.`;
}

/** The About page's lines on how much a number needs and how far one player counts. */
export function ruleLines(l: Limits): string[] {
  const lines: string[] = [];
  if (isSmall(l)) {
    lines.push(
      'This is a small pool of a few players, so a number shows as soon as anyone shared it' +
        (l.minDays > 1 ? ` on ${plural(l.minDays, 'day', 'days')}` : '') +
        ". Many rest on one player's play: each says how many players and hours it rests on.",
    );
  } else {
    lines.push(
      `A number shows only when ${plural(l.minPlayers, 'player', 'players')} or more shared it on ${plural(l.minDays, 'day', 'days')} or more. ` +
        'Otherwise the site says “not enough data yet”.',
    );
  }
  if (l.thinPlayers > 1)
    lines.push(
      `Numbers resting on ${l.thinPlayers === 2 ? 'one player' : `fewer than ${l.thinPlayers} players`} are grey.`,
    );
  const share =
    l.maxShare === null
      ? null
      : l.maxShare === 0.25
        ? 'a quarter'
        : `${Math.round(l.maxShare * 100)}%`;
  const checks = l.holdOutliers
    ? 'far-off numbers are left out until checked'
    : 'far-off numbers are flagged for a check but still count';
  lines.push(
    share
      ? `One player counts for at most ${share} of any number; ${checks}.`
      : `Every player counts in full; ${checks}.`,
  );
  return lines;
}

/** The rules from meta.json, for any page or component; the standard ones until it has loaded. */
@Injectable({ providedIn: 'root' })
export class LimitsService {
  private readonly data = inject(DataService);
  private readonly meta = load(async () => this.data.meta());
  readonly value = computed(() => limitsOf(this.meta.value()));

  isThin(players: number): boolean {
    return isThin(players, this.value());
  }
}
