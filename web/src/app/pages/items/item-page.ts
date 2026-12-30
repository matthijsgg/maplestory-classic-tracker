import { ChangeDetectionStrategy, Component, computed, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { loadBy } from '../../data/load';
import { DataService, NotFoundError } from '../../data/data.service';
import { LimitsService, tooFew } from '../../data/limits';
import { RestsOn } from '../../shared/rests-on';
import { compact, mesos, oneIn, oneInRange, perHour, whole } from '../../data/format';
import { Icon } from '../../shared/icon';
import { Lv } from '../../shared/lv';
import { NotEnough } from '../../shared/not-enough';
import { pageTitle } from '../../shared/page-title';
import { RangeBar } from '../../shared/range-bar';
import { ShowAll, firstRows } from '../../shared/show-all';

/** "/items/:key": Where do I get this? Monsters by chance (table), then maps by drops an hour (bars). */
@Component({
  imports: [RouterLink, Icon, Lv, NotEnough, RangeBar, RestsOn, ShowAll],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './item-page.html',
  styles: `
    .title { display: flex; align-items: center; gap: 0.75rem; }
    .who { display: inline-flex; align-items: center; gap: 0.5rem; }
    .bars { list-style: none; margin: 0; padding: 0.25rem 1rem; }
    .bars li {
      display: grid;
      grid-template-columns: minmax(8rem, 15rem) 1fr 7.5rem;
      gap: 0.75rem;
      align-items: center;
      padding: 0.5rem 0;
      border-bottom: 1px solid var(--grid);
    }
    .bars li:last-child { border-bottom: 0; }
    .bars .val { font-weight: 600; font-variant-numeric: tabular-nums; }
    @media (max-width: 640px) {
      .bars li { grid-template-columns: 1fr 6.5rem; }
      .bars app-range-bar { grid-column: 1 / -1; grid-row: 2; }
    }
  `,
})
export default class ItemPage {
  private readonly data = inject(DataService);
  protected readonly limits = inject(LimitsService);
  /** "Fewer than 3 players have …" or "Nobody has … yet", from meta.json's threshold. */
  protected tooFew(did: string): string {
    return tooFew(this.limits.value(), did);
  }
  readonly key = input.required<string>();

  protected readonly item = loadBy(() => this.key(), (k) => this.data.item(k));
  protected readonly missing = computed(() => this.item.error() instanceof NotFoundError);
  protected readonly maxPerHour = computed(() => Math.max(0, ...(this.item.value()?.maps ?? []).map((m) => m.perHour)));

  /** Common items drop from dozens of monsters on dozens of maps: the first ten of each, the rest a click away. */
  protected readonly allMonsters = signal(false);
  protected readonly allMaps = signal(false);
  protected readonly monsters = computed(() => firstRows(this.item.value()?.monsters ?? [], this.allMonsters()));
  protected readonly maps = computed(() => firstRows(this.item.value()?.maps ?? [], this.allMaps()));

  protected readonly f = { compact, mesos, oneIn, oneInRange, perHour, whole };

  constructor() {
    pageTitle(() => this.item.value()?.name ?? null);
  }
}
