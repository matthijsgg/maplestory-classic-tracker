import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';

/**
 * One horizontal bar on a shared scale (0 → `max`): the bar ends at the value (the median player), and an optional
 * light band behind it spans `low`–`high` (the middle half of players). The number itself is printed beside the bar
 * by the caller, so the bar never has to hold text. Percent coordinates: the bar stretches with its cell.
 */
@Component({
  selector: 'app-range-bar',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <svg [attr.height]="height" width="100%" role="img" [attr.aria-label]="label()" focusable="false">
      <title>{{ label() }}</title>
      @if (band(); as b) {
        <rect class="band" [class.thin]="thin()" [attr.x]="b.x + '%'" [attr.width]="b.w + '%'" y="1" [attr.height]="height - 2" rx="3" />
      }
      @if (barW() > 0) {
        <rect class="bar" [class.thin]="thin()" x="0" [attr.width]="barW() + '%'" [attr.y]="barY" [attr.height]="barH" rx="4" />
        <!-- square at the baseline: only the data end is rounded -->
        <rect class="bar" [class.thin]="thin()" x="0" [attr.width]="squareW()" [attr.y]="barY" [attr.height]="barH" />
      }
    </svg>
  `,
  styles: `
    :host {
      display: block;
      min-width: 4rem;
      line-height: 0;
    }
    svg {
      display: block;
      overflow: visible;
    }
    .bar {
      fill: var(--series);
    }
    .band {
      fill: var(--band);
    }
    .bar.thin {
      fill: var(--thin);
    }
    .band.thin {
      fill: var(--thin-band);
    }
  `,
})
export class RangeBar {
  readonly value = input.required<number>();
  readonly max = input.required<number>();
  readonly low = input<number | null>(null);
  readonly high = input<number | null>(null);
  /** Rests on few players: drawn grey. */
  readonly thin = input(false);
  readonly label = input('');

  protected readonly height = 20;
  protected readonly barH = 10;
  protected readonly barY = (20 - 10) / 2;

  private pct(x: number): number {
    const m = this.max();
    return m > 0 ? Math.max(0, Math.min(100, (x / m) * 100)) : 0;
  }

  protected readonly barW = computed(() => this.pct(this.value()));
  /** The square part is at most 4px and never longer than the bar. */
  protected readonly squareW = computed(() => (this.barW() > 3 ? 4 : 0));
  protected readonly band = computed(() => {
    const lo = this.low();
    const hi = this.high();
    if (lo === null || hi === null) return null;
    const x = this.pct(lo);
    return { x, w: Math.max(0.5, this.pct(hi) - x) };
  });
}
