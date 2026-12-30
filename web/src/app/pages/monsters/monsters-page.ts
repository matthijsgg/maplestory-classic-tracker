import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { load } from '../../data/load';
import { DataService, NOTHING_YET, nothingYet } from '../../data/data.service';
import { RestsOn } from '../../shared/rests-on';
import { compact, oneIn, whole } from '../../data/format';
import { urlQuery } from '../../data/url-state';
import { Icon } from '../../shared/icon';
import { Lv } from '../../shared/lv';
import { NotEnough } from '../../shared/not-enough';

/** "/monsters": Which monster are you after? A searchable list, lowest level first. */
@Component({
  imports: [RouterLink, Icon, Lv, NotEnough, RestsOn],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="page-head">
      <h1>Which monster do you want to know about?</h1>
      <p class="lede">Every monster players have shared enough kills of, lowest level first.</p>
    </div>
    <form class="filters" role="search" (submit)="$event.preventDefault()">
      <label class="field">
        Name
        <input type="search" [value]="query()" (input)="setQuery($event)" placeholder="e.g. Curse Eye" />
      </label>
    </form>
    @if (list.value()) {
      @if (rows().length) {
        <div class="table-wrap">
          <table class="data">
            <thead>
              <tr>
                <th scope="col">Monster</th>
                <th scope="col">Most common drops</th>
                <th scope="col" class="num wide-only">Kills seen</th>
              </tr>
            </thead>
            <tbody>
              @for (m of rows(); track m.key) {
                <tr>
                  <td class="name">
                    <span class="who">
                      <app-icon kind="mob" [id]="m.id" />
                      <span>
                        <a [routerLink]="['/monsters', m.key]">{{ m.name }}</a>
                        <span class="sub">
                          @if (m.level !== null) { <app-lv [level]="m.level" /> }
                          @if (m.hp !== null) { · {{ whole(m.hp) }} HP }
                        </span>
                      </span>
                    </span>
                  </td>
                  <td>
                    @for (d of m.topDrops; track d.item) {
                      <span class="drop">{{ d.name }} <span class="muted num">{{ oneIn(d.oneIn) }}</span></span>
                    } @empty {
                      <app-not-enough [inline]="true" />
                    }
                  </td>
                  <td class="num wide-only">
                    {{ compact(m.kills) }}
                    <span class="sub"><app-rests-on [players]="m.players" /></span>
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      } @else {
        <app-not-enough [what]="'No monster called “' + query() + '” has enough data yet.'" />
      }
    } @else if (nothingYet(list.error())) {
      <app-not-enough [what]="nothingYetText" />
    } @else if (list.error()) {
      <p class="note">The monster list could not be loaded. Try again later.</p>
    }
  `,
  styles: `
    .who { display: inline-flex; align-items: center; gap: 0.6rem; }
    .drop { display: block; }
    .drop .num { margin-left: 0.25rem; white-space: nowrap; }
  `,
})
export default class MonstersPage {
  private readonly data = inject(DataService);
  protected readonly nothingYet = nothingYet;
  protected readonly nothingYetText = NOTHING_YET;
  private readonly url = urlQuery();

  protected readonly list = load(() => this.data.monsters());
  protected readonly query = computed(() => this.url.params()['q'] ?? '');
  protected readonly rows = computed(() => {
    const q = this.query().trim().toLowerCase();
    return (this.list.value()?.monsters ?? [])
      .filter((m) => !q || m.name.toLowerCase().includes(q))
      .sort((a, b) => (a.level ?? 999) - (b.level ?? 999) || a.name.localeCompare(b.name));
  });

  protected readonly compact = compact;
  protected readonly whole = whole;
  protected readonly oneIn = oneIn;
  
  protected setQuery(e: Event): void {
    this.url.write({ q: (e.target as HTMLInputElement).value || null });
  }
}
