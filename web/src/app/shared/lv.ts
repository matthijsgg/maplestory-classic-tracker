import { ChangeDetectionStrategy, Component, input } from '@angular/core';

/**
 * A level as the game's status bar shows it: "LV." on slate, the number in an orange box. Screen readers hear
 * "Level 32". Takes a number (a monster's level) or a band ("35–39").
 */
@Component({
  selector: 'app-lv',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<span class="label" aria-hidden="true">LV.</span><span class="visually-hidden">Level </span>{{ level() }}`,
  styles: `
    :host {
      display: inline-flex;
      align-items: stretch;
      vertical-align: middle;
      font-size: 0.78rem;
      font-weight: 700;
      line-height: 1.45;
      font-variant-numeric: tabular-nums;
      white-space: nowrap;
      color: var(--lv-ink);
      background: linear-gradient(var(--lv-top), var(--lv) 55%);
      border: 1px solid var(--lv-label);
      border-radius: 4px;
      padding-right: 0.35em;
      overflow: hidden;
    }
    .label {
      display: flex;
      align-items: center;
      margin-right: 0.3em;
      padding: 0 0.3em;
      background: var(--lv-label);
      color: #fff;
      font-style: italic;
      letter-spacing: 0.02em;
    }
  `,
})
export class Lv {
  readonly level = input.required<number | string>();
}
