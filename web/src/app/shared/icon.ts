import { ChangeDetectionStrategy, Component, computed, input, signal } from '@angular/core';

/**
 * A monster or item picture, served by our own site (/img/mob/{id}.png, /img/item/{id}.png). Decorative: the name
 * always stands next to it, so the alt text is empty. Invisible until loaded, and gone when the file is missing or the
 * id unknown, so a missing picture never shows a broken-image box. Keeps its slot, so names stay aligned in a list.
 */
@Component({
  selector: 'app-icon',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (src(); as s) {
      @if (!failed()) {
        <img
          [src]="s"
          alt=""
          loading="lazy"
          decoding="async"
          [width]="size()"
          [height]="size()"
          [class.loaded]="loaded()"
          (load)="loaded.set(true)"
          (error)="failed.set(true)"
        />
      }
    }
  `,
  styles: `
    :host {
      display: inline-flex;
      flex: none;
      align-items: center;
      justify-content: center;
      vertical-align: middle;
    }
    :host(.gone) {
      display: none;
    }
    img {
      object-fit: contain;
      opacity: 0;
      transition: opacity 0.15s;
    }
    img.loaded {
      opacity: 1;
    }
  `,
  host: {
    'aria-hidden': 'true',
    '[class.gone]': 'collapse() && (failed() || !src())',
    '[style.width.px]': 'size()',
    '[style.height.px]': 'size()',
  },
})
export class Icon {
  readonly kind = input.required<'mob' | 'item'>();
  readonly id = input<number | null | undefined>(null);
  readonly size = input(28);
  /** Take no room when there is no picture (page headers); lists keep the slot so names line up. */
  readonly collapse = input(false);

  protected readonly loaded = signal(false);
  protected readonly failed = signal(false);
  protected readonly src = computed(() => {
    const id = this.id();
    return id === null || id === undefined ? null : `/img/${this.kind()}/${id}.png`;
  });
}
