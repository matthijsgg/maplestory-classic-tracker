import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import type { TrainingRow } from '../../data/contract';
import { load } from '../../data/load';
import { DataService } from '../../data/data.service';
import { compact, hours, levelBand, spreadRange } from '../../data/format';
import { urlQuery } from '../../data/url-state';
import { NotEnough } from '../../shared/not-enough';
import { RangeBar } from '../../shared/range-bar';
import {
  THIN_PLAYERS,
  TrainingQuery,
  broaderJobs,
  jobLabel,
  jobPhrase,
  parseQuery,
  rankRows,
  scaleMax,
  toParams,
} from './training.logic';

/** "/": Where should I train? Maps ranked by EXP (or profit) an hour, for one level band, class and solo/party. */
@Component({
  imports: [RouterLink, RangeBar, NotEnough],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './training-page.html',
  styleUrl: './training-page.scss',
})
export default class TrainingPage {
  private readonly data = inject(DataService);
  private readonly url = urlQuery();

  protected readonly meta = load(() => this.data.meta());
  protected readonly training = load(() => this.data.training());

  protected readonly q = computed(() => {
    const m = this.meta.value();
    return m ? parseQuery(this.url.params(), m) : null;
  });

  protected readonly rows = computed(() => {
    const t = this.training.value();
    const q = this.q();
    return t && q ? rankRows(t.rows, q) : [];
  });

  protected readonly max = computed(() => {
    const q = this.q();
    return q ? scaleMax(this.rows(), q.rank) : 0;
  });

  /** The class select: all classes, then per group "All warriors" and its jobs; jobs without a group last. */
  protected readonly classOptions = computed(() => {
    const m = this.meta.value();
    if (!m) return { groups: [], loose: [] };
    return {
      groups: m.groups.map((g) => ({
        key: g.key,
        name: g.name,
        jobs: m.jobs.filter((j) => j.group === g.key).sort((a, b) => a.tier - b.tier || a.name.localeCompare(b.name)),
      })),
      loose: m.jobs.filter((j) => !j.group),
    };
  });

  /** For the empty state: broader filters that might have data. */
  protected readonly suggestions = computed(() => {
    const m = this.meta.value();
    const q = this.q();
    const t = this.training.value();
    if (!m || !q || !t) return [];
    const out: { label: string; change: Partial<TrainingQuery> }[] = [];
    for (const job of broaderJobs(q.job, m)) {
      if (rankRows(t.rows, { ...q, job }).length) out.push({ label: jobLabel(job, m), change: { job } });
    }
    if (q.party === 'party' && rankRows(t.rows, { ...q, party: 'solo' }).length) {
      out.push({ label: 'Solo', change: { party: 'solo' } });
    }
    return out;
  });

  protected readonly thinPlayers = THIN_PLAYERS;
  protected readonly compact = compact;
  protected readonly spreadRange = spreadRange;
  protected readonly band = levelBand;
  protected readonly hrs = hours;

  protected mapName(key: string): string {
    return this.training.value()?.maps[key]?.name ?? key;
  }

  protected street(key: string): string {
    return this.training.value()?.maps[key]?.street ?? '';
  }

  protected jobName(job: string): string {
    const m = this.meta.value();
    return m ? jobPhrase(job, m) : job;
  }

  protected ranked(r: TrainingRow) {
    return this.q()?.rank === 'profit' ? r.profitPerHour : r.expPerHour;
  }

  protected other(r: TrainingRow) {
    return this.q()?.rank === 'profit' ? r.expPerHour : r.profitPerHour;
  }

  protected set(change: Partial<TrainingQuery>): void {
    const q = this.q();
    if (q) this.url.write(toParams({ ...q, ...change }));
  }

  protected setFrom(e: Event, field: 'level' | 'job'): void {
    const v = (e.target as HTMLSelectElement).value;
    this.set(field === 'level' ? { level: Number(v) } : { job: v });
  }
}
