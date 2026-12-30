import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import type { ItemCategory } from '../../data/contract';
import { load } from '../../data/load';
import { DataService, NOTHING_YET, nothingYet } from '../../data/data.service';
import { mesos, oneIn } from '../../data/format';
import { urlQuery } from '../../data/url-state';
import { Icon } from '../../shared/icon';
import { NotEnough } from '../../shared/not-enough';

const CATEGORIES: ItemCategory[] = ['Equip', 'Use', 'Setup', 'Etc'];

/** "/items": Which item are you looking for? A searchable list with its best chance anywhere. */
@Component({
  imports: [RouterLink, Icon, NotEnough],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="page-head">
      <h1>Which item are you looking for?</h1>
      <p class="lede">Pick one to see which monsters drop it and where to farm it.</p>
    </div>
    <form class="filters" role="search" (submit)="$event.preventDefault()">
      <label class="field">
        Name
        <input type="search" [value]="query()" (input)="setQuery($event)" placeholder="e.g. Mithril Ore" />
      </label>
      <label class="field">
        Kind
        <select (change)="setCategory($event)">
          <option value="" [selected]="!category()">All kinds</option>
          @for (c of categories(); track c) {
            <option [value]="c" [selected]="category() === c">{{ c }}</option>
          }
        </select>
      </label>
    </form>
    @if (list.value()) {
      @if (rows().length) {
        <div class="table-wrap">
          <table class="data">
            <thead>
              <tr>
                <th scope="col">Item</th>
                <th scope="col" class="num">Best chance</th>
                <th scope="col" class="num wide-only">Monsters</th>
                <th scope="col" class="num wide-only">NPC price</th>
              </tr>
            </thead>
            <tbody>
              @for (it of rows(); track it.key) {
                <tr>
                  <td class="name">
                    <span class="who">
                      <app-icon kind="item" [id]="it.id" />
                      <span>
                        <a [routerLink]="['/items', it.key]">{{ it.name }}</a>
                        <span class="sub">{{ it.category ?? 'Unknown kind' }}</span>
                      </span>
                    </span>
                  </td>
                  <td class="num">{{ oneIn(it.bestOneIn) }}</td>
                  <td class="num wide-only">{{ it.monsters }}</td>
                  <td class="num wide-only">{{ mesos(it.npcPrice) }}</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
        <p class="small muted" style="margin-top: 0.5rem">Best chance: from the monster that drops it most often.</p>
      } @else {
        <app-not-enough what="No item matching that has enough data yet." />
      }
    } @else if (nothingYet(list.error())) {
      <app-not-enough [what]="nothingYetText" />
    } @else if (list.error()) {
      <p class="note">The item list could not be loaded. Try again later.</p>
    }
  `,
  styles: `
    .who { display: inline-flex; align-items: center; gap: 0.6rem; }
  `,
})
export default class ItemsPage {
  private readonly data = inject(DataService);
  protected readonly nothingYet = nothingYet;
  protected readonly nothingYetText = NOTHING_YET;
  private readonly url = urlQuery();

  protected readonly list = load(() => this.data.items());
  protected readonly query = computed(() => this.url.params()['q'] ?? '');
  protected readonly category = computed(() => {
    const c = this.url.params()['kind'];
    return CATEGORIES.includes(c as ItemCategory) ? (c as ItemCategory) : null;
  });
  /** Only kinds that have items. */
  protected readonly categories = computed(() =>
    CATEGORIES.filter((c) => this.list.value()?.items.some((i) => i.category === c)),
  );
  protected readonly rows = computed(() => {
    const q = this.query().trim().toLowerCase();
    const c = this.category();
    return (this.list.value()?.items ?? [])
      .filter((i) => (!q || i.name.toLowerCase().includes(q)) && (!c || i.category === c))
      .sort((a, b) => a.name.localeCompare(b.name));
  });

  protected readonly oneIn = oneIn;
  protected readonly mesos = mesos;

  protected setQuery(e: Event): void {
    this.url.write({ q: (e.target as HTMLInputElement).value || null });
  }

  protected setCategory(e: Event): void {
    this.url.write({ kind: (e.target as HTMLSelectElement).value || null });
  }
}
