import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  afterNextRender,
  computed,
  inject,
  input,
  signal,
} from '@angular/core';
import { approx, compact, levelBand, restsOn, spreadRange } from '../data/format';

export interface LevelPoint {
  levelBand: number;
  /** Null: not enough players for this number. */
  median: number | null;
  low: number;
  high: number;
  players: number;
  hours: number;
  /** Mostly from the bar's percentage (levels 57+): written with "≈". */
  approximate?: boolean;
}

/**
 * A number over level bands: per band a dot at the median player and a light band over the middle half of players
 * (25th–75th percentile). One axis, starting at zero. Each band is a hover and keyboard target with a tooltip; the
 * caller puts the same numbers in a table view, so the tooltip never gates a value.
 */
@Component({
  selector: 'app-level-dots',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <svg [attr.width]="width()" [attr.height]="H" role="group" [attr.aria-label]="ariaLabel()">
      <!-- gridlines and y ticks -->
      @for (t of ticks(); track t) {
        <line class="grid" [class.base]="t === 0" [attr.x1]="M.l" [attr.x2]="width() - M.r" [attr.y1]="y(t)" [attr.y2]="y(t)" />
        <text class="tick" [attr.x]="M.l - 8" [attr.y]="y(t)" dy="0.32em" text-anchor="end">{{ fmt(t) }}</text>
      }
      @for (p of points(); track p.levelBand; let i = $index) {
        <g
          class="col"
          [class.active]="active() === i"
          tabindex="0"
          role="img"
          [attr.aria-label]="describe(p)"
          (pointerenter)="active.set(i)"
          (pointerleave)="active.set(null)"
          (focus)="active.set(i)"
          (blur)="active.set(null)"
        >
          <rect class="hit" [attr.x]="cx(i) - step() / 2" [attr.y]="M.t - 8" [attr.width]="step()" [attr.height]="plotH + 8" />
          @if (p.median !== null) {
            <rect class="band" [attr.x]="cx(i) - 8" [attr.y]="y(p.high)" width="16" [attr.height]="Math.max(2, y(p.low) - y(p.high))" rx="3" />
            <circle class="dot" [attr.cx]="cx(i)" [attr.cy]="y(p.median)" r="5" />
            @if (i === best()) {
              <text class="value" [attr.x]="cx(i) + 12" [attr.y]="y(p.median)" dy="0.32em">{{ fmt(p.median, p.approximate) }}</text>
            }
          } @else {
            <text class="none" [attr.x]="cx(i)" [attr.y]="y(0) - 10" text-anchor="middle">no data</text>
          }
          <text class="tick" [attr.x]="cx(i)" [attr.y]="H - M.b + 20" text-anchor="middle">{{ band(p.levelBand) }}</text>
        </g>
      }
      <text class="axis-title" [attr.x]="M.l + plotW() / 2" [attr.y]="H - 2" text-anchor="middle">your level</text>
    </svg>
    @if (tip(); as t) {
      <div class="tip" [style.left.px]="t.left" [style.top.px]="t.top" aria-hidden="true">
        <strong>{{ t.value }}</strong>
        <span>{{ t.range }}</span>
        <span class="muted">Level {{ t.band }} · {{ t.rests }}</span>
      </div>
    }
  `,
  styles: `
    :host {
      display: block;
      position: relative;
    }
    svg {
      display: block;
      overflow: visible;
      font-size: 12px;
    }
    .grid {
      stroke: var(--grid);
      stroke-width: 1;
      shape-rendering: crispEdges;
    }
    .grid.base {
      stroke: var(--axis);
    }
    .tick,
    .axis-title,
    .none {
      fill: var(--text-2);
      font-variant-numeric: tabular-nums;
    }
    .value {
      fill: var(--text);
      font-weight: 600;
      font-size: 13px;
    }
    .hit {
      fill: transparent;
    }
    .col {
      outline: none;
      cursor: default;
    }
    .col.active .hit {
      fill: var(--hover);
    }
    .col:focus-visible .hit {
      stroke: var(--focus);
      stroke-width: 2;
    }
    .band {
      fill: var(--band);
    }
    .dot {
      fill: var(--series);
      stroke: var(--surface);
      stroke-width: 2;
    }
    /* Dark see-through box with white letters, like the game's item tooltips. */
    .tip {
      position: absolute;
      transform: translate(-50%, calc(-100% - 10px));
      background: var(--tip);
      color: var(--tip-ink);
      border: 1px solid rgba(255, 255, 255, 0.25);
      box-shadow: 0 4px 16px rgba(0, 0, 0, 0.25);
      border-radius: 6px;
      padding: 0.4rem 0.6rem;
      font-size: 0.8rem;
      line-height: 1.35;
      white-space: nowrap;
      pointer-events: none;
      display: flex;
      flex-direction: column;
      z-index: 2;
    }
    .tip strong {
      font-size: 0.95rem;
    }
    .tip .muted {
      color: var(--tip-ink-2);
    }
  `,
})
export class LevelDots {
  readonly points = input.required<LevelPoint[]>();
  /** "EXP/h": what the numbers are, for the tooltip and the screen-reader text. */
  readonly unit = input('EXP/h');

  protected readonly Math = Math;
  protected readonly H = 250;
  protected readonly M = { l: 48, r: 56, t: 16, b: 46 };
  protected readonly plotH = this.H - this.M.t - this.M.b;
  protected readonly width = signal(640);
  protected readonly active = signal<number | null>(null);

  protected readonly plotW = computed(() => Math.max(100, this.width() - this.M.l - this.M.r));
  protected readonly step = computed(() => this.plotW() / Math.max(1, this.points().length));

  /** Nice ticks from 0 past the highest "high". */
  protected readonly ticks = computed(() => {
    const max = Math.max(1, ...this.points().map((p) => (p.median === null ? 0 : p.high)));
    const raw = max / 4;
    const mag = Math.pow(10, Math.floor(Math.log10(raw)));
    const step = [1, 2, 2.5, 5, 10].map((m) => m * mag).find((s) => s >= raw) ?? raw;
    const out: number[] = [];
    for (let t = 0; t <= max + step * 0.001 || out.length < 2; t += step) out.push(Math.round(t));
    if (out[out.length - 1] < max) out.push(out[out.length - 1] + step);
    return out;
  });
  private readonly top = computed(() => this.ticks()[this.ticks().length - 1] || 1);

  /** The band with the highest median: the one value printed on the chart. */
  protected readonly best = computed(() => {
    let best = -1;
    let v = -Infinity;
    this.points().forEach((p, i) => {
      if (p.median !== null && p.median > v) {
        v = p.median;
        best = i;
      }
    });
    return best;
  });

  protected readonly tip = computed(() => {
    const i = this.active();
    const p = i === null ? undefined : this.points()[i];
    if (!p || i === null) return null;
    const left = Math.min(Math.max(this.cx(i), 90), this.width() - 90);
    return {
      left,
      top: p.median === null ? this.y(0) - 24 : this.y(p.high),
      value: p.median === null ? 'Not enough data yet' : `${this.fmt(p.median, p.approximate)} ${this.unit()}`,
      range: p.median === null ? '' : `middle half of players: ${spreadRange(p)}`,
      band: levelBand(p.levelBand),
      rests: restsOn(p.players, p.hours),
    };
  });

  protected readonly ariaLabel = computed(() => `${this.unit()} by level band, ${this.points().length} bands`);

  constructor() {
    const host = inject(ElementRef<HTMLElement>).nativeElement as HTMLElement;
    const destroyRef = inject(DestroyRef);
    afterNextRender(() => {
      const ro = new ResizeObserver(([e]) => this.width.set(Math.round(e.contentRect.width)));
      ro.observe(host);
      destroyRef.onDestroy(() => ro.disconnect());
    });
  }

  protected cx(i: number): number {
    return this.M.l + this.step() * (i + 0.5);
  }

  protected y(v: number): number {
    return this.M.t + this.plotH * (1 - v / this.top());
  }

  protected fmt(v: number, approximate = false): string {
    return approx(compact(v), approximate);
  }

  protected band(b: number): string {
    return levelBand(b);
  }

  protected describe(p: LevelPoint): string {
    const head = `Level ${levelBand(p.levelBand)}: `;
    if (p.median === null) return head + 'not enough data yet';
    return `${head}${this.fmt(p.median, p.approximate)} ${this.unit()}, middle half ${spreadRange(p)}, ${restsOn(p.players, p.hours)}`;
  }
}
