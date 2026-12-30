import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { DataService } from '../data/data.service';

export interface SearchEntry {
  kind: 'map' | 'monster' | 'item';
  key: string;
  name: string;
}

const KIND_LABEL: Record<SearchEntry['kind'], string> = { map: 'Map', monster: 'Monster', item: 'Item' };
const KIND_PATH: Record<SearchEntry['kind'], string> = { map: '/maps', monster: '/monsters', item: '/items' };

/** Names that start with the query first, then names that contain it; at most `limit`. */
export function searchEntries(entries: readonly SearchEntry[], query: string, limit = 8): SearchEntry[] {
  const q = query.trim().toLowerCase();
  if (!q) return [];
  const starts: SearchEntry[] = [];
  const contains: SearchEntry[] = [];
  for (const e of entries) {
    const n = e.name.toLowerCase();
    if (n.startsWith(q) || n.includes(' ' + q)) starts.push(e);
    else if (n.includes(q)) contains.push(e);
  }
  const byName = (a: SearchEntry, b: SearchEntry) => a.name.localeCompare(b.name);
  return [...starts.sort(byName), ...contains.sort(byName)].slice(0, limit);
}

/**
 * One search box over maps, monsters and items (an ARIA combobox). The three lists are fetched on first focus, not
 * on page load. Arrow keys move, Enter opens the highlighted (or first) match, Escape closes.
 */
@Component({
  selector: 'app-search',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <label class="visually-hidden" for="site-search">Search maps, monsters and items</label>
    <input
      id="site-search"
      type="search"
      role="combobox"
      autocomplete="off"
      placeholder="Search maps, monsters, items"
      aria-autocomplete="list"
      aria-controls="site-search-list"
      [attr.aria-expanded]="open()"
      [attr.aria-activedescendant]="activeId()"
      [value]="query()"
      (focus)="load()"
      (input)="onInput($event)"
      (keydown)="onKey($event)"
      (blur)="close()"
    />
    <ul id="site-search-list" role="listbox" [hidden]="!open()" aria-label="Matches">
      @for (r of results(); track r.kind + r.key; let i = $index) {
        <li
          role="option"
          [id]="'site-search-' + i"
          [attr.aria-selected]="i === active()"
          (pointerdown)="$event.preventDefault(); go(r)"
          (pointerenter)="active.set(i)"
        >
          <span>{{ r.name }}</span>
          <span class="kind">{{ kindLabel[r.kind] }}</span>
        </li>
      } @empty {
        @if (query().trim()) {
          <li class="empty" role="option" aria-disabled="true">
            {{ loaded() ? 'No map, monster or item by that name has data yet' : 'Loading…' }}
          </li>
        }
      }
    </ul>
  `,
  styles: `
    :host {
      position: relative;
      display: block;
    }
    input {
      width: 100%;
      min-height: 2.25rem;
      padding: 0.3rem 0.6rem;
      font-size: 0.95rem;
    }
    ul {
      position: absolute;
      top: calc(100% + 4px);
      right: 0;
      left: 0;
      min-width: 16rem;
      margin: 0;
      padding: 0.25rem;
      list-style: none;
      background: var(--surface);
      border: 1px solid var(--border);
      border-radius: 8px;
      box-shadow: 0 8px 24px rgba(0, 0, 0, 0.15);
      z-index: 10;
    }
    li {
      display: flex;
      justify-content: space-between;
      gap: 1rem;
      padding: 0.45rem 0.6rem;
      border-radius: 6px;
      cursor: pointer;
    }
    li[aria-selected='true'] {
      background: var(--hover);
      outline: 1px solid var(--focus);
    }
    .kind,
    .empty {
      color: var(--text-2);
      font-size: 0.85rem;
    }
    .empty {
      cursor: default;
    }
  `,
})
export class Search {
  private readonly data = inject(DataService);
  private readonly router = inject(Router);

  protected readonly kindLabel = KIND_LABEL;
  protected readonly query = signal('');
  protected readonly active = signal(0);
  protected readonly focused = signal(false);
  protected readonly loaded = signal(false);
  private readonly entries = signal<SearchEntry[]>([]);

  protected readonly results = computed(() => searchEntries(this.entries(), this.query()));
  protected readonly open = computed(() => this.focused() && this.query().trim().length > 0);
  protected readonly activeId = computed(() =>
    this.open() && this.results().length ? `site-search-${this.active()}` : null,
  );

  protected load(): void {
    this.focused.set(true);
    if (this.loaded()) return;
    Promise.all([this.data.training(), this.data.monsters(), this.data.items()])
      .then(([t, m, i]) => {
        this.entries.set([
          ...Object.entries(t.maps).map(([key, v]) => ({ kind: 'map' as const, key, name: v.name })),
          ...m.monsters.map((x) => ({ kind: 'monster' as const, key: x.key, name: x.name })),
          ...i.items.map((x) => ({ kind: 'item' as const, key: x.key, name: x.name })),
        ]);
        this.loaded.set(true);
      })
      .catch(() => this.loaded.set(true));
  }

  protected onInput(e: Event): void {
    this.query.set((e.target as HTMLInputElement).value);
    this.active.set(0);
    this.focused.set(true);
  }

  protected onKey(e: KeyboardEvent): void {
    const n = this.results().length;
    if (e.key === 'ArrowDown' && n) {
      e.preventDefault();
      this.active.set((this.active() + 1) % n);
    } else if (e.key === 'ArrowUp' && n) {
      e.preventDefault();
      this.active.set((this.active() - 1 + n) % n);
    } else if (e.key === 'Enter' && n) {
      e.preventDefault();
      this.go(this.results()[this.active()] ?? this.results()[0]);
    } else if (e.key === 'Escape') {
      this.query.set('');
    }
  }

  protected close(): void {
    this.focused.set(false);
  }

  protected go(r: SearchEntry): void {
    this.query.set('');
    this.focused.set(false);
    (document.activeElement as HTMLElement | null)?.blur();
    this.router.navigate([KIND_PATH[r.kind], r.key]);
  }
}
