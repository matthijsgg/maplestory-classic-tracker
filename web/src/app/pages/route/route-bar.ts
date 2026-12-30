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
import { Lv } from '../../shared/lv';
import { approx, compact } from '../../data/format';
import { RouteStep, duration, stepLevels } from './route.logic';

/** A step as the bar draws it: its share of the hours and where it starts, in percent of the bar. */
interface Part {
  step: RouteStep;
  name: string;
  left: number;
  width: number;
}

/**
 * Where the hours of a route go: one tall bar split into its steps (dataviz: tall segmented bar), widths by hours, in
 * order of level, so the bar reads left to right like the climb. One hue (the series colour; grey on few players) with a
 * 2px gap between steps: they are told apart by place and by the level under each start, as the table's rows below.
 * Hover or keyboard focus gives a step's levels, map and hours; the table holds the same numbers, so nothing is gated.
 * Steps without data have no hours and are not drawn.
 */
@Component({
  selector: 'app-route-bar',
  imports: [Lv],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="bar" role="group" [attr.aria-label]="ariaLabel()">
      @for (p of parts(); track p.step.from; let i = $index) {
        <div
          class="part"
          [style.flex-grow]="p.step.hours"
          tabindex="0"
          role="img"
          [attr.aria-label]="describe(p)"
          [class.active]="active() === i"
          [class.thin]="p.step.playersLow < thinBelow()"
          (pointerenter)="active.set(i)"
          (pointerleave)="active.set(null)"
          (focus)="active.set(i)"
          (blur)="active.set(null)"
        ></div>
      }
    </div>
    <div class="levels" aria-hidden="true">
      @for (l of labels(); track l.level) {
        <span class="lvl" [class.end]="l.end" [style.left.%]="l.at"
          ><app-lv [level]="l.level"
        /></span>
      }
    </div>
    @if (tip(); as t) {
      <div class="tip" [style.left.px]="t.left" aria-hidden="true">
        <strong>{{ t.time }}</strong>
        <span>Levels {{ t.levels }}</span>
        <span class="muted">{{ t.name }}</span>
      </div>
    }
  `,
  styles: `
    :host {
      display: block;
      position: relative;
      padding-bottom: 2rem;
    }
    .bar {
      display: flex;
      gap: 2px;
      height: 28px;
    }
    .part {
      flex: 1 1 0;
      min-width: 3px;
      background: var(--series);
      border-radius: 4px;
      outline: none;
      cursor: default;
    }
    .part.thin {
      background: var(--thin);
    }
    .part.active {
      filter: brightness(1.12);
    }
    .part:focus-visible {
      box-shadow:
        0 0 0 2px var(--surface),
        0 0 0 4px var(--focus);
    }
    .levels {
      position: relative;
      height: 0;
    }
    .lvl {
      position: absolute;
      top: 6px;
      transform: translateX(0);
      line-height: 1;
    }
    .lvl.end {
      transform: translateX(-100%);
    }
    /* Dark see-through box with white letters, like the game's item tooltips (as on the other charts). */
    .tip {
      position: absolute;
      top: 0;
      transform: translate(-50%, calc(-100% - 8px));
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
export class RouteBar {
  /** The steps with data, in level order. */
  readonly steps = input.required<RouteStep[]>();
  /** Steps resting on fewer players than this are drawn grey, as in the table and on the training page. */
  readonly thinBelow = input(0);
  /** Map key → name, for the tooltip and the screen-reader text. */
  readonly names = input<Record<string, string>>({});

  protected readonly width = signal(640);
  protected readonly active = signal<number | null>(null);

  private readonly total = computed(() => this.steps().reduce((t, s) => t + (s.hours ?? 0), 0));

  protected readonly parts = computed<Part[]>(() => {
    const total = this.total() || 1;
    let left = 0;
    return this.steps().map((step) => {
      const width = ((step.hours ?? 0) / total) * 100;
      const p = { step, name: (step.map && this.names()[step.map]) || step.map || '', left, width };
      left += width;
      return p;
    });
  });

  /**
   * The level under each step's start, and the last level at the end. A label too close to the one before it (an LV box
   * is about 48px wide) is left out; the end is always shown, and wins over the start before it.
   */
  protected readonly labels = computed(() => {
    const parts = this.parts();
    if (!parts.length) return [];
    const px = this.width() / 100;
    const out: { level: number; at: number; end: boolean }[] = [];
    const endAt = 100;
    for (const p of parts) {
      const prev = out[out.length - 1];
      if (prev && (p.left - prev.at) * px < 56) continue;
      if ((endAt - p.left) * px < 104 && out.length) continue; // room for this one and the end
      out.push({ level: p.step.from, at: p.left, end: false });
    }
    out.push({ level: parts[parts.length - 1].step.to, at: endAt, end: true });
    return out;
  });

  protected readonly tip = computed(() => {
    const i = this.active();
    const p = i === null ? undefined : this.parts()[i];
    if (!p) return null;
    const center = ((p.left + p.width / 2) / 100) * this.width();
    return {
      left: Math.min(Math.max(center, 100), this.width() - 100),
      time: approx(duration(p.step.hours ?? 0), p.step.approximate),
      levels: stepLevels(p.step),
      name: `${p.name} · ${approx(compact(p.step.expPerHour ?? 0), p.step.approximate)} EXP/h`,
    };
  });

  protected readonly ariaLabel = computed(
    () =>
      `Hours per step of the route, ${this.steps().length} steps, about ${duration(this.total())} in all`,
  );

  constructor() {
    const host = inject(ElementRef<HTMLElement>).nativeElement as HTMLElement;
    const destroyRef = inject(DestroyRef);
    afterNextRender(() => {
      const ro = new ResizeObserver(([e]) => this.width.set(Math.round(e.contentRect.width)));
      ro.observe(host);
      destroyRef.onDestroy(() => ro.disconnect());
    });
  }

  protected describe(p: Part): string {
    return `Levels ${stepLevels(p.step)} at ${p.name}: about ${duration(p.step.hours ?? 0)}`;
  }
}
