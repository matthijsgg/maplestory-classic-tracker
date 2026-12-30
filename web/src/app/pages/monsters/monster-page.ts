import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { loadBy } from '../../data/load';
import { DataService, NotFoundError } from '../../data/data.service';
import { LimitsService, tooFew } from '../../data/limits';
import { RestsOn } from '../../shared/rests-on';
import { approx, compact, mesos, oneIn, oneInRange, share, whole } from '../../data/format';
import { Icon } from '../../shared/icon';
import { Lv } from '../../shared/lv';
import { NotEnough } from '../../shared/not-enough';
import { pageTitle } from '../../shared/page-title';

/** "/monsters/:key": What does it drop, and how often? */
@Component({
  imports: [RouterLink, Icon, Lv, NotEnough, RestsOn],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './monster-page.html',
  styles: `
    .title { display: flex; align-items: center; gap: 0.75rem; }
    .item { display: inline-flex; align-items: center; gap: 0.5rem; }
    .flag { color: var(--text-2); font-size: 0.8rem; margin-left: 0.25rem; }
    .summary { margin-top: 1.25rem; }
    .summary b { font-weight: 650; }
  `,
})
export default class MonsterPage {
  private readonly data = inject(DataService);
  protected readonly limits = inject(LimitsService);
  /** "Fewer than 3 players have …" or "Nobody has … yet", from meta.json's threshold. */
  protected tooFew(did: string): string {
    return tooFew(this.limits.value(), did);
  }
  readonly key = input.required<string>();

  protected readonly monster = loadBy(() => this.key(), (k) => this.data.monster(k));
  protected readonly missing = computed(() => this.monster.error() instanceof NotFoundError);
  /** ≈ on every rate when only what was picked up was counted. */
  protected readonly rough = computed(() => this.monster.value()?.fullLoot === false);
  protected readonly anyShared = computed(() => this.monster.value()?.drops.some((d) => d.shared) ?? false);

  protected readonly f = { approx, compact, mesos, oneIn, oneInRange, share, whole };

  constructor() {
    pageTitle(() => this.monster.value()?.name ?? null);
  }
}
