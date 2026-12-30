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
import type { MonsterSummary } from '../../data/contract';
import { MonstersQuery, NEAR, expPerHpText, expPerThousandHp, monsterRows, parseMonstersQuery, toMonstersParams } from './monsters.logic';

/**
 * "/monsters": Which monster are you after? A searchable list, lowest level first, or by EXP for its HP; optionally only
 * monsters near the player's level.
 */
@Component({
  imports: [RouterLink, Icon, Lv, NotEnough, RestsOn],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="page-head">
      <h1>Which monster do you want to know about?</h1>
      <p class="lede">
        @if (view().sort === 'exp-hp') {
          Most EXP for the HP you have to take off them first. These are the game's own numbers, so they hold even where
          few players have shared kills.
        } @else {
          Every monster players have shared enough kills of, lowest level first.
        }
      </p>
    </div>
    <form class="filters" role="search" (submit)="$event.preventDefault()">
      <label class="field">
        Name
        <input type="search" [value]="view().q" (input)="setText($event, 'q')" placeholder="e.g. Curse Eye" />
      </label>
      <label class="field">
        Near my level (±{{ near }})
        <input type="number" class="level" min="1" max="250" inputmode="numeric" [value]="view().level ?? ''" (input)="setText($event, 'level')" placeholder="any" />
      </label>
      <fieldset class="field plain">
        <legend>Sort by</legend>
        <div class="segmented">
          <label><input type="radio" name="sort" value="level" [checked]="view().sort === 'level'" (change)="set({ sort: 'level' })" />Level</label>
          <label><input type="radio" name="sort" value="exp-hp" [checked]="view().sort === 'exp-hp'" (change)="set({ sort: 'exp-hp' })" />EXP for its HP</label>
        </div>
      </fieldset>
    </form>
    @if (list.value()) {
      @if (rows().length) {
        <div class="table-wrap">
          <table class="data">
            <thead>
              <tr>
                <th scope="col">Monster</th>
                @if (view().sort === 'exp-hp') {
                  <th scope="col" class="num">EXP per 1,000 HP</th>
                }
                <th scope="col" [class.wide-only]="view().sort === 'exp-hp'">Most common drops</th>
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
                          @if (m.exp !== null) { · {{ whole(m.exp) }} EXP }
                        </span>
                      </span>
                    </span>
                  </td>
                  @if (view().sort === 'exp-hp') {
                    <td class="num ratio">{{ perHp(m) }}</td>
                  }
                  <td [class.wide-only]="view().sort === 'exp-hp'">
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
        @if (view().sort === 'exp-hp') {
          <p class="small muted after">
            EXP and HP from the game data (maplestory.io). A monster that pays more EXP for its HP levels you faster when
            you kill it as quickly as another; how many there are on a map and how hard they hit are not in it.
          </p>
        }
      } @else {
        <app-not-enough [what]="emptyText()" />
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
    .plain { border: 0; margin: 0; padding: 0; min-width: 0; }
    .plain legend { padding: 0; margin-bottom: 0.2rem; }
    input.level { width: 6.5rem; }
    .ratio { font-weight: 600; }
    .after { margin-top: 0.5rem; }
  `,
})
export default class MonstersPage {
  private readonly data = inject(DataService);
  protected readonly nothingYet = nothingYet;
  protected readonly nothingYetText = NOTHING_YET;
  private readonly url = urlQuery();

  protected readonly list = load(() => this.data.monsters());
  protected readonly view = computed(() => parseMonstersQuery(this.url.params()));
  protected readonly rows = computed(() => monsterRows(this.list.value()?.monsters ?? [], this.view()));

  protected readonly emptyText = computed(() => {
    const v = this.view();
    const parts = [v.q.trim() ? `called “${v.q.trim()}”` : '', v.level !== null ? `within ${NEAR} levels of ${v.level}` : '']
      .filter(Boolean)
      .join(' ');
    return `No monster ${parts || 'here'} has enough data yet.`;
  });

  protected readonly near = NEAR;
  protected readonly compact = compact;
  protected readonly whole = whole;
  protected readonly oneIn = oneIn;
  protected perHp(m: MonsterSummary): string {
    return expPerHpText(expPerThousandHp(m));
  }

  protected set(change: Partial<MonstersQuery>): void {
    this.url.write(toMonstersParams({ ...this.view(), ...change }));
  }

  protected setText(e: Event, field: 'q' | 'level'): void {
    const v = (e.target as HTMLInputElement).value;
    if (field === 'q') this.set({ q: v });
    else this.set({ level: parseMonstersQuery({ level: v.trim() }).level });
  }
}
