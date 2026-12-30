import { ChangeDetectionStrategy, Component, computed, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { loadBy } from '../../data/load';
import { DataService, NotFoundError } from '../../data/data.service';
import { LimitsService, tooFew } from '../../data/limits';
import { RestsOn } from '../../shared/rests-on';
import { approx, compact, hours, levelBand, mesos, oneIn, perHour, share, spreadRange } from '../../data/format';
import { Icon } from '../../shared/icon';
import { Lv } from '../../shared/lv';
import { LevelDots, LevelPoint } from '../../shared/level-dots';
import { NotEnough } from '../../shared/not-enough';
import { pageTitle } from '../../shared/page-title';
import { ShowAll, firstRows } from '../../shared/show-all';

/** "/maps/:key": What is this map like? EXP an hour by level (chart), then what drops there (table). */
@Component({
  imports: [RouterLink, Icon, Lv, LevelDots, NotEnough, RestsOn, ShowAll],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './map-page.html',
  styles: `
    .chart-card { padding: 0.75rem 0.75rem 0.25rem; }
    .monsters { margin-top: 0.75rem; align-items: center; }
    .monsters { gap: 0.4rem 1.5rem; }
    .monsters li { display: inline-flex; align-items: center; gap: 0.35rem; }
    .monsters li::after { content: none !important; }
    .item { display: inline-flex; align-items: center; gap: 0.5rem; }
    h2 + p.small { margin-top: 0; }
    .party { margin: 0.6rem 0 0; }
  `,
})
export default class MapPage {
  private readonly data = inject(DataService);
  protected readonly limits = inject(LimitsService);
  /** "Fewer than 3 players have …" or "Nobody has … yet", from meta.json's threshold. */
  protected tooFew(did: string): string {
    return tooFew(this.limits.value(), did);
  }
  readonly key = input.required<string>();

  protected readonly map = loadBy(() => this.key(), (k) => this.data.map(k));
  protected readonly missing = computed(() => this.map.error() instanceof NotFoundError);

  protected readonly points = computed<LevelPoint[]>(() =>
    (this.map.value()?.byLevel ?? []).map((b) => ({
      levelBand: b.levelBand,
      median: b.expPerHour?.median ?? null,
      low: b.expPerHour?.low ?? 0,
      high: b.expPerHour?.high ?? 0,
      players: b.players,
      hours: b.hours,
      approximate: b.expApproximate,
    })),
  );

  /** Monsters players killed here first, by share; spawns nobody killed last. */
  protected readonly monsters = computed(() =>
    [...(this.map.value()?.monsters ?? [])].sort((a, b) => b.killShare - a.killShare),
  );

  /** The level band with the best EXP an hour, for the link to the training table. */
  protected readonly bestBand = computed(() => {
    let best: number | null = null;
    let v = -1;
    for (const b of this.map.value()?.byLevel ?? []) {
      if (b.expPerHour && b.expPerHour.median > v) {
        v = b.expPerHour.median;
        best = b.levelBand;
      }
    }
    return best;
  });

  /**
   * Potion cost an hour for the facts line: one typical figure, or the lowest to highest over the level bands (it grows
   * with level). Null when no band has it.
   */
  protected readonly potions = computed(() => {
    const costs = (this.map.value()?.byLevel ?? []).map((b) => b.potionCostPerHour?.median).filter((c): c is number => c !== undefined);
    if (!costs.length) return null;
    const lo = mesos(Math.min(...costs));
    const hi = mesos(Math.max(...costs));
    return lo === hi ? lo : `${lo}–${hi}`;
  });

  /** "In a party: 1.4× …": the party summary with its levels as text. */
  protected readonly party = computed(() => {
    const p = this.map.value()?.party;
    if (!p || !p.levelBands.length) return null;
    const first = p.levelBands[0];
    const last = p.levelBands[p.levelBands.length - 1];
    return { ratio: p.ratio, players: p.players, levels: `${first === 0 ? 1 : first}–${last + 4}` };
  });

  /** The ten drops most picked up an hour; the rare ones a click away. */
  protected readonly allDrops = signal(false);
  protected readonly drops = computed(() => firstRows(this.map.value()?.drops ?? [], this.allDrops()));

  /** Some band's EXP is mostly from the bar's percentage: the note under the chart says what "≈" means. */
  protected readonly anyApproximate = computed(() => (this.map.value()?.byLevel ?? []).some((b) => b.expPerHour && b.expApproximate));

  protected readonly f = { approx, compact, hours, levelBand, mesos, oneIn, perHour, share, spreadRange };

  constructor() {
    pageTitle(() => this.map.value()?.name ?? null);
  }
}
