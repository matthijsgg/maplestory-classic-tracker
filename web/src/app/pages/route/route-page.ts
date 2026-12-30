import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { load } from '../../data/load';
import { DataService } from '../../data/data.service';
import { approx, compact } from '../../data/format';
import { urlQuery } from '../../data/url-state';
import { Lv } from '../../shared/lv';
import { NotEnough } from '../../shared/not-enough';
import { classOptions, jobLabel, jobPhrase } from '../training/training.logic';
import { limitsOf, thinKey, tooFew } from '../../data/limits';
import { RouteBar } from './route-bar';
import {
  MIN_LEVEL,
  RouteQuery,
  RouteStep,
  buildRoute,
  duration,
  maxLevel,
  parseRouteQuery,
  stepLevels,
  toRouteParams,
} from './route.logic';

/** "/route": How do I get from level X to Y fastest? The best map per stretch of levels, and the hours each takes. */
@Component({
  imports: [RouterLink, Lv, NotEnough, RouteBar],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './route-page.html',
  styleUrl: './route-page.scss',
})
export default class RoutePage {
  private readonly data = inject(DataService);
  private readonly url = urlQuery();

  protected readonly meta = load(() => this.data.meta());
  protected readonly training = load(() => this.data.training());

  protected readonly q = computed(() => {
    const m = this.meta.value();
    return m ? parseRouteQuery(this.url.params(), m) : null;
  });

  protected readonly route = computed(() => {
    const m = this.meta.value();
    const t = this.training.value();
    const q = this.q();
    return m && t && q ? buildRoute(t.rows, m, q) : null;
  });

  protected readonly withData = computed(() =>
    (this.route()?.steps ?? []).filter((s) => s.map !== null),
  );
  protected readonly missing = computed(() =>
    (this.route()?.steps ?? []).filter((s) => s.map === null),
  );
  protected readonly anyFallback = computed(() =>
    this.withData().some((s) => s.source !== this.q()?.job),
  );
  protected readonly anyApproximate = computed(() => this.withData().some((s) => s.approximate));

  protected readonly names = computed(() => {
    const maps = this.training.value()?.maps ?? {};
    return Object.fromEntries(Object.entries(maps).map(([k, v]) => [k, v.name]));
  });

  protected readonly classOptions = computed(() => {
    const m = this.meta.value();
    return m ? classOptions(m) : { groups: [], loose: [] };
  });

  protected readonly fromLevels = computed(() =>
    range(MIN_LEVEL, maxLevel(this.meta.value()!) - 1),
  );
  protected readonly toLevels = computed(() => {
    const q = this.q();
    return q ? range(q.from + 1, maxLevel(this.meta.value()!)) : [];
  });

  /** For the empty state: a broader class, or solo. */
  protected readonly suggestions = computed(() => {
    const m = this.meta.value();
    const t = this.training.value();
    const q = this.q();
    if (!m || !t || !q) return [];
    const out: { label: string; change: Partial<RouteQuery> }[] = [];
    if (q.party === 'party' && buildRoute(t.rows, m, { ...q, party: 'solo' })?.levelsWithData) {
      out.push({ label: 'Solo', change: { party: 'solo' } });
    }
    return out;
  });

  protected readonly limits = computed(() => limitsOf(this.meta.value()));
  protected readonly thinPlayers = computed(() => this.limits().thinPlayers);
  /** "Grey: fewer than 5 players." for the note under the table; empty when nothing greys. */
  protected readonly thinNote = computed(() => {
    const k = thinKey(this.limits());
    return k ? ` ${k[0].toUpperCase()}${k.slice(1)}.` : '';
  });
  /** A level range without a usable map: "Fewer than 3 players have shared these levels, or only on one day". */
  protected readonly gapText = computed(() => tooFew(this.limits(), 'shared these levels'));
  protected readonly duration = duration;
  protected readonly levels = stepLevels;

  protected mapName(key: string | null): string {
    return (key && this.training.value()?.maps[key]?.name) || key || '';
  }

  protected street(key: string | null): string {
    return (key && this.training.value()?.maps[key]?.street) || '';
  }

  protected jobName(job: string): string {
    const m = this.meta.value();
    return m ? jobPhrase(job, m) : job;
  }

  protected sourceLabel(job: string): string {
    const m = this.meta.value();
    return m ? jobLabel(job, m).toLowerCase() : job;
  }

  /** "152k", "≈ 410k", or "121k–152k" when the step spans bands with different EXP an hour. */
  protected expText(s: RouteStep): string {
    if (s.expLow === null || s.expHigh === null) return '–';
    const lo = compact(s.expLow);
    const hi = compact(s.expHigh);
    return approx(lo === hi ? lo : `${lo}–${hi}`, s.approximate);
  }

  /** A step's time; "≈" only where its EXP an hour is approximate, as everywhere on the site. */
  protected timeText(s: RouteStep): string {
    return approx(duration(s.hours ?? 0), s.approximate);
  }

  protected players(s: RouteStep): string {
    if (s.playersLow !== s.playersHigh) return `${s.playersLow}–${s.playersHigh} players`;
    return s.playersLow === 1 ? 'one player' : `${s.playersLow} players`;
  }

  protected set(change: Partial<RouteQuery>): void {
    const q = this.q();
    const m = this.meta.value();
    if (!q || !m) return;
    const next = { ...q, ...change };
    const params = toRouteParams(next, m);
    // A new start drops an end that was never chosen, or that it passes: the end follows the start again (the next job
    // advancement).
    if (change.from !== undefined && (!this.url.params()['to'] || next.to <= next.from))
      params['to'] = null;
    this.url.write(params);
  }

  protected setFrom(e: Event, field: 'from' | 'to' | 'job'): void {
    const v = (e.target as HTMLSelectElement).value;
    this.set(field === 'job' ? { job: v } : { [field]: Number(v) });
  }
}

function range(a: number, b: number): number[] {
  const out: number[] = [];
  for (let i = a; i <= b; i++) out.push(i);
  return out;
}
