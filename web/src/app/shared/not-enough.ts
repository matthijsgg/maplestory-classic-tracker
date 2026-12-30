import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import { LimitsService, tooFew } from '../data/limits';

/**
 * Where a number or a whole view is missing because it rests on too few players (meta.json's threshold).
 * `inline` for a table cell; otherwise a block with an optional hint of what to try instead.
 */
@Component({
  selector: 'app-not-enough',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (inline()) {
      <span class="inline">not enough data yet</span>
    } @else {
      <div class="block" role="status">
        <p class="title">Not enough data yet</p>
        <p class="why">
          @if (what()) {
            {{ what() }}
          } @else {
            {{ fallback() }}.
          }
        </p>
        <ng-content />
      </div>
    }
  `,
  styles: `
    .inline {
      color: var(--text-2);
      font-size: 0.85rem;
      font-style: italic;
      white-space: nowrap;
    }
    .block {
      border: 1px dashed var(--axis);
      border-radius: 10px;
      padding: 1rem 1.25rem;
      background: var(--surface);
    }
    .title {
      font-weight: 600;
      margin: 0 0 0.25rem;
    }
    .why {
      color: var(--text-2);
      margin: 0;
    }
  `,
})
export class NotEnough {
  private readonly limits = inject(LimitsService);
  readonly inline = input(false);
  readonly what = input<string>();
  protected readonly fallback = computed(() => tooFew(this.limits.value(), 'shared this'));
}
