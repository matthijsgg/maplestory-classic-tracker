import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import { restsOn } from '../data/format';
import { LimitsService, isThin, thinTitle } from '../data/limits';

/** What a number rests on, "1 player · 3 h", greyed (with a tooltip saying why) when that is fewer players than meta.json's thin level. */
@Component({
  selector: 'app-rests-on',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<span [class.thin-note]="thin()" [attr.title]="thin() ? title() : null">{{
    text()
  }}</span>`,
})
export class RestsOn {
  private readonly limits = inject(LimitsService);
  readonly players = input.required<number>();
  readonly hours = input<number>();

  protected readonly text = computed(() => restsOn(this.players(), this.hours()));
  protected readonly thin = computed(() => isThin(this.players(), this.limits.value()));
  protected readonly title = computed(() => thinTitle(this.players(), this.limits.value()));
}
