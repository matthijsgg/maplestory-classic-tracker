import { ChangeDetectionStrategy, Component, input, model } from '@angular/core';

/** How many rows a long list shows before "Show all": a page stays short (plan, section 8: few things per page). */
export const FIRST_ROWS = 10;

/** The first rows of a list, or all of them when opened. */
export function firstRows<T>(list: readonly T[], open: boolean, limit = FIRST_ROWS): readonly T[] {
  return open || list.length <= limit + 2 ? list : list.slice(0, limit); // two more rows aren't worth a click
}

/** "Show all 24" under a list cut to its first rows (`firstRows`); "Show the first 10" again when open. */
@Component({
  selector: 'app-show-all',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (total() > limit() + 2) {
      <p class="show-all small">
        <button type="button" [attr.aria-expanded]="open()" (click)="open.set(!open())">
          {{ open() ? 'Show the first ' + limit() : 'Show all ' + total() + ' ' + what() }}
        </button>
      </p>
    }
  `,
  styles: `
    .show-all { margin: 0.5rem 0 0; }
    button { font: inherit; color: var(--link); background: none; border: 0; padding: 0; text-decoration: underline; cursor: pointer; }
  `,
})
export class ShowAll {
  readonly total = input.required<number>();
  readonly limit = input(FIRST_ROWS);
  /** "monsters", "maps": what the list is of. */
  readonly what = input('');
  readonly open = model(false);
}
